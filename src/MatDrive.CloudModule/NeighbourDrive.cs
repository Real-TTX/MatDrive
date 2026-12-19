using MatCloud.Modules;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services;
using MatDrive.Services.Files;

namespace MatDrive.CloudModule;

/// <summary>
/// My Drive of one account for the module of another app of this MatCloud (MatCloud.Modules 1.7, <see cref="ICloudDrive"/>): MatNote keeps the notes of a person as files
/// there (MatNote docs/DRIVE.md step 5), also while nobody is in the browser. It is the API for apps without HTTP: the same business layer
/// (<see cref="AppItems"/>, <see cref="AppChanges"/>), so the same rules for names, versions, the trash and the space, and only the person's own drive. The versions and
/// the activity name the app, like those of a device.
/// </summary>
internal sealed class NeighbourDrive(MatDriveDb db, BlobStore store, DriveOptions where, CloudAccount account, string app, string appName) : ICloudDrive
{
    private readonly Services.Files.Actor _actor = Services.Files.Actor.Of(account.Id);

    public Task<CloudDriveItem?> FindAsync(long id, CancellationToken ct = default)
        => AsAppAsync(async () => await AppItems.GetAsync(db, _actor, id, ct) is { Ok: true, Value: { } item } ? Item(item) : null, ct);

    public Task<IReadOnlyList<CloudDriveItem>?> ListAsync(long? folderId, CancellationToken ct = default)
        => AsAppAsync<IReadOnlyList<CloudDriveItem>?>(async () =>
        {
            var items = new List<CloudDriveItem>();
            while (true)
            {
                var page = await AppItems.ListAsync(db, _actor, folderId, AppSort.Name, false, items.Count, AppApi.MaxPageSize, ct);
                if (!page.Ok)
                {
                    return null;
                }

                items.AddRange(page.Value!.Items.Select(Item));
                if (page.Value.Items.Count == 0 || items.Count >= page.Value.Total)
                {
                    return items;
                }
            }
        }, ct);

    public Task<Stream?> OpenReadAsync(long id, CancellationToken ct = default)
        => AsAppAsync<Stream?>(async () =>
        {
            var file = await AppItems.GetAsync(db, _actor, id, ct) is { Ok: true, Value: { Kind: AppItemKind.File, IsTrashed: false } }
                ? await FileService.OpenAsync(db, store, _actor, id, ct: ct)
                : null;
            return file is null ? null : File.OpenRead(file.PhysicalPath);
        }, ct);

    public Task<CloudDriveChanges> ChangesAsync(string cursor, CancellationToken ct = default)
        => AsAppAsync(async () =>
        {
            var page = await AppChanges.ChangesAsync(db, _actor, cursor, AppApi.MaxChangeLimit, where.ChangeSettle, ct);
            return new CloudDriveChanges(page.Cursor, [.. page.Changes.Select(c => new CloudDriveChange(c.Id, c.Item is { } item && !c.Removed ? Item(item) : null))], page.HasMore, page.Reset);
        }, ct);

    public Task<bool> WaitAsync(string cursor, TimeSpan timeout, CancellationToken ct = default)
        => AsAppAsync(async () => (await AppChanges.WaitAsync(db, _actor, cursor, (int)Math.Clamp(timeout.TotalSeconds, 0, AppApi.MaxWaitSeconds), where.ChangeSettle, ct)).Changed, ct);

    public Task<CloudDriveAnswer> CreateFolderAsync(long? parentId, string name, CancellationToken ct = default)
        => AnswerAsync(() => AppItems.CreateFolderAsync(db, _actor, parentId, name, ct), ct);

    public Task<CloudDriveAnswer> CreateFileAsync(long? parentId, string name, Stream content, long size, CancellationToken ct = default)
        => AnswerAsync(() => AppItems.CreateFileAsync(db, store, _actor, parentId, name, AppNameConflict.Fail, content, size, ct), ct);

    public Task<CloudDriveAnswer> WriteAsync(long id, string etag, Stream content, long size, CancellationToken ct = default)
        => AnswerAsync(() => AppItems.SaveVersionAsync(db, store, _actor, id, etag, content, size, ct), ct);

    public Task<CloudDriveAnswer> RenameAsync(long id, string name, CancellationToken ct = default) => AnswerAsync(() => AppItems.RenameAsync(db, _actor, id, name, ct), ct);

    public Task<CloudDriveAnswer> MoveAsync(long id, long? parentId, CancellationToken ct = default) => AnswerAsync(() => AppItems.MoveAsync(db, _actor, id, parentId, ct), ct);

    public Task<CloudDriveAnswer> TrashAsync(long id, CancellationToken ct = default) => AnswerAsync(() => AppItems.TrashAsync(db, _actor, id, ct), ct);

    public Task<CloudDriveAnswer> RestoreAsync(long id, CancellationToken ct = default) => AnswerAsync(() => AppItems.RestoreAsync(db, _actor, id, ct), ct);

    public Task<CloudDriveFailure> DeleteAsync(long id, CancellationToken ct = default)
        => AsAppAsync(async () => Failure((await AppItems.DeleteAsync(db, store, _actor, id, ct)).Failure), ct);

    private Task<CloudDriveAnswer> AnswerAsync(Func<Task<AppOutcome<AppItem>>> change, CancellationToken ct)
        => AsAppAsync(async () =>
        {
            var outcome = await change();
            return outcome.Ok ? CloudDriveAnswer.Success(Item(outcome.Value!)) : CloudDriveAnswer.Fail(Failure(outcome.Failure), outcome.Current is { } current ? Item(current) : null);
        }, ct);

    /// <summary>The account is a person of MatDrive (they may never have opened the Drive), and what is written names the app.</summary>
    private async Task<T> AsAppAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await PeopleService.EnsureAsync(db, CloudDriveHost.Person(account), ct: ct);
        using var saves = Saves.From(appName, app, isSync: true);
        using var activity = ActivityLog.From(appName);
        return await work();
    }

    private CloudDriveItem Item(AppItem item)
    {
        var folder = item.Kind == AppItemKind.Folder;
        var page = folder ? $"/drive/folder/{item.Id}" : MarkdownView.IsMarkdown(item.Name, item.Size) ? $"/drive/view/{item.Id}" : $"/drive/item/{item.Id}";
        return new CloudDriveItem(item.Id, item.ParentId, folder, item.Name, item.Size, item.ETag, item.Sha256, item.IsTrashed, where.At(page));
    }

    private static CloudDriveFailure Failure(AppFailure failure) => failure switch
    {
        AppFailure.None => CloudDriveFailure.None,
        AppFailure.NotFound => CloudDriveFailure.NotFound,
        AppFailure.NameTaken => CloudDriveFailure.NameTaken,
        AppFailure.Changed => CloudDriveFailure.Changed,
        AppFailure.QuotaFull => CloudDriveFailure.Full,
        _ => CloudDriveFailure.Refused,
    };
}
