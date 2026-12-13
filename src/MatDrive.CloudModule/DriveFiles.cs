using MatCloud.Modules;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Localization;
using MatDrive.Services.Files;
using Microsoft.EntityFrameworkCore;
using Actor = MatCloud.Modules.Actor;

namespace MatDrive.CloudModule;

/// <summary>
/// The Drive as a file source of MatCloud (MatCloud.Modules 1.3, MatCloud docs/OFFICE-IN-MATCLOUD.md): the files of the person's own drive for the handlers of other
/// modules (the office module's editors), through MatDrive's business layer of the API for apps (<see cref="AppItems"/>: the same rules, ETags and versions as
/// MatCloud's <c>DriveContract</c>). Only MatCloud calls it, with the person in the browser; a file of another drive, a folder or one in the trash is missing.
/// </summary>
internal sealed class DriveFileSource(MatDriveDb db, BlobStore store, DriveOptions where) : ICloudFileSource
{
    public async Task<CloudFileInfo?> InfoAsync(Actor actor, string id, CancellationToken ct)
        => Id(id) is { } nodeId && await FileAsync(actor, nodeId, ct) is { } item ? Info(item) : null;

    public async Task<Stream?> OpenReadAsync(Actor actor, string id, CancellationToken ct)
    {
        if (Id(id) is not { } nodeId || await FileAsync(actor, nodeId, ct) is null)
        {
            return null;
        }

        var opened = await AppItems.OpenAsync(db, store, Person(actor), nodeId, null, ct);
        return opened.Ok ? File.OpenRead(opened.Value!.PhysicalPath) : null;
    }

    public async Task<CloudFileSave> SaveAsync(Actor actor, string id, Stream content, string ifMatch, string app, CancellationToken ct)
    {
        if (Id(id) is not { } nodeId || await FileAsync(actor, nodeId, ct) is null)
        {
            return CloudFileSave.Missing();
        }

        using (Saves.From(null, app))
        {
            return await SavedAsync(actor, await AppItems.SaveVersionAsync(db, store, Person(actor), nodeId, ifMatch, content, null, ct), ct);
        }
    }

    public async Task<CloudFileSave> CreateAsync(Actor actor, string placeId, string name, Stream content, string app, CancellationToken ct)
    {
        if (Id(placeId) is not { } placeNode || await ItemAsync(actor, placeNode, ct) is not { IsTrashed: false } place)
        {
            return CloudFileSave.Missing();
        }

        var folder = place.Kind == AppItemKind.Folder ? place.Id : place.ParentId;
        using (Saves.From(null, app))
        {
            return await SavedAsync(actor, await AppItems.CreateFileAsync(db, store, Person(actor), folder, name, AppNameConflict.Rename, content, null, ct), ct);
        }
    }

    private async Task<CloudFileSave> SavedAsync(Actor actor, AppOutcome<AppItem> outcome, CancellationToken ct)
        => outcome.Ok ? CloudFileSave.Success(Info((await ItemAsync(actor, outcome.Value!.Id, ct))!))
            : outcome.Failure == AppFailure.NotFound ? CloudFileSave.Missing()
            : outcome.Failure == AppFailure.Changed && outcome.Current is { } current ? CloudFileSave.Changed(Info(current))
            : CloudFileSave.Fail(outcome.Error ?? Text.T("Files.Api.NotFound"));

    private async Task<AppItem?> FileAsync(Actor actor, long id, CancellationToken ct)
        => await ItemAsync(actor, id, ct) is { Kind: AppItemKind.File, IsTrashed: false } item ? item : null;

    private async Task<AppItem?> ItemAsync(Actor actor, long id, CancellationToken ct)
    {
        // the browser only; a person who never came to the Drive has no files here (and gets no drive made by a look from another module)
        if (actor.DeviceId is not null || !await db.People.AnyAsync(p => p.Id == actor.UserId, ct))
        {
            return null;
        }

        var found = await AppItems.GetAsync(db, Person(actor), id, ct);
        return found.Ok ? found.Value : null;
    }

    /// <summary>The file as MatCloud tells it: where it is (the folders above it) and the page of that folder.</summary>
    private CloudFileInfo Info(AppItem item)
    {
        var crumbs = item.Ancestors ?? [];
        var place = string.Join(" › ", new[] { Text.T("Drive.My") }.Concat(crumbs.Select(c => c.Name)));
        var folder = item.ParentId is { } parent ? where.At($"/drive/folder/{parent}") : where.At("/drive");
        return new CloudFileInfo(new CloudFileRef(DriveModule.Id, item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)), item.Name, item.Size,
            item.ETag ?? string.Empty, CanWrite: true, place, folder);
    }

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
}
