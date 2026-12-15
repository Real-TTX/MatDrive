using MatCloud.Modules;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Localization;
using MatDrive.Services.Files;
using Microsoft.EntityFrameworkCore;
using Actor = MatCloud.Modules.Actor;

namespace MatDrive.CloudModule;

/// <summary>
/// The Drive as a file source of MatCloud (MatCloud.Modules 1.3, MatCloud docs/OFFICE-IN-MATCLOUD.md): the files a person can open in the Drive – their own drive,
/// the shared drives they are a member of, what was shared with them – for the handlers of other modules (the office module's editors). Every call goes through
/// MatDrive's business layer of the browser (<see cref="DriveAccess"/>, <see cref="FileService"/>): the same rights as the explorer (a viewer reads, an editor
/// saves), the ETag of a file is the checksum of its current version, and the saves of one person from one module within 10 minutes are one version (an editor
/// that saves every few seconds). Only MatCloud calls it, with the person in the browser; a folder, a file in the trash or one the person may not see is missing.
/// </summary>
internal sealed class DriveFileSource(MatDriveDb db, BlobStore store, DriveOptions where, IDriveHost host) : ICloudFileSource
{
    /// <summary>Saves of the same person from the same module within this time replace their last version.</summary>
    public static readonly TimeSpan Coalesce = TimeSpan.FromMinutes(10);

    /// <summary>The place id of the top of the person's own drive (<see cref="HomeAsync"/>): a new file goes there.</summary>
    public const string HomeId = "my";

    /// <summary>
    /// The person's files of some extensions in everything they can see (My Drive, shared drives, shared with them; not in the trash), opened or changed last first
    /// (MatCloud.Modules 1.6: the start page of the office module). Nothing for a person who never came to the Drive.
    /// </summary>
    public async Task<IReadOnlyList<CloudFileEntry>> FilesAsync(Actor actor, CloudFileQuery query, CancellationToken ct)
    {
        string[] endings = [.. query.Extensions.Where(e => e.Length > 0).Select(e => "%." + Like(e))];
        if (endings.Length == 0 || !await KnownAsync(actor, ct))
        {
            return [];
        }

        var userId = actor.UserId;
        var nodes = NodeService.Visible(db, userId).Where(n => n.Kind == NodeKind.File && endings.Any(e => EF.Functions.ILike(n.Name, e)));
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + Like(query.Search.Trim()) + "%";
            nodes = nodes.Where(n => EF.Functions.ILike(n.Name, pattern));
        }

        var rows = await nodes.AsNoTracking()
            .Select(n => new { Node = n, Opened = db.NodeVisits.Where(v => v.NodeId == n.Id && v.UserId == userId).Max(v => (DateTime?)v.VisitDate) })
            .OrderByDescending(x => x.Opened > x.Node.ModifiedDate ? x.Opened : x.Node.ModifiedDate).ThenBy(x => x.Node.Name)
            .Take(Math.Clamp(query.Limit, 1, 100)).ToListAsync(ct);
        var entries = new List<CloudFileEntry>(rows.Count);
        foreach (var row in rows)
        {
            var (place, _) = await PlaceAsync(actor, row.Node, ct);
            entries.Add(new CloudFileEntry(Ref(row.Node.Id), row.Node.Name, row.Node.Size, Utc(row.Node.ModifiedDate), row.Opened is { } opened ? Utc(opened) : null, place));
        }

