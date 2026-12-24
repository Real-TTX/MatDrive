using System.Globalization;
using System.Reflection;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services.Files;

/// <summary>Why a call of the API for apps did not happen; the endpoints answer each with its status (<see cref="AppApi"/>).</summary>
public enum AppFailure
{
    None = 0,

    /// <summary>400: a bad value (<see cref="AppOutcome{T}.Field"/> names it).</summary>
    Invalid,

    /// <summary>404: no such item, or one that is not in the person's drive (both answer the same).</summary>
    NotFound,

    /// <summary>409: the name is taken (<see cref="AppOutcome{T}.Current"/> is the item that has it).</summary>
    NameTaken,

    /// <summary>409: a folder would go into itself, or a delete for good of an item that is not in the trash.</summary>
    Conflict,

    /// <summary>412: the file was saved since it was opened (<see cref="AppOutcome{T}.Current"/>: the file as it is now).</summary>
    Changed,

    /// <summary>428: a new version without If-Match.</summary>
    IfMatchMissing,

    /// <summary>413: larger than the installation or one request allows.</summary>
    TooLarge,

    /// <summary>507: the space of the drive is full.</summary>
    QuotaFull,
}

/// <summary>The answer of the API's business layer: the value, or why not (worded in the language of the request).</summary>
public sealed record AppOutcome<T>(T? Value, AppFailure Failure = AppFailure.None, string? Error = null, string? Field = null, AppItem? Current = null)
{
    public bool Ok => Failure == AppFailure.None;

    public static AppOutcome<T> Success(T value) => new(value);

    public static AppOutcome<T> Fail(AppFailure failure, string error, string? field = null, AppItem? current = null) => new(default, failure, error, field, current);

    public static AppOutcome<T> Missing() => new(default, AppFailure.NotFound, Text.T("Files.Api.NotFound"));
}

/// <summary>A file (or one version) to stream to an app.</summary>
public sealed record AppContent(string PhysicalPath, string Name, string ContentType, string ETag, DateTimeOffset LastModified);

/// <summary>
/// The business layer of the API for apps (<see cref="AppApi"/>, MatCloud's <c>DriveContract</c>): the person's own drive ("My Drive") through item ids and
/// ETags of versions, on top of MatDrive's business layer (<see cref="NodeService"/>, <see cref="FileService"/>, <see cref="DriveAccess"/> decide as everywhere).
/// Names are refused instead of changed (<see cref="NameRules"/>), a name that is taken answers 409 with the item that has it, a new version needs the ETag
/// it is based on, a delete for good only takes what lies in the trash. Who saves is named by <see cref="Saves"/> (the device and the app of the request).
/// </summary>
public static class AppItems
{
    /// <summary>The value of <see cref="NodeVersion.Source"/> for what an app saved.</summary>
    public const string Source = "app";

    // ---- lists -------------------------------------------------------------------------------------------------------------------

    public static async Task<AppOutcome<AppListing>> ListAsync(MatDriveDb db, Actor actor, long? folderId, AppSort sort, bool descending, int offset, int limit, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        Node? folder = null;
        if (folderId is { } id)
        {
            folder = await LiveAsync(db, drive, id, ct);
            if (folder is not { Kind: NodeKind.Folder })
            {
                return AppOutcome<AppListing>.Missing();
            }
        }

        var query = db.Nodes.AsNoTracking().Where(n => n.DriveId == drive.Id && n.ParentId == folderId && !n.InTrash);
        var (items, total, from, take) = await PageAsync(db, actor, query, sort, descending, offset, limit, ct);
        var ancestors = folder is null ? [] : await CrumbsAsync(db, folder, includeSelf: true, ct);
        return AppOutcome<AppListing>.Success(new AppListing(folder is null ? null : (await ItemsAsync(db, actor, [folder], ct))[0], ancestors, items, total, from, take));
    }

    public static async Task<AppItemPage> SearchAsync(MatDriveDb db, Actor actor, string? text, int offset, int limit, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var q = (text ?? string.Empty).Trim();
        if (q.Length == 0)
        {
            return new AppItemPage([], 0, 0, Clamp(limit));
        }

        var pattern = "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        var query = db.Nodes.AsNoTracking().Where(n => n.DriveId == drive.Id && !n.InTrash && EF.Functions.ILike(n.Name, pattern));
        var (items, total, from, take) = await PageAsync(db, actor, query, AppSort.Name, false, offset, limit, ct);
        return new AppItemPage(items, total, from, take);
    }

    /// <summary>The files the person opened or saved last in their drive (in any app, on any device, in the browser), newest first.</summary>
    public static async Task<AppItemPage> RecentAsync(MatDriveDb db, Actor actor, int limit, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var take = Clamp(limit);
        var ids = await db.NodeVisits.AsNoTracking()
            .Where(v => v.UserId == actor.UserId && db.Nodes.Any(n => n.Id == v.NodeId && n.DriveId == drive.Id && !n.InTrash && n.Kind == NodeKind.File))
            .OrderByDescending(v => v.VisitDate).Select(v => v.NodeId).Take(take).ToListAsync(ct);
        var nodes = await db.Nodes.AsNoTracking().Where(n => ids.Contains(n.Id)).ToListAsync(ct);
        var ordered = ids.Select(id => nodes.First(n => n.Id == id)).ToList();
        return new AppItemPage(await ItemsAsync(db, actor, ordered, ct), ordered.Count, 0, take);
    }

