using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services;
using MatDrive.Services.Accounts;
using MatDrive.Services.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDrive.Tests;

/// <summary>The app with a settle time of 0: the cursor of the feed passes every change at once (the settle time has its own test on the business layer).</summary>
public sealed class SyncServer : WebDavServer
{
    protected override void ConfigureServices(IServiceCollection services)
        => ((DriveOptions)services.Last(d => d.ServiceType == typeof(DriveOptions)).ImplementationInstance!).ChangeSettle = TimeSpan.Zero;
}

/// <summary>
/// The feed of changes of the API for apps (<c>/api/v1/drive/changes</c> and <c>/changes/wait</c>, docs/CLOUD-MODULE.md): what a desktop client sees of the person's drive
/// in the standalone MatDrive – the live tree from the start, then exactly what changed (rename, move, trash, restore, delete for good, a new version, an item that left the
/// drive), page by page, a reset for a cursor that is too old, and a wait that answers at once when something changed.
/// </summary>
public sealed class AppChangesTests(SyncServer server) : IClassFixture<SyncServer>
{
    private sealed record Person(long Id, string Email, string Password);

    [DbFact]
    public async Task The_feed_lists_the_live_tree_from_the_start_then_exactly_what_changed()
    {
        var anna = await PersonAsync("Anna");
        var folder = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(null, "Projekte")), HttpStatusCode.Created);
        var a = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Files + $"?parentId={folder.Id}&name=a.txt", Bytes("a"), HttpStatusCode.Created);
        var b = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Files + "?name=b.txt", Bytes("b"), HttpStatusCode.Created);
        var old = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Files + "?name=alt.txt", Bytes("x"), HttpStatusCode.Created);
        await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Item(old.Id) + "/trash", null, HttpStatusCode.OK);

        // from the start: the live tree, nothing of the trash
        var start = await ChangesAsync(anna, null);
        Assert.False(start.Reset);
        Assert.False(start.HasMore);
        Assert.Equal(new[] { folder.Id, a.Id, b.Id }.Order(), start.Changes.Select(c => c.Id).Order());
        Assert.All(start.Changes, c => Assert.False(c.Removed));
        var fileA = start.Changes.Single(c => c.Id == a.Id).Item!;
        Assert.Equal((folder.Id, AppItemKind.File, "a.txt", 1L, a.ETag, a.Sha256), (fileA.ParentId!.Value, fileA.Kind, fileA.Name, fileA.Size, fileA.ETag, fileA.Sha256));
        Assert.Null(start.Changes.Single(c => c.Id == folder.Id).Item!.ParentId);
        Assert.Matches("^[0-9]+$", start.Cursor);
        var zero = await ChangesAsync(anna, "0");
        Assert.Equal(start.Cursor, zero.Cursor);
        Assert.Equal(start.Changes.Select(c => c.Id), zero.Changes.Select(c => c.Id));

        // nothing changed: nothing, the same cursor
        var quiet = await ChangesAsync(anna, start.Cursor);
        Assert.Empty(quiet.Changes);
        Assert.Equal(start.Cursor, quiet.Cursor);

        // rename
        await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Item(a.Id) + "/rename", Json(new AppRenameRequest("Brief.txt")), HttpStatusCode.OK);
        var renamed = await ChangesAsync(anna, quiet.Cursor);
        Assert.Equal("Brief.txt", renamed.Changes.Single(c => c.Id == a.Id).Item!.Name);

        // move into the folder
        await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Item(b.Id) + "/move", Json(new AppMoveRequest(folder.Id)), HttpStatusCode.OK);
        var moved = await ChangesAsync(anna, renamed.Cursor);
        Assert.Equal(folder.Id, moved.Changes.Single(c => c.Id == b.Id).Item!.ParentId);

        // a new version: the new ETag and checksum
        var saved = await SendAsync<AppItem>(anna, HttpMethod.Put, AppApi.Content(a.Id), Bytes("a2"), HttpStatusCode.OK, ifMatch: a.ETag, device: "ANNA-PC");
        var version = await ChangesAsync(anna, moved.Cursor);
        var v2 = version.Changes.Single(c => c.Id == a.Id).Item!;
        Assert.Equal((saved.ETag, saved.Sha256, 2, "ANNA-PC"), (v2.ETag, v2.Sha256, v2.Version!.Value, v2.ModifiedBy));
        Assert.NotEqual(a.ETag, v2.ETag);

        // the folder into the trash: it and everything in it are removed
        await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Item(folder.Id) + "/trash", null, HttpStatusCode.OK);
        var trashed = await ChangesAsync(anna, version.Cursor);
        Assert.Equal(new[] { folder.Id, a.Id, b.Id }.Order(), trashed.Changes.Select(c => c.Id).Order());
        Assert.All(trashed.Changes, c => Assert.True(c.Removed && c.Item is null));

        // and back
        await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Item(folder.Id) + "/restore", null, HttpStatusCode.OK);
        var restored = await ChangesAsync(anna, trashed.Cursor);
        Assert.Equal(new[] { folder.Id, a.Id, b.Id }.Order(), restored.Changes.Where(c => !c.Removed).Select(c => c.Id).Order());

        // deleted for good: a tombstone says removed
        await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Item(b.Id) + "/trash", null, HttpStatusCode.OK);
        using (var deleted = await RawAsync(anna, HttpMethod.Delete, AppApi.Item(b.Id)))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        var gone = await ChangesAsync(anna, restored.Cursor);
        Assert.True(gone.Changes.Single(c => c.Id == b.Id).Removed);
        await using (var db = server.NewDrive())
        {
            Assert.Single(await db.NodeTombstones.AsNoTracking().Where(t => t.NodeId == b.Id).ToListAsync());
        }

        // every item once per page, in its latest state, also across many changes
        var all = await ChangesAsync(anna, start.Cursor);
        Assert.Equal(all.Changes.Count, all.Changes.Select(c => c.Id).Distinct().Count());
        Assert.True(all.Changes.Single(c => c.Id == b.Id).Removed);
        Assert.Equal("Brief.txt", all.Changes.Single(c => c.Id == a.Id).Item!.Name);

        // the raw JSON: camelCase, a removed item with "item": null
        using var raw = await RawAsync(anna, HttpMethod.Get, AppApi.Changes + "?cursor=" + Uri.EscapeDataString(restored.Cursor));
        var json = await raw.Content.ReadAsStringAsync();
        Assert.Contains("\"cursor\":", json, StringComparison.Ordinal);
        Assert.Contains("\"hasMore\":false", json, StringComparison.Ordinal);
        Assert.Contains("\"reset\":false", json, StringComparison.Ordinal);
        Assert.Contains($"{{\"id\":{b.Id},\"removed\":true,\"item\":null}}", json, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task Another_persons_drive_and_an_item_moved_out_of_the_drive()
    {
        var bert = await PersonAsync("Bert");
        var cleo = await PersonAsync("Cleo");
        var file = await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Files + "?name=team.txt", Bytes("t"), HttpStatusCode.Created);
        Assert.Empty((await ChangesAsync(cleo, null)).Changes);

        var before = await ChangesAsync(bert, null);
        Assert.Contains(before.Changes, c => c.Id == file.Id);

        // into a shared drive: it left My Drive
        await using (var db = server.NewDrive())
        {
            var team = await DriveService.CreateSharedAsync(db, bert.Id, new DriveInput("Team", null, null));
            Assert.True((await NodeService.MoveAsync(db, Actor.Of(bert.Id), [file.Id], team.Value!.Id, null)).Ok);
        }

        var after = await ChangesAsync(bert, before.Cursor);
        Assert.True(after.Changes.Single(c => c.Id == file.Id).Removed);
        Assert.Empty((await ChangesAsync(bert, null)).Changes);
    }

    [DbFact]
    public async Task The_feed_comes_in_pages()
    {
        var dora = await PersonAsync("Dora");
        var ids = new List<long>();
        for (var i = 0; i < 7; i++)
        {
            ids.Add((await SendAsync<AppItem>(dora, HttpMethod.Post, AppApi.Files + $"?name=f{i}.txt", Bytes("x"), HttpStatusCode.Created)).Id);
        }

        var seen = new List<long>();
        string? cursor = null;
        var pages = 0;
        AppChangePage page;
        do
        {
            page = await ChangesAsync(dora, cursor, limit: 3);
            Assert.True(page.Changes.Count <= 3);
            seen.AddRange(page.Changes.Select(c => c.Id));
            cursor = page.Cursor;
            pages++;
        }
        while (page.HasMore);

        Assert.Equal(3, pages);
        Assert.Equal(ids, seen);

        // a limit out of range is brought into it
        Assert.Equal(7, (await ChangesAsync(dora, null, limit: 5000)).Changes.Count);
    }

    [DbFact]
    public async Task A_cursor_that_is_too_old_or_unknown_asks_for_a_reset()
    {
        var emil = await PersonAsync("Emil");
        var file = await SendAsync<AppItem>(emil, HttpMethod.Post, AppApi.Files + "?name=weg.txt", Bytes("x"), HttpStatusCode.Created);
        var before = await ChangesAsync(emil, null);
        await SendAsync<AppItem>(emil, HttpMethod.Post, AppApi.Item(file.Id) + "/trash", null, HttpStatusCode.OK);
        using (await RawAsync(emil, HttpMethod.Delete, AppApi.Item(file.Id)))
        {
        }

        var now = await ChangesAsync(emil, before.Cursor);
        Assert.True(now.Changes.Single().Removed);

        // the tombstone is older than 90 days: the housekeeping removes it and the old cursor may have missed it
        await using (var db = server.NewDrive())
        {
            await db.NodeTombstones.Where(t => t.NodeId == file.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.CreateDate, DateTime.UtcNow.AddDays(-91)));
            Assert.True(await AppChanges.PurgeTombstonesAsync(db, DateTime.UtcNow) >= 1);
            Assert.True((await db.Settings.AsNoTracking().SingleAsync()).ChangeHorizon > 0);
        }

        var reset = await ChangesAsync(emil, before.Cursor);
        Assert.Equal((true, true, "0"), (reset.Reset, reset.HasMore, reset.Cursor));
        Assert.Empty(reset.Changes);
        Assert.False((await ChangesAsync(emil, now.Cursor)).Reset);

        // unknown, and beyond the sequence (a database restored from a backup)
        Assert.True((await ChangesAsync(emil, "abc")).Reset);
        Assert.True((await ChangesAsync(emil, "5:3")).Reset);
        Assert.True((await ChangesAsync(emil, "999999999999")).Reset);
        Assert.True((await SendAsync<AppChangesWait>(emil, HttpMethod.Get, AppApi.ChangesWait + "?cursor=abc&timeout=30", null, HttpStatusCode.OK)).Changed);
    }

    [DbFact]
    public async Task The_wait_answers_when_something_changed_or_after_its_time()
    {
        var fritz = await PersonAsync("Fritz");

        // an empty drive from the start: nothing to fetch
        var empty = await SendAsync<AppChangesWait>(fritz, HttpMethod.Get, AppApi.ChangesWait + "?timeout=0", null, HttpStatusCode.OK);
        Assert.Equal((false, "0"), (empty.Changed, empty.Cursor));

        await SendAsync<AppItem>(fritz, HttpMethod.Post, AppApi.Files + "?name=a.txt", Bytes("a"), HttpStatusCode.Created);
        var page = await ChangesAsync(fritz, null);
        Assert.True((await SendAsync<AppChangesWait>(fritz, HttpMethod.Get, AppApi.ChangesWait + "?cursor=0&timeout=30", null, HttpStatusCode.OK)).Changed);

        // nothing new: after the timeout
        var clock = Stopwatch.StartNew();
        var quiet = await SendAsync<AppChangesWait>(fritz, HttpMethod.Get, AppApi.ChangesWait + $"?cursor={page.Cursor}&timeout=1", null, HttpStatusCode.OK);
        Assert.Equal((false, page.Cursor), (quiet.Changed, quiet.Cursor));
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));

        // a change while it waits: at once (the save wakes it), long before its time
        clock.Restart();
        var waiting = SendAsync<AppChangesWait>(fritz, HttpMethod.Get, AppApi.ChangesWait + $"?cursor={page.Cursor}&timeout=60", null, HttpStatusCode.OK);
        await Task.Delay(300);
        Assert.False(waiting.IsCompleted);
        await SendAsync<AppItem>(fritz, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(null, "Neu")), HttpStatusCode.Created);
        var woke = await waiting;
        Assert.True(woke.Changed);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
        Assert.Single((await ChangesAsync(fritz, page.Cursor)).Changes);

        // a change of another process (a bulk update without a save of this one) is found by the next round
        var next = await ChangesAsync(fritz, page.Cursor);
        clock.Restart();
        var round = SendAsync<AppChangesWait>(fritz, HttpMethod.Get, AppApi.ChangesWait + $"?cursor={next.Cursor}&timeout=60", null, HttpStatusCode.OK);
        await Task.Delay(300);
        await using (var db = server.NewDrive())
        {
            var drive = await DriveService.MyDriveAsync(db, fritz.Id);
            await db.Nodes.Where(n => n.DriveId == drive.Id).ExecuteUpdateAsync(s => s.SetProperty(n => n.Description, "x"));
        }

        Assert.True((await round).Changed);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------

    private async Task<Person> PersonAsync(string name)
    {
        await using var db = server.NewDb();
        var user = new User
        {
            Email = $"{name.ToLowerInvariant()}.{Guid.NewGuid():N}@example.com",
            DisplayName = name,
            PasswordHash = string.Empty,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var appPassword = await AppPasswords.CreateAsync(db, user.Id, "Apps");
        await using var drive = server.NewDrive();
        await PeopleService.EnsureAsync(drive, UserAdmin.PersonOf(user));
        return new Person(user.Id, user.Email, appPassword.Value!);
    }

    private Task<AppChangePage> ChangesAsync(Person person, string? cursor, int? limit = null)
    {
        var query = new List<string>();
        if (cursor is not null)
        {
            query.Add("cursor=" + Uri.EscapeDataString(cursor));
        }

        if (limit is not null)
        {
            query.Add("limit=" + limit);
        }

        return SendAsync<AppChangePage>(person, HttpMethod.Get, AppApi.Changes + (query.Count > 0 ? "?" + string.Join('&', query) : string.Empty), null, HttpStatusCode.OK);
    }

    private static ByteArrayContent Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private static JsonContent Json<T>(T value) => JsonContent.Create(value, options: AppApi.Json);

    private async Task<HttpResponseMessage> RawAsync(Person person, HttpMethod method, string url, HttpContent? content = null, string? ifMatch = null, string? device = null,
        string? app = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(person.Email + ":" + person.Password)));
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (device is not null)
        {
            request.Headers.Add("X-Device-Name", device);
        }

        if (app is not null)
        {
            request.Headers.Add("X-App", app);
        }

        return await server.Client.SendAsync(request);
    }

    private async Task<T> SendAsync<T>(Person person, HttpMethod method, string url, HttpContent? content, HttpStatusCode expected, string? ifMatch = null, string? device = null,
        string? app = null)
    {
        using var response = await RawAsync(person, method, url, content, ifMatch, device, app);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{method} {url}: {(int)response.StatusCode} {body}");
        return System.Text.Json.JsonSerializer.Deserialize<T>(body, AppApi.Json)!;
    }
}