        return entries;
    }

    /// <summary>The top of the person's own drive (asking makes nothing: the drive is made with the first file there, <see cref="CreateAsync"/>).</summary>
    public Task<CloudFilePlace?> HomeAsync(Actor actor, CancellationToken ct)
        => Task.FromResult(actor.DeviceId is null ? new CloudFilePlace(new CloudFileRef(DriveModule.Id, HomeId), Text.T("Drive.My"), where.At("/drive")) : null);

    public async Task<CloudFileInfo?> InfoAsync(Actor actor, string id, CancellationToken ct)
        => Id(id) is { } nodeId && await FileAsync(actor, nodeId, ct) is { } access ? await InfoAsync(actor, access, ct) : null;

    public async Task<Stream?> OpenReadAsync(Actor actor, string id, CancellationToken ct)
    {
        if (Id(id) is not { } nodeId || await FileAsync(actor, nodeId, ct) is null)
        {
            return null;
        }

        var file = await FileService.OpenAsync(db, store, Person(actor), nodeId, ct: ct);
        return file is null ? null : File.OpenRead(file.PhysicalPath);
    }

    public async Task<CloudFileSave> SaveAsync(Actor actor, string id, Stream content, string ifMatch, string app, CancellationToken ct)
    {
        if (Id(id) is not { } nodeId || await FileAsync(actor, nodeId, ct) is not { } access)
        {
            return CloudFileSave.Missing();
        }

        if (!access.CanEdit)
        {
            return CloudFileSave.Fail(Text.T("Files.ReadOnlyForYou"));
        }

        WriteStatus status;
        using (Saves.From(null, app))
        {
            (status, _, _) = await FileService.WriteAsync(db, store, Person(actor), nodeId, content, Source(app), string.IsNullOrEmpty(ifMatch) ? null : ifMatch, Coalesce, ct);
        }

        return await AnswerAsync(actor, nodeId, status, ct);
    }

    public async Task<CloudFileSave> CreateAsync(Actor actor, string placeId, string name, Stream content, string app, CancellationToken ct)
    {
        long driveId;
        long? folder;
        if (placeId == HomeId)
        {
            // the top of My Drive: the person and their drive are made when they never came to the Drive
            if (!await KnownOrMadeAsync(actor, ct))
            {
                return CloudFileSave.Missing();
            }

            (driveId, folder) = ((await DriveService.MyDriveAsync(db, actor.UserId, ct)).Id, null);
        }
        else if (Id(placeId) is not { } placeNode || !await KnownAsync(actor, ct)
            || await DriveAccess.FindAsync(db, Person(actor), placeNode, ct: ct) is not { } place)
        {
            return CloudFileSave.Missing();
        }
        else
        {
            // next to a file, or into a folder
            (driveId, folder) = (place.Node.DriveId, place.Node.Kind == NodeKind.Folder ? place.Node.Id : place.Node.ParentId);
        }

        // a name that is taken gets a number
        var clean = NodeService.CleanName(name);
        if (string.IsNullOrEmpty(clean))
        {
            return CloudFileSave.Fail(Text.T("Files.Api.NotFound"));
        }

        WriteStatus status;
        Node? node;
        using (Saves.From(null, app))
        {
            var free = await NodeService.FreeNameAsync(db, driveId, folder, clean, null, ct);
            (status, node, _) = await FileService.CreateAsync(db, store, Person(actor), driveId, folder, free, content, Source(app), ct);
        }

        return status == WriteStatus.Denied ? CloudFileSave.Fail(Text.T("Files.ReadOnlyForYou")) : await AnswerAsync(actor, node?.Id, status, ct);
    }

    private async Task<CloudFileSave> AnswerAsync(Actor actor, long? nodeId, WriteStatus status, CancellationToken ct)
    {
        var access = nodeId is { } id ? await FileAsync(actor, id, ct) : null;
        return status switch
        {
            WriteStatus.Written or WriteStatus.Created when access is not null => CloudFileSave.Success(await InfoAsync(actor, access, ct)),
            WriteStatus.Conflict when access is not null => CloudFileSave.Changed(await InfoAsync(actor, access, ct)),
            WriteStatus.TooLarge => CloudFileSave.Fail(Text.T("Files.TooLarge")),
            WriteStatus.QuotaFull => CloudFileSave.Fail(Text.T("Files.QuotaFull")),
            _ => CloudFileSave.Missing(),
        };
    }

    /// <summary>A file the person may at least read (with their role), or null.</summary>
    private async Task<NodeAccess?> FileAsync(Actor actor, long id, CancellationToken ct)
        => await KnownAsync(actor, ct) && await DriveAccess.FindAsync(db, Person(actor), id, ct: ct) is { Node.Kind: NodeKind.File } access ? access : null;

    /// <summary>The browser only; a person who never came to the Drive has no files here (and gets no drive made by a look from another module).</summary>
    private async Task<bool> KnownAsync(Actor actor, CancellationToken ct)
        => actor.DeviceId is null && await db.People.AnyAsync(p => p.Id == actor.UserId, ct);

    /// <summary>
    /// The person is known to the Drive, or made now from the host's picture of the person in the browser (a new file at the top of My Drive from another module).
    /// </summary>
    private async Task<bool> KnownOrMadeAsync(Actor actor, CancellationToken ct)
    {
        if (actor.DeviceId is not null)
        {
            return false;
        }

        if (await KnownAsync(actor, ct))
        {
            return true;
        }

        if (await host.ActorAsync(ct) is not { } person || person.PersonId != actor.UserId)
        {
            return false;
        }

        await Services.PeopleService.EnsureAsync(db, person, ct);
        return await KnownAsync(actor, ct);
    }

    /// <summary>The file as MatCloud tells it: where it is (the drive and the folders above it the person can open) and the page of its folder.</summary>
    private async Task<CloudFileInfo> InfoAsync(Actor actor, NodeAccess access, CancellationToken ct)
    {
        var node = access.Node;
        var etag = node.CurrentVersionId is { } current
            ? await db.NodeVersions.AsNoTracking().Where(v => v.Id == current).Select(v => v.Sha256).FirstOrDefaultAsync(ct)
            : null;
        var (place, back) = await PlaceAsync(actor, node, ct);
        return new CloudFileInfo(Ref(node.Id), node.Name, node.Size, etag is null ? string.Empty : $"\"{etag}\"", access.CanEdit, place, back);
    }

    /// <summary>Where a file is for the person ("Meine Ablage › Berichte": the drive, or "shared with me", and the folders above it they can open) and the page of its folder.</summary>
    private async Task<(string Place, string Url)> PlaceAsync(Actor actor, Node node, CancellationToken ct)
    {
        var drive = await db.Drives.AsNoTracking().FirstAsync(d => d.Id == node.DriveId, ct);
        var folders = (await NodeService.PathAsync(db, Person(actor), node, ct)).Where(c => c.Id != node.Id).ToList();
        var inDrive = await DriveAccess.DriveRoleAsync(db, actor.UserId, drive, ct) > AccessRole.None;
        var (root, rootUrl) = !inDrive ? (Text.T("Drive.SharedWithMe"), where.At("/drive/shared"))
            : drive.Kind == DriveKind.Shared ? (drive.Name, where.At($"/drive/shared-drive/{drive.Id}"))
            : (Text.T("Drive.My"), where.At("/drive"));
        var place = string.Join(" › ", new[] { root }.Concat(folders.Select(c => c.Name)));
        var back = node.ParentId is { } parent && folders.Any(c => c.Id == parent) ? where.At($"/drive/folder/{parent}") : rootUrl;
        return (place, back);
    }

    private static CloudFileRef Ref(long nodeId) => new(DriveModule.Id, nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    /// <summary>A text inside an ILIKE pattern, its wildcards taken literally.</summary>
    private static string Like(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>The source of the versions a module saves (<see cref="NodeVersion.Source"/>, shown in the list of versions): the office editors are "MatOffice" like the old binding, the others an app.</summary>
    private static string Source(string app) => app == "office" ? "office" : AppItems.Source;

    private static Services.Files.Actor Person(Actor actor) => Services.Files.Actor.Of(actor.UserId);

    private static long? Id(string id) => long.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
}

/// <summary>The apps of MatCloud that open the Drive's files (the file handlers of the other modules), for MatDrive's list, preview and menus.</summary>
internal sealed class CloudFileOpeners(ICloudFiles files, ICloudAccounts accounts) : IFileOpeners
{
    public async Task<IReadOnlyList<FileOpener>> ForAsync(string fileName, CancellationToken ct = default)
        => [.. (await files.HandlersForAsync(fileName, FileAction.View, ct)).Select(h => new FileOpener(h.Id, h.Label, h.Icon, h.Rank))];

    public async Task<string?> OpenUrlAsync(long nodeId, string fileName, string? openerId, CancellationToken ct = default)
        => accounts.Current is { DeviceId: null } actor
            ? await files.OpenUrlAsync(actor, new CloudFileRef(DriveModule.Id, nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture)), fileName, openerId, ct)
            : null;

    public async Task<IReadOnlyList<FileCreator>> CreatorsAsync(CancellationToken ct = default)
        => [.. (await files.CreatorsAsync(ct)).Where(h => h.NewLabel is { Length: > 0 } && h.NewExtension is { Length: > 0 })
            .Select(h => new FileCreator(h.Id, h.NewLabel!, h.NewExtension!, h.Icon))];
}