    public static async Task<AppItemPage> StarredAsync(MatDriveDb db, Actor actor, int offset, int limit, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var query = db.Nodes.AsNoTracking().Where(n => n.DriveId == drive.Id && !n.InTrash && db.NodeStars.Any(s => s.NodeId == n.Id && s.UserId == actor.UserId));
        var (items, total, from, take) = await PageAsync(db, actor, query, AppSort.Name, false, offset, limit, ct);
        return new AppItemPage(items, total, from, take);
    }

    /// <summary>What was put into the trash (the items themselves, not what lies below them), latest first.</summary>
    public static async Task<AppItemPage> TrashAsync(MatDriveDb db, Actor actor, int offset, int limit, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var query = db.Nodes.AsNoTracking().Where(n => n.DriveId == drive.Id && n.TrashedDate != null);
        var total = await query.CountAsync(ct);
        var from = Math.Max(0, offset);
        var take = Clamp(limit);
        var nodes = await query.OrderByDescending(n => n.TrashedDate).ThenBy(n => n.Id).Skip(from).Take(take).ToListAsync(ct);
        return new AppItemPage(await ItemsAsync(db, actor, nodes, ct), total, from, take);
    }

    /// <summary>One item with the folders above it; items in the trash are found too.</summary>
    public static async Task<AppOutcome<AppItem>> GetAsync(MatDriveDb db, Actor actor, long id, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id && n.DriveId == drive.Id, ct);
        if (node is null)
        {
            return AppOutcome<AppItem>.Missing();
        }