/// <summary>
/// The settle time of the feed on the business layer (transactions commit out of order): a change younger than it is delivered but the cursor does not pass it, the wait
/// answers once it settled, and a page full of young changes still moves on.
/// </summary>
public sealed class AppChangesSettleTests
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(10);

    [DbFact]
    public async Task A_young_change_is_delivered_again_until_it_settled()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ida = await t.AddUserAsync("Ida");
        var actor = Actor.Of(ida.Id);
        var folder = (await AppItems.CreateFolderAsync(t.Db, actor, null, "A")).Value!;

        // young: delivered, but the cursor stays before it ("settled:delivered")
        var first = await AppChanges.ChangesAsync(t.Db, actor, null, 500, Long);
        Assert.Equal(folder.Id, first.Changes.Single().Id);
        Assert.StartsWith("0:", first.Cursor, StringComparison.Ordinal);
        var again = await AppChanges.ChangesAsync(t.Db, actor, first.Cursor, 500, Long);
        Assert.Equal(folder.Id, again.Changes.Single().Id);
        Assert.Equal(first.Cursor, again.Cursor);

        // the wait does not answer for what was delivered already, only once it settled
        Assert.False((await AppChanges.WaitAsync(t.Db, actor, first.Cursor, 0, Long)).Changed);
        Assert.True((await AppChanges.WaitAsync(t.Db, actor, first.Cursor, 0, TimeSpan.Zero)).Changed);

        // settled: the cursor passes it
        var settled = await AppChanges.ChangesAsync(t.Db, actor, first.Cursor, 500, TimeSpan.Zero);
        Assert.Matches("^[0-9]+$", settled.Cursor);
        Assert.Empty((await AppChanges.ChangesAsync(t.Db, actor, settled.Cursor, 500, Long)).Changes);
        Assert.False((await AppChanges.WaitAsync(t.Db, actor, settled.Cursor, 0, Long)).Changed);

        // a new change beyond the delivered one wakes the wait at once, even while it is young
        await AppItems.CreateFolderAsync(t.Db, actor, null, "B");
        Assert.True((await AppChanges.WaitAsync(t.Db, actor, settled.Cursor, 0, Long)).Changed);
    }

    [DbFact]
    public async Task A_page_full_of_young_changes_moves_on_and_the_trash_is_left_out_from_the_start()
    {
        await using var t = await TestDatabase.CreateAsync();
        var jan = await t.AddUserAsync("Jan");
        var actor = Actor.Of(jan.Id);
        var ids = new List<long>();
        foreach (var name in new[] { "A", "B", "C" })
        {
            ids.Add((await AppItems.CreateFolderAsync(t.Db, actor, null, name)).Value!.Id);
        }

        var page1 = await AppChanges.ChangesAsync(t.Db, actor, null, 2, Long);
        Assert.True(page1.HasMore);
        Assert.Matches("^[0-9]+$", page1.Cursor);
        var page2 = await AppChanges.ChangesAsync(t.Db, actor, page1.Cursor, 2, Long);
        Assert.False(page2.HasMore);
        Assert.Equal(ids, page1.Changes.Concat(page2.Changes).Select(c => c.Id));

        // only the trash: nothing to list from the start, and the cursor moves past it once it settled (no endless "changed")
        await AppItems.TrashAsync(t.Db, actor, ids[0]);
        await AppItems.TrashAsync(t.Db, actor, ids[1]);
        await AppItems.TrashAsync(t.Db, actor, ids[2]);
        var fromStart = await AppChanges.ChangesAsync(t.Db, actor, null, 500, TimeSpan.Zero);
        Assert.Empty(fromStart.Changes);
        Assert.NotEqual("0", fromStart.Cursor);
        Assert.False((await AppChanges.WaitAsync(t.Db, actor, fromStart.Cursor, 0, TimeSpan.Zero)).Changed);
        Assert.False((await AppChanges.WaitAsync(t.Db, actor, null, 0, TimeSpan.Zero)).Changed);
    }

    [DbFact]
    public async Task The_trigger_numbers_every_insert_and_update_and_leaves_tombstones()
    {
        await using var t = await TestDatabase.CreateAsync();
        var kai = await t.AddUserAsync("Kai");
        var actor = Actor.Of(kai.Id);
        var folder = (await AppItems.CreateFolderAsync(t.Db, actor, null, "A")).Value!;
        var before = await t.Db.Nodes.AsNoTracking().Where(n => n.Id == folder.Id).Select(n => n.ChangeSeq).SingleAsync();
        Assert.True(before > 0);

        // a bulk update without the change tracker takes a new number too
        await t.Db.Nodes.Where(n => n.Id == folder.Id).ExecuteUpdateAsync(s => s.SetProperty(n => n.Description, "x"));
        var after = await t.Db.Nodes.AsNoTracking().Where(n => n.Id == folder.Id).Select(n => n.ChangeSeq).SingleAsync();
        Assert.True(after > before);

        // a hard delete leaves a tombstone with a later number
        await t.Db.Nodes.Where(n => n.Id == folder.Id).ExecuteDeleteAsync();
        var tombstone = await t.Db.NodeTombstones.AsNoTracking().SingleAsync(x => x.NodeId == folder.Id);
        Assert.True(tombstone.ChangeSeq > after);

        // the erasure of the person takes the tombstones of their drive with it
        await PersonDataService.EraseAsync(t.Db, new BlobStore(new DriveOptions { FilesDirectory = Directory.CreateTempSubdirectory("matdrive-erase-").FullName }), kai.Id);
        Assert.Empty(await t.Db.NodeTombstones.AsNoTracking().ToListAsync());
    }
}