        var item = (await ItemsAsync(db, actor, [node], ct))[0];
        return AppOutcome<AppItem>.Success(item with { Ancestors = await CrumbsAsync(db, node, includeSelf: false, ct) });
    }

    public static async Task<AppQuota> QuotaAsync(MatDriveDb db, Actor actor, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var usage = await DriveService.UsageAsync(db, drive, ct);
        var nodes = db.Nodes.IgnoreQueryFilters().Where(n => n.DriveId == drive.Id);
        var trash = await db.NodeVersions.Where(v => nodes.Any(n => n.Id == v.NodeId && n.InTrash)).SumAsync(v => (long?)v.Size, ct) ?? 0;
        var older = await db.NodeVersions.Where(v => nodes.Any(n => n.Id == v.NodeId && !n.InTrash && n.CurrentVersionId != v.Id)).SumAsync(v => (long?)v.Size, ct) ?? 0;
        return new AppQuota(usage.Used, usage.Quota, trash, older, await MaxFileAsync(db, ct), AppApi.MaxSimpleUploadBytes, AppApi.ChunkBytes);
    }

    /// <summary>The version of this package (MatDriveModuleVersion), the same in every host.</summary>
    private static readonly string ModuleVersion =
        (typeof(AppItems).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];

    /// <summary>What this server can and its limits; the same for everybody (what one person may do with one item is the answer of its route).</summary>
    public static async Task<AppCapabilities> CapabilitiesAsync(MatDriveDb db, CancellationToken ct = default) =>
        new("MatDrive", ModuleVersion, AppCapabilities.All, await MaxFileAsync(db, ct), AppApi.MaxSimpleUploadBytes, AppApi.ChunkBytes);

    // ---- changes ------------------------------------------------------------------------------------------------------------------

    public static async Task<AppOutcome<AppItem>> CreateFolderAsync(MatDriveDb db, Actor actor, long? parentId, string? name, CancellationToken ct = default)
    {
        var (clean, problem) = NameRules.Check(name);
        if (problem is not null)
        {
            return AppOutcome<AppItem>.Fail(AppFailure.Invalid, problem, "name");
        }

        var drive = await DriveOfAsync(db, actor, ct);
        if (await FolderProblemAsync(db, drive, parentId, ct) is { } missing)
        {
            return missing;
        }

        if (await NameTakenAsync(db, actor, drive.Id, parentId, clean!, null, ct) is { } taken)
        {
            return taken;
        }

        var made = await NodeService.CreateFolderAsync(db, actor, drive.Id, parentId, clean!, ct);
        return made.Ok ? await ItemOfAsync(db, actor, made.Value!.Id, ct) : await NameTakenOrInvalidAsync(db, actor, drive.Id, parentId, clean!, made.Error, ct);
    }

    public static async Task<AppOutcome<AppItem>> RenameAsync(MatDriveDb db, Actor actor, long id, string? name, CancellationToken ct = default)
    {
        var (clean, problem) = NameRules.Check(name);
        if (problem is not null)
        {
            return AppOutcome<AppItem>.Fail(AppFailure.Invalid, problem, "name");
        }

        var drive = await DriveOfAsync(db, actor, ct);
        var node = await LiveAsync(db, drive, id, ct);
        if (node is null)
        {
            return AppOutcome<AppItem>.Missing();
        }

        if (await NameTakenAsync(db, actor, drive.Id, node.ParentId, clean!, node.Id, ct) is { } taken)
        {
            return taken;
        }

        var renamed = await NodeService.RenameAsync(db, actor, id, clean!, ct);
        return renamed.Ok ? await ItemOfAsync(db, actor, id, ct) : AppOutcome<AppItem>.Fail(AppFailure.Invalid, renamed.Error ?? Text.T("Files.NameInvalid"), "name");
    }

    /// <summary>Into a folder (null: the top). The name must be free there; a folder never goes into itself.</summary>
    public static async Task<AppOutcome<AppItem>> MoveAsync(MatDriveDb db, Actor actor, long id, long? parentId, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var node = await LiveAsync(db, drive, id, ct);
        if (node is null)
        {
            return AppOutcome<AppItem>.Missing();
        }

        Node? target = null;
        if (parentId is { } pid)
        {
            target = await LiveAsync(db, drive, pid, ct);
            if (target is not { Kind: NodeKind.Folder })
            {
                return AppOutcome<AppItem>.Fail(AppFailure.NotFound, Text.T("Files.Api.FolderMissing"), "parentId");
            }

            if (target.Id == node.Id || target.Path.StartsWith(node.Path, StringComparison.Ordinal))
            {
                return AppOutcome<AppItem>.Fail(AppFailure.Conflict, Text.T("Files.MoveIntoItself", node.Name), "parentId");
            }
        }

        if (node.ParentId == parentId)
        {
            return await ItemOfAsync(db, actor, id, ct);
        }

        if (await NameTakenAsync(db, actor, drive.Id, parentId, node.Name, node.Id, ct) is { } taken)
        {
            return taken;
        }

        var moved = await NodeService.MoveAsync(db, actor, [id], drive.Id, parentId, ct);
        return moved.Ok ? await ItemOfAsync(db, actor, id, ct) : AppOutcome<AppItem>.Fail(AppFailure.Conflict, moved.Error ?? Text.T("Files.Api.NotFound"), "parentId");
    }

    /// <summary>A copy into a folder (null: the top): without a name it is "Copy of …" in the same folder, else it keeps its name; a taken name gets a number.</summary>
    public static async Task<AppOutcome<AppItem>> CopyAsync(MatDriveDb db, BlobStore store, Actor actor, long id, long? parentId, string? name, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var node = await LiveAsync(db, drive, id, ct);
        if (node is null)
        {
            return AppOutcome<AppItem>.Missing();
        }

        if (await FolderProblemAsync(db, drive, parentId, ct) is { } missing)
        {
            return missing;
        }

        string wanted;
        if (name is not null)
        {
            var (clean, problem) = NameRules.Check(name);
            if (problem is not null)
            {
                return AppOutcome<AppItem>.Fail(AppFailure.Invalid, problem, "name");
            }

            wanted = clean!;
        }
        else
        {
            wanted = parentId == node.ParentId ? CopyName(node) : node.Name;
        }

        var free = await NodeService.FreeNameAsync(db, drive.Id, parentId, wanted, null, ct);
        var copied = await NodeService.CopyToAsync(db, store, actor, id, drive.Id, parentId, free, ct);
        if (copied.Ok)
        {
            return await ItemOfAsync(db, actor, copied.Value!.Id, ct);
        }

        return copied.Error == Text.T("Files.QuotaFull")
            ? AppOutcome<AppItem>.Fail(AppFailure.QuotaFull, copied.Error, "quota")
            : AppOutcome<AppItem>.Fail(AppFailure.Conflict, copied.Error ?? Text.T("Files.Api.NotFound"), "parentId");
    }

    /// <summary>Into the trash, with everything below it.</summary>
    public static async Task<AppOutcome<AppItem>> TrashAsync(MatDriveDb db, Actor actor, long id, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        if (await LiveAsync(db, drive, id, ct) is null)
        {
            return AppOutcome<AppItem>.Missing();
        }

        await NodeService.TrashAsync(db, actor, [id], ct);
        return await ItemOfAsync(db, actor, id, ct);
    }

    /// <summary>Out of the trash: back into its folder, or to the top when that is gone; a taken name gets a number.</summary>
    public static async Task<AppOutcome<AppItem>> RestoreAsync(MatDriveDb db, Actor actor, long id, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id && n.DriveId == drive.Id, ct);
        if (node is null)
        {
            return AppOutcome<AppItem>.Missing();
        }

        if (node.TrashedDate is not null)
        {
            await NodeService.RestoreAsync(db, actor, [id], ct);
        }

        return await ItemOfAsync(db, actor, id, ct);
    }

    /// <summary>Deletes an item of the trash for good with every version and everything below it; 409 when it is not in the trash.</summary>
    public static async Task<AppOutcome<bool>> DeleteAsync(MatDriveDb db, BlobStore store, Actor actor, long id, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id && n.DriveId == drive.Id, ct);
        if (node is null)
        {
            return AppOutcome<bool>.Missing();
        }

        if (node.TrashedDate is null)
        {
            return AppOutcome<bool>.Fail(AppFailure.Conflict, Text.T("Files.Api.NotInTrash"), "id");
        }

        foreach (var blob in await NodeService.DeleteForeverAsync(db, actor, [id], ct))
        {
            store.Delete(blob);
        }

        return AppOutcome<bool>.Success(true);
    }

    public static async Task<AppOutcome<bool>> StarAsync(MatDriveDb db, Actor actor, long id, bool starred, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        if (!await db.Nodes.AnyAsync(n => n.Id == id && n.DriveId == drive.Id, ct))
        {
            return AppOutcome<bool>.Missing();
        }

        return await NodeService.StarAsync(db, actor.UserId!.Value, id, starred, ct) ? AppOutcome<bool>.Success(true) : AppOutcome<bool>.Missing();
    }

    // ---- content ------------------------------------------------------------------------------------------------------------------

    /// <summary>The bytes of the current version (or of one version) to stream; opening the current one counts as a visit ("Recent", with the app).</summary>
    public static async Task<AppOutcome<AppContent>> OpenAsync(MatDriveDb db, BlobStore store, Actor actor, long id, long? versionId, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        if (!await db.Nodes.AnyAsync(n => n.Id == id && n.DriveId == drive.Id && n.Kind == NodeKind.File, ct))
        {
            return AppOutcome<AppContent>.Missing();
        }

        var file = await FileService.OpenAsync(db, store, actor, id, versionId, ct);
        if (file is null)
        {
            return AppOutcome<AppContent>.Missing();
        }

        return AppOutcome<AppContent>.Success(new AppContent(file.PhysicalPath, file.Name, file.MimeType, ETagOf(file.Version.Id), Utc(WrittenAt(file.Version))));
    }

    /// <summary>
    /// A new version of a file from a stream. <paramref name="ifMatch"/> is the ETag it was opened with (or *): without it 428, when another version became the
    /// current one meanwhile 412 with the file as it is now. <paramref name="declaredSize"/> (Content-Length) refuses a file that is too large or does not fit before
    /// its first byte.
    /// </summary>
    public static async Task<AppOutcome<AppItem>> SaveVersionAsync(MatDriveDb db, BlobStore store, Actor actor, long id, string? ifMatch, Stream body, long? declaredSize,
        CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var node = await LiveAsync(db, drive, id, ct);
        if (node is not { Kind: NodeKind.File })
        {
            return AppOutcome<AppItem>.Missing();
        }

        if (await IfMatchProblemAsync(db, actor, node, ifMatch, ct) is { } refused)
        {
            return refused;
        }

        if (await SizeProblemAsync(db, drive, declaredSize ?? 0, ct) is { } size)
        {
            return size;
        }

        var currentSha = await CurrentShaAsync(db, node, ct);
        var (status, written, _) = await FileService.WriteAsync(db, store, actor, id, body, Source, IsAny(ifMatch!) ? null : currentSha, coalesce: null, ct);
        return await WrittenAsync(db, actor, status, written?.Id ?? id, ct);
    }

    /// <summary>A new file in a folder (null: the top) from a stream: <see cref="AppNameConflict.Fail"/> answers 409 with the item of that name, <see cref="AppNameConflict.Rename"/> takes a free name.</summary>
    public static async Task<AppOutcome<AppItem>> CreateFileAsync(MatDriveDb db, BlobStore store, Actor actor, long? parentId, string? name, AppNameConflict onConflict, Stream body,
        long? declaredSize, CancellationToken ct = default)
    {
        var (clean, problem) = NameRules.Check(name);
        if (problem is not null)
        {
            return AppOutcome<AppItem>.Fail(AppFailure.Invalid, problem, "name");
        }

        var drive = await DriveOfAsync(db, actor, ct);
        if (await FolderProblemAsync(db, drive, parentId, ct) is { } missing)
        {
            return missing;
        }

        if (onConflict == AppNameConflict.Fail && await NameTakenAsync(db, actor, drive.Id, parentId, clean!, null, ct) is { } taken)
        {
            return taken;
        }

        if (await SizeProblemAsync(db, drive, declaredSize ?? 0, ct) is { } size)
        {
            return size;
        }

        return await CommitNewAsync(db, store, actor, drive, parentId, clean!, onConflict, body, ct);
    }

    // ---- versions -----------------------------------------------------------------------------------------------------------------

    public static async Task<AppOutcome<AppVersionList>> VersionsAsync(MatDriveDb db, Actor actor, long id, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id && n.DriveId == drive.Id && n.Kind == NodeKind.File, ct);
        if (node is null)
        {
            return AppOutcome<AppVersionList>.Missing();
        }

        var versions = await db.NodeVersions.AsNoTracking().Where(v => v.NodeId == id).OrderByDescending(v => v.Number).ToListAsync(ct);
        var who = versions.Where(v => v.CreateUserId is not null).Select(v => v.CreateUserId!.Value).Distinct().ToList();
        var names = await db.People.IgnoreQueryFilters().AsNoTracking().Where(p => who.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        return AppOutcome<AppVersionList>.Success(new AppVersionList(id, versions.Select(v => new AppVersion(v.Id, v.Number, v.Size, ETagOf(v.Id), v.Sha256,
            Utc(v.CreateDate), v.Device ?? "Web", v.App, v.Id == node.CurrentVersionId, Utc(WrittenAt(v)), v.Source,
            v.CreateUserId is { } by ? names.GetValueOrDefault(by) : null, v.KeepForever)).ToList()));
    }

    /// <summary>An older version becomes the current one again – as a new version, so the history stays whole.</summary>
    public static async Task<AppOutcome<AppItem>> RestoreVersionAsync(MatDriveDb db, BlobStore store, Actor actor, long id, long versionId, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var node = await LiveAsync(db, drive, id, ct);
        if (node is not { Kind: NodeKind.File } || !await db.NodeVersions.AnyAsync(v => v.Id == versionId && v.NodeId == id, ct))
        {
            return AppOutcome<AppItem>.Missing();
        }

        if (versionId != node.CurrentVersionId && !await FileService.RestoreVersionAsync(db, store, actor, id, versionId, ct))
        {
            return AppOutcome<AppItem>.Fail(AppFailure.QuotaFull, Text.T("Files.QuotaFull"), "quota");
        }

        return await ItemOfAsync(db, actor, id, ct);
    }

    // ---- uploads in pieces --------------------------------------------------------------------------------------------------------

    /// <summary>Starts an upload in pieces: every check of the target (name, folder, ETag, size, space) runs now, before the first byte.</summary>
    public static async Task<AppOutcome<AppUploadState>> StartUploadAsync(MatDriveDb db, Actor actor, AppUploadRequest? request, CancellationToken ct = default)
    {
        if (request is null || request.Size < 0)
        {
            return AppOutcome<AppUploadState>.Fail(AppFailure.Invalid, Text.T("Files.Api.SizeInvalid"), "size");
        }

        var drive = await DriveOfAsync(db, actor, ct);
        var session = new UploadSession
        {
            UserId = actor.UserId!.Value,
            DriveId = drive.Id,
            Size = request.Size,
            ExpiresDate = DateTime.UtcNow.AddHours(AppApi.UploadHours),
            Device = Saves.Device,
            App = Saves.App,
        };

        if (request.ItemId is { } itemId)
        {
            var node = await LiveAsync(db, drive, itemId, ct);
            if (node is not { Kind: NodeKind.File })
            {
                return AppOutcome<AppUploadState>.Missing();
            }

            if (await IfMatchProblemAsync(db, actor, node, request.IfMatch, ct) is { } refused)
            {
                return As<AppUploadState>(refused);
            }

            session.NodeId = node.Id;
            session.ParentId = node.ParentId;
            session.RelativePath = node.Name;
            session.IfMatch = request.IfMatch;
        }
        else
        {
            var (clean, problem) = NameRules.Check(request.Name);
            if (problem is not null)
            {
                return AppOutcome<AppUploadState>.Fail(AppFailure.Invalid, problem, "name");
            }

            if (await FolderProblemAsync(db, drive, request.ParentId, ct) is { } missing)
            {
                return As<AppUploadState>(missing);
            }

            if (request.OnConflict == AppNameConflict.Fail && await NameTakenAsync(db, actor, drive.Id, request.ParentId, clean!, null, ct) is { } taken)
            {
                return As<AppUploadState>(taken);
            }

            session.ParentId = request.ParentId;
            session.RelativePath = clean!;
            session.OnConflict = (int)request.OnConflict;
        }

        if (await SizeProblemAsync(db, drive, request.Size, ct) is { } size)
        {
            return As<AppUploadState>(size);
        }

        db.UploadSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return AppOutcome<AppUploadState>.Success(StateOf(session));
    }

    /// <summary>How much of an upload arrived (to resume it); missing for an upload of somebody else, finished or expired.</summary>
    public static async Task<AppOutcome<AppUploadState>> UploadStateAsync(MatDriveDb db, Actor actor, Guid token, CancellationToken ct = default)
        => await FindUploadAsync(db, actor, token, ct) is { } session ? AppOutcome<AppUploadState>.Success(StateOf(session)) : AppOutcome<AppUploadState>.Missing();

    /// <summary>One piece at <paramref name="offset"/> (a piece sent twice is fine; a gap is refused).</summary>
    public static async Task<AppOutcome<AppUploadState>> AppendAsync(MatDriveDb db, BlobStore store, Actor actor, Guid token, long offset, Stream piece, CancellationToken ct = default)
    {
        if (await FindUploadAsync(db, actor, token, ct) is null)
        {
            return AppOutcome<AppUploadState>.Missing();
        }

        var appended = await FileService.AppendUploadAsync(db, store, actor.UserId!.Value, token, offset, piece, ct);
        if (!appended.Ok)
        {
            return appended.NotAllowed
                ? AppOutcome<AppUploadState>.Missing()
                : AppOutcome<AppUploadState>.Fail(appended.Error == Text.T("Files.TooLarge") ? AppFailure.TooLarge : AppFailure.Invalid, appended.Error ?? string.Empty, "offset");
        }

        var session = await FindUploadAsync(db, actor, token, ct);
        return session is null ? AppOutcome<AppUploadState>.Missing() : AppOutcome<AppUploadState>.Success(StateOf(session));
    }

    /// <summary>Every byte arrived: a new file or a new version, with the checks of a single request (409, 412, the space).</summary>
    public static async Task<AppOutcome<AppItem>> FinishUploadAsync(MatDriveDb db, BlobStore store, Actor actor, Guid token, CancellationToken ct = default)
    {
        var session = await FindUploadAsync(db, actor, token, ct);
        if (session is null)
        {
            return AppOutcome<AppItem>.Missing();
        }

        var path = UploadPath(store, token);
        if (!File.Exists(path) && session.Size == 0)
        {
            await File.WriteAllBytesAsync(path, [], ct);
        }

        if (!File.Exists(path) || new FileInfo(path).Length != session.Size)
        {
            return AppOutcome<AppItem>.Fail(AppFailure.Invalid, Text.T("Files.UploadIncomplete"), "offset");
        }

        var drive = await DriveOfAsync(db, actor, ct);
        AppOutcome<AppItem> result;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous))
        {
            using var origin = Saves.From(session.Device, session.App);
            if (session.NodeId is { } nodeId)
            {
                var node = await LiveAsync(db, drive, nodeId, ct);
                if (node is not { Kind: NodeKind.File })
                {
                    return AppOutcome<AppItem>.Missing();
                }

                if (await IfMatchProblemAsync(db, actor, node, session.IfMatch, ct) is { } refused)
                {
                    return refused;
                }

                var currentSha = await CurrentShaAsync(db, node, ct);
                var (status, written, _) = await FileService.WriteAsync(db, store, actor, nodeId, stream, Source, IsAny(session.IfMatch!) ? null : currentSha, coalesce: null, ct);
                result = await WrittenAsync(db, actor, status, written?.Id ?? nodeId, ct);
            }
            else
            {
                result = await CommitNewAsync(db, store, actor, drive, session.ParentId, session.RelativePath, (AppNameConflict)session.OnConflict, stream, ct);
            }
        }

        if (result.Ok || result.Failure is not (AppFailure.QuotaFull))
        {
            await db.UploadSessions.Where(u => u.Id == session.Id).ExecuteDeleteAsync(ct);
            BlobStore.TryDelete(path);
        }

        return result;
    }

    /// <summary>Gives an upload up (its bytes go); false when there is no such upload.</summary>
    public static async Task<bool> CancelUploadAsync(MatDriveDb db, BlobStore store, Actor actor, Guid token, CancellationToken ct = default)
    {
        var session = await FindUploadAsync(db, actor, token, ct);
        if (session is null)
        {
            return false;
        }

        await db.UploadSessions.Where(u => u.Id == session.Id).ExecuteDeleteAsync(ct);
        BlobStore.TryDelete(UploadPath(store, token));
        return true;
    }

    // ---- the items as the API shows them -------------------------------------------------------------------------------------------

    /// <summary>The ETag of a version: its id in quotes.</summary>
    public static string ETagOf(long versionId) => "\"" + versionId.ToString(CultureInfo.InvariantCulture) + "\"";

    /// <summary>Whether an If-Match header names the current version: "*", or one of its ETags (quoted or not, weak or strong).</summary>
    public static bool Matches(string ifMatch, long? currentVersionId)
    {
        foreach (var part in ifMatch.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part == AppApi.AnyVersion)
            {
                return true;
            }

            var tag = part.StartsWith("W/", StringComparison.Ordinal) ? part[2..] : part;
            if (currentVersionId is { } current && tag.Trim('"') == current.ToString(CultureInfo.InvariantCulture))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Nodes as items: with the path of their folder (one query for every folder above them), their star, their current version.</summary>
    internal static async Task<IReadOnlyList<AppItem>> ItemsAsync(MatDriveDb db, Actor actor, IReadOnlyList<Node> nodes, CancellationToken ct)
    {
        if (nodes.Count == 0)
        {
            return [];
        }

        var ids = nodes.Select(n => n.Id).ToList();
        var above = nodes.SelectMany(n => DriveAccess.IdsOf(n.Path).SkipLast(1)).Distinct().ToList();
        var names = await db.Nodes.AsNoTracking().Where(n => above.Contains(n.Id)).Select(n => new { n.Id, n.Name }).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var stars = (await db.NodeStars.AsNoTracking().Where(s => s.UserId == actor.UserId && ids.Contains(s.NodeId)).Select(s => s.NodeId).ToListAsync(ct)).ToHashSet();
        var versionIds = nodes.Where(n => n.CurrentVersionId is not null).Select(n => n.CurrentVersionId!.Value).ToList();
        var versions = await db.NodeVersions.AsNoTracking().Where(v => versionIds.Contains(v.Id)).Select(v => new { v.Id, v.Number, v.Sha256, v.Device })
            .ToDictionaryAsync(v => v.Id, ct);

        return nodes.Select(n =>
        {
            var file = n.Kind == NodeKind.File;
            var version = n.CurrentVersionId is { } cv && versions.TryGetValue(cv, out var v) ? v : null;
            var location = "/" + string.Join('/', DriveAccess.IdsOf(n.Path).SkipLast(1).Select(id => names.GetValueOrDefault(id, "?")));
            return new AppItem
            {
                Id = n.Id,
                ParentId = n.ParentId,
                Kind = file ? AppItemKind.File : AppItemKind.Folder,
                Name = n.Name,
                Size = file ? n.Size : 0,
                ContentType = file ? n.MimeType ?? FileTypes.MimeOf(n.Name) : null,
                ETag = file && version is not null ? ETagOf(version.Id) : null,
                Sha256 = file ? version?.Sha256 : null,
                Version = file ? version?.Number : null,
                CreatedAt = Utc(n.CreateDate),
                ModifiedAt = Utc(n.ModifiedDate),
                ModifiedBy = file ? version?.Device ?? "Web" : null,
                Location = location,
                IsStarred = stars.Contains(n.Id),
                IsTrashed = n.InTrash,
                TrashedAt = n.TrashedDate is { } t ? Utc(t) : null,
            };
        }).ToList();
    }

    // ---- the steps ----------------------------------------------------------------------------------------------------------------

    /// <summary>The person's own drive ("My Drive"; made at the first call).</summary>
    private static Task<Drive> DriveOfAsync(MatDriveDb db, Actor actor, CancellationToken ct)
        => DriveService.MyDriveAsync(db, actor.UserId ?? throw new InvalidOperationException("The API for apps needs a person."), ct);

    /// <summary>A node of the drive outside the trash, or null.</summary>
    private static Task<Node?> LiveAsync(MatDriveDb db, Drive drive, long id, CancellationToken ct)
        => db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id && n.DriveId == drive.Id && !n.InTrash, ct);

    private static async Task<AppOutcome<AppItem>?> FolderProblemAsync(MatDriveDb db, Drive drive, long? parentId, CancellationToken ct)
        => parentId is { } id && await LiveAsync(db, drive, id, ct) is not { Kind: NodeKind.Folder }
            ? AppOutcome<AppItem>.Fail(AppFailure.NotFound, Text.T("Files.Api.FolderMissing"), "parentId")
            : null;

    private static async Task<AppOutcome<AppItem>?> NameTakenAsync(MatDriveDb db, Actor actor, long driveId, long? parentId, string name, long? except, CancellationToken ct)
    {
        var lower = name.ToLowerInvariant();
        var taken = await db.Nodes.AsNoTracking()
            .FirstOrDefaultAsync(n => n.DriveId == driveId && n.ParentId == parentId && !n.InTrash && n.Name.ToLower() == lower && n.Id != except, ct);
        return taken is null ? null : AppOutcome<AppItem>.Fail(AppFailure.NameTaken, Text.T("Files.NameTaken", taken.Name), "name", (await ItemsAsync(db, actor, [taken], ct))[0]);
    }

    private static async Task<AppOutcome<AppItem>> NameTakenOrInvalidAsync(MatDriveDb db, Actor actor, long driveId, long? parentId, string name, string? error, CancellationToken ct)
        => await NameTakenAsync(db, actor, driveId, parentId, name, null, ct) ?? AppOutcome<AppItem>.Fail(AppFailure.Invalid, error ?? Text.T("Files.NameInvalid"), "name");

    private static async Task<AppOutcome<AppItem>?> IfMatchProblemAsync(MatDriveDb db, Actor actor, Node node, string? ifMatch, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ifMatch))
        {
            return AppOutcome<AppItem>.Fail(AppFailure.IfMatchMissing, Text.T("Files.Api.IfMatchMissing"), "If-Match");
        }

        if (Matches(ifMatch, node.CurrentVersionId))
        {
            return null;
        }

        var current = (await ItemsAsync(db, actor, [node], ct))[0];
        return AppOutcome<AppItem>.Fail(AppFailure.Changed, Text.T("Files.Api.Changed", node.Name, current.ModifiedBy ?? "Web", current.Version ?? 0), "If-Match", current);
    }

    private static async Task<AppOutcome<AppItem>?> SizeProblemAsync(MatDriveDb db, Drive drive, long size, CancellationToken ct)
    {
        var max = await MaxFileAsync(db, ct);
        if (size > max)
        {
            return AppOutcome<AppItem>.Fail(AppFailure.TooLarge, Text.T("Files.TooLarge"), "size");
        }

        return size > 0 && !await FileService.HasRoomAsync(db, drive.Id, size, ct) ? AppOutcome<AppItem>.Fail(AppFailure.QuotaFull, Text.T("Files.QuotaFull"), "quota") : null;
    }

    /// <summary>The largest file of the installation (its setting; no limit as the largest number).</summary>
    private static async Task<long> MaxFileAsync(MatDriveDb db, CancellationToken ct)
        => await FileService.MaxUploadAsync(db, ct) is var max && max > 0 ? max : long.MaxValue;

    private static async Task<string?> CurrentShaAsync(MatDriveDb db, Node node, CancellationToken ct)
        => node.CurrentVersionId is { } cv ? await db.NodeVersions.AsNoTracking().Where(v => v.Id == cv).Select(v => v.Sha256).FirstOrDefaultAsync(ct) : null;

    private static bool IsAny(string ifMatch) => ifMatch.Split(',').Any(p => p.Trim() == AppApi.AnyVersion);

    /// <summary>A new file: exactly its name (409 when somebody took it meanwhile), or a free one.</summary>
    private static async Task<AppOutcome<AppItem>> CommitNewAsync(MatDriveDb db, BlobStore store, Actor actor, Drive drive, long? parentId, string name, AppNameConflict onConflict,
        Stream body, CancellationToken ct)
    {
        if (onConflict == AppNameConflict.Rename)
        {
            var uploaded = await FileService.UploadAsync(db, store, actor, drive.Id, parentId, name, body, UploadMode.KeepBoth, Source, ct);
            if (uploaded.Ok)
            {
                await NodeService.VisitAsync(db, actor.UserId!.Value, uploaded.Value!.Id, ct);
                return await ItemOfAsync(db, actor, uploaded.Value.Id, ct);
            }

            return uploaded.Error == Text.T("Files.QuotaFull")
                ? AppOutcome<AppItem>.Fail(AppFailure.QuotaFull, uploaded.Error, "quota")
                : uploaded.Error == Text.T("Files.TooLarge")
                    ? AppOutcome<AppItem>.Fail(AppFailure.TooLarge, uploaded.Error, "size")
                    : AppOutcome<AppItem>.Fail(AppFailure.Invalid, uploaded.Error ?? Text.T("Files.NameInvalid"), "name");
        }

        var (status, node, _) = await FileService.CreateAsync(db, store, actor, drive.Id, parentId, name, body, Source, ct);
        if (status == WriteStatus.Conflict)
        {
            return await NameTakenOrInvalidAsync(db, actor, drive.Id, parentId, name, null, ct);
        }

        return await WrittenAsync(db, actor, status, node?.Id ?? 0, ct);
    }

    private static async Task<AppOutcome<AppItem>> WrittenAsync(MatDriveDb db, Actor actor, WriteStatus status, long id, CancellationToken ct)
    {
        switch (status)
        {
            case WriteStatus.Written or WriteStatus.Created:
                await NodeService.VisitAsync(db, actor.UserId!.Value, id, ct);
                return await ItemOfAsync(db, actor, id, ct);
            case WriteStatus.Conflict:
                var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id, ct);
                var current = node is null ? null : (await ItemsAsync(db, actor, [node], ct))[0];
                return AppOutcome<AppItem>.Fail(AppFailure.Changed, Text.T("Files.Api.Changed", node?.Name ?? string.Empty, current?.ModifiedBy ?? "Web", current?.Version ?? 0), "If-Match", current);
            case WriteStatus.TooLarge:
                return AppOutcome<AppItem>.Fail(AppFailure.TooLarge, Text.T("Files.TooLarge"), "size");
            case WriteStatus.QuotaFull:
                return AppOutcome<AppItem>.Fail(AppFailure.QuotaFull, Text.T("Files.QuotaFull"), "quota");
            default:
                return AppOutcome<AppItem>.Missing();
        }
    }

    private static async Task<AppOutcome<AppItem>> ItemOfAsync(MatDriveDb db, Actor actor, long id, CancellationToken ct)
    {
        var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id, ct);
        return node is null ? AppOutcome<AppItem>.Missing() : AppOutcome<AppItem>.Success((await ItemsAsync(db, actor, [node], ct))[0]);
    }

    private static async Task<IReadOnlyList<AppCrumb>> CrumbsAsync(MatDriveDb db, Node node, bool includeSelf, CancellationToken ct)
    {
        var chain = DriveAccess.IdsOf(node.Path).ToList();
        if (!includeSelf)
        {
            chain.RemoveAt(chain.Count - 1);
        }

        var names = await db.Nodes.AsNoTracking().Where(n => chain.Contains(n.Id)).Select(n => new { n.Id, n.Name }).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        return chain.Where(names.ContainsKey).Select(id => new AppCrumb(id, names[id])).ToList();
    }

    /// <summary>One page of nodes: folders first, then in the asked order (the name breaks ties).</summary>
    private static async Task<(IReadOnlyList<AppItem> Items, int Total, int Offset, int Limit)> PageAsync(MatDriveDb db, Actor actor, IQueryable<Node> query, AppSort sort,
        bool descending, int offset, int limit, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var from = Math.Max(0, offset);
        var take = Clamp(limit);
        var folders = query.OrderBy(n => n.Kind);
        var ordered = sort switch
        {
            AppSort.Modified => descending ? folders.ThenByDescending(n => n.ModifiedDate) : folders.ThenBy(n => n.ModifiedDate),
            AppSort.Size => descending ? folders.ThenByDescending(n => n.Size) : folders.ThenBy(n => n.Size),
            AppSort.Type => descending ? folders.ThenByDescending(n => n.MimeType) : folders.ThenBy(n => n.MimeType),
            _ => descending ? folders.ThenByDescending(n => n.Name.ToLower()) : folders.ThenBy(n => n.Name.ToLower()),
        };
        var nodes = await ordered.ThenBy(n => n.Name.ToLower()).ThenBy(n => n.Id).Skip(from).Take(take).ToListAsync(ct);
        return (await ItemsAsync(db, actor, nodes, ct), total, from, take);
    }

    private static int Clamp(int limit) => Math.Clamp(limit <= 0 ? 200 : limit, 1, AppApi.MaxPageSize);

    private static string CopyName(Node node)
    {
        var ext = node.Kind == NodeKind.File ? Path.GetExtension(node.Name) : string.Empty;
        var stem = ext.Length > 0 ? node.Name[..^ext.Length] : node.Name;
        return Text.T("Files.CopyOf", stem) + ext;
    }

    private static Task<UploadSession?> FindUploadAsync(MatDriveDb db, Actor actor, Guid token, CancellationToken ct)
        => db.UploadSessions.AsNoTracking().FirstOrDefaultAsync(u => u.Token == token && u.UserId == actor.UserId && u.ExpiresDate > DateTime.UtcNow, ct);

    private static string UploadPath(BlobStore store, Guid token) => Path.Combine(store.TempFolder, token.ToString("N") + ".upload");

    private static AppUploadState StateOf(UploadSession session)
        => new(session.Token, session.Size, session.Received, AppApi.ChunkBytes, Utc(session.ExpiresDate));

    private static AppOutcome<T> As<T>(AppOutcome<AppItem> failure) => new(default, failure.Failure, failure.Error, failure.Field, failure.Current);

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    /// <summary>When the bytes of a version were written last: a save merged into the version moves it (its record's update), else its creation.</summary>
    private static DateTime WrittenAt(NodeVersion version) => version.UpdateDate > version.CreateDate ? version.UpdateDate : version.CreateDate;
}
