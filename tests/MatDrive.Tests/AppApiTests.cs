using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Services;
using MatDrive.Services.Accounts;

namespace MatDrive.Tests;

/// <summary>
/// The API for apps (<c>/api/v1/drive</c>, MatCloud's <c>DriveContract</c>) in the standalone MatDrive, with an app password: what MatCloud's Drive does for the
/// devices of the app <c>drive</c> (MatDrive) and the office apps (its tests DriveApiTests and DriveTests, ported), now done by MatDrive (docs/CLOUD-MODULE.md). The whole app in memory,
/// one database for the class (the fixture of the WebDAV tests), every test with its own people.
/// </summary>
public sealed class AppApiTests(WebDavServer server) : IClassFixture<WebDavServer>
{
    private sealed record Person(long Id, string Email, string Password);

    [DbFact]
    public async Task An_office_app_opens_and_saves_a_document_and_is_told_when_somebody_saved_in_between()
    {
        var anna = await PersonAsync("Anna");
        var created = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Files + "?name=Angebot.docx", Bytes("v1"), HttpStatusCode.Created, device: "ANNA-PC", app: "write");
        Assert.Equal(("Angebot.docx", AppItemKind.File, 1, "ANNA-PC", "/"), (created.Name, created.Kind, created.Version, created.ModifiedBy, created.Location));
        Assert.Equal($"\"{created.ETag!.Trim('"')}\"", created.ETag);

        // open: the bytes and the ETag of the version
        using (var open = await RawAsync(anna, HttpMethod.Get, AppApi.Content(created.Id)))
        {
            Assert.Equal(HttpStatusCode.OK, open.StatusCode);
            Assert.Equal(created.ETag, open.Headers.ETag!.Tag);
            Assert.Equal("v1", await open.Content.ReadAsStringAsync());
        }

        // save on that version: a new version named after the device and the app
        var saved = await SendAsync<AppItem>(anna, HttpMethod.Put, AppApi.Content(created.Id), Bytes("v2"), HttpStatusCode.OK, ifMatch: created.ETag, device: "ANNA-PC", app: "write");
        Assert.Equal(2, saved.Version);
        Assert.NotEqual(created.ETag, saved.ETag);

        // a second device saved in between: 412 with the file as it is now
        var stale = await SendAsync<AppConflict>(anna, HttpMethod.Put, AppApi.Content(created.Id), Bytes("lost"), HttpStatusCode.PreconditionFailed, ifMatch: created.ETag, device: "LAPTOP");
        Assert.Equal(saved.ETag, stale.Current!.ETag);
        Assert.Equal("If-Match", stale.Field);

        // never by accident: without If-Match 428, with * it overwrites
        await SendAsync<AppConflict>(anna, HttpMethod.Put, AppApi.Content(created.Id), Bytes("x"), (HttpStatusCode)428);
        var overwritten = await SendAsync<AppItem>(anna, HttpMethod.Put, AppApi.Content(created.Id), Bytes("v3"), HttpStatusCode.OK, ifMatch: "*", device: "LAPTOP", app: "write");
        Assert.Equal((3, "LAPTOP"), (overwritten.Version, overwritten.ModifiedBy));

        var versions = await SendAsync<AppVersionList>(anna, HttpMethod.Get, AppApi.Item(created.Id) + "/versions", null, HttpStatusCode.OK);
        Assert.Equal([3, 2, 1], versions.Versions.Select(v => v.Number));
        Assert.Equal(("LAPTOP", "write", true), (versions.Versions[0].Source, versions.Versions[0].App, versions.Versions[0].IsCurrent));

        // an older version comes back as a new one, and its bytes can be read
        var restored = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Item(created.Id) + $"/versions/{versions.Versions[2].Id}/restore", null, HttpStatusCode.OK);
        Assert.Equal(4, restored.Version);
        using var old = await RawAsync(anna, HttpMethod.Get, AppApi.Item(created.Id) + $"/versions/{versions.Versions[1].Id}/content");
        Assert.Equal("v2", await old.Content.ReadAsStringAsync());

        // "Recent" knows it, with the app
        var recent = await SendAsync<AppItemPage>(anna, HttpMethod.Get, AppApi.Recent, null, HttpStatusCode.OK);
        Assert.Equal(created.Id, recent.Items[0].Id);
    }

    [DbFact]
    public async Task The_status_codes_of_the_contract()
    {
        var bert = await PersonAsync("Bert");
        var folder = await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(null, "Projekte")), HttpStatusCode.Created);

        // a name that would change on a file system is refused, never changed
        foreach (var bad in new[] { "a/b", "CON.txt", "Bericht.", " ", "..", "x|y" })
        {
            var refused = await SendAsync<AppConflict>(bert, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(null, bad)), HttpStatusCode.BadRequest);
            Assert.Equal("name", refused.Field);
        }

        // a taken name: 409 with the item that has it (whatever the case)
        var taken = await SendAsync<AppConflict>(bert, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(null, "projekte")), HttpStatusCode.Conflict);
        Assert.Equal(folder.Id, taken.Current!.Id);

        // a new file: fail (409) or a free name
        var file = await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Files + $"?parentId={folder.Id}&name=Plan.txt", Bytes("a"), HttpStatusCode.Created);
        Assert.Equal("/Projekte", file.Location);
        await SendAsync<AppConflict>(bert, HttpMethod.Post, AppApi.Files + $"?parentId={folder.Id}&name=plan.txt", Bytes("b"), HttpStatusCode.Conflict);
        var copy = await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Files + $"?parentId={folder.Id}&name=Plan.txt&onConflict=rename", Bytes("b"), HttpStatusCode.Created);
        Assert.Equal("Plan (2).txt", copy.Name);

        // a folder never goes into itself; a move to the top; a name taken there
        var inner = await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(folder.Id, "Innen")), HttpStatusCode.Created);
        await SendAsync<AppConflict>(bert, HttpMethod.Post, AppApi.Item(folder.Id) + "/move", Json(new AppMoveRequest(inner.Id)), HttpStatusCode.Conflict);
        var moved = await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Item(file.Id) + "/move", Json(new AppMoveRequest(null)), HttpStatusCode.OK);
        Assert.Equal(("/", (long?)null), (moved.Location, moved.ParentId));
        await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Files + $"?parentId={folder.Id}&name=Plan.txt", Bytes("c"), HttpStatusCode.Created);
        await SendAsync<AppConflict>(bert, HttpMethod.Post, AppApi.Item(moved.Id) + "/move", Json(new AppMoveRequest(folder.Id)), HttpStatusCode.Conflict);

        // copies: "Copy of" in the same folder, its own name elsewhere
        var sameFolder = await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Item(moved.Id) + "/copy", Json(new AppCopyRequest(null)), HttpStatusCode.Created);
        Assert.NotEqual(moved.Name, sameFolder.Name);
        Assert.EndsWith(".txt", sameFolder.Name, StringComparison.Ordinal);
        var elsewhere = await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Item(moved.Id) + "/copy", Json(new AppCopyRequest(inner.Id)), HttpStatusCode.Created);
        Assert.Equal("Plan.txt", elsewhere.Name);

        // rename: 409 when taken, else the new name
        await SendAsync<AppConflict>(bert, HttpMethod.Post, AppApi.Item(sameFolder.Id) + "/rename", Json(new AppRenameRequest("PLAN.txt")), HttpStatusCode.Conflict);
        Assert.Equal("Notiz.txt", (await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Item(sameFolder.Id) + "/rename", Json(new AppRenameRequest("Notiz.txt")), HttpStatusCode.OK)).Name);

        // unknown: 404; delete for good only from the trash
        await SendAsync<AppConflict>(bert, HttpMethod.Get, AppApi.Item(999_999_999), null, HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(bert, HttpMethod.Delete, AppApi.Item(moved.Id), null, HttpStatusCode.Conflict);
        var trashed = await SendAsync<AppItem>(bert, HttpMethod.Post, AppApi.Item(moved.Id) + "/trash", null, HttpStatusCode.OK);
        Assert.True(trashed.IsTrashed);
        Assert.Contains((await SendAsync<AppItemPage>(bert, HttpMethod.Get, AppApi.TrashList, null, HttpStatusCode.OK)).Items, i => i.Id == moved.Id);
        using (var deleted = await RawAsync(bert, HttpMethod.Delete, AppApi.Item(moved.Id)))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        await SendAsync<AppConflict>(bert, HttpMethod.Get, AppApi.Item(moved.Id), null, HttpStatusCode.NotFound);

        // stars and search
        using (var star = await RawAsync(bert, HttpMethod.Post, AppApi.Item(folder.Id) + "/star"))
        {
            Assert.Equal(HttpStatusCode.NoContent, star.StatusCode);
        }

        Assert.Equal(folder.Id, (await SendAsync<AppItemPage>(bert, HttpMethod.Get, AppApi.Starred, null, HttpStatusCode.OK)).Items.Single().Id);
        Assert.True((await SendAsync<AppItem>(bert, HttpMethod.Get, AppApi.Item(folder.Id), null, HttpStatusCode.OK)).IsStarred);
        Assert.Equal(3, (await SendAsync<AppItemPage>(bert, HttpMethod.Get, AppApi.Search + "?q=plan", null, HttpStatusCode.OK)).Total);

        // a listing: folders first, with the folder and its path
        var listing = await SendAsync<AppListing>(bert, HttpMethod.Get, AppApi.Items + $"?parentId={folder.Id}", null, HttpStatusCode.OK);
        Assert.Equal(AppItemKind.Folder, listing.Items[0].Kind);
        Assert.Equal("Projekte", listing.Folder!.Name);
        Assert.Equal([folder.Id], listing.Ancestors.Select(a => a.Id));
    }

    [DbFact]
    public async Task An_item_restored_from_the_trash_whose_folder_is_still_there_comes_back_at_the_top()
    {
        var cleo = await PersonAsync("Cleo");
        var folder = await SendAsync<AppItem>(cleo, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(null, "Alt")), HttpStatusCode.Created);
        var file = await SendAsync<AppItem>(cleo, HttpMethod.Post, AppApi.Files + $"?parentId={folder.Id}&name=a.txt", Bytes("a"), HttpStatusCode.Created);
        await SendAsync<AppItem>(cleo, HttpMethod.Post, AppApi.Item(file.Id) + "/trash", null, HttpStatusCode.OK);
        await SendAsync<AppItem>(cleo, HttpMethod.Post, AppApi.Item(folder.Id) + "/trash", null, HttpStatusCode.OK);

        // the folder still lies in the trash: the file comes back at the top, the folder stays where it is
        var back = await SendAsync<AppItem>(cleo, HttpMethod.Post, AppApi.Item(file.Id) + "/restore", null, HttpStatusCode.OK);
        Assert.Equal(((long?)null, false, "/"), (back.ParentId, back.IsTrashed, back.Location));
    }

    [DbFact]
    public async Task A_large_file_goes_up_in_pieces_resumes_and_checks_the_version_at_the_end()
    {
        var dora = await PersonAsync("Dora");
        var bytes = Encoding.UTF8.GetBytes(new string('x', 250_000));
        var start = await SendAsync<AppUploadState>(dora, HttpMethod.Post, AppApi.Uploads, Json(new AppUploadRequest(bytes.Length, null, "Film.bin")), HttpStatusCode.Created, device: "DORA-PC");
        Assert.Equal(AppApi.ChunkBytes, start.ChunkBytes);

        var piece = 100_000;
        await SendAsync<AppUploadState>(dora, HttpMethod.Put, $"{AppApi.Uploads}/{start.Id:D}/chunk?offset=0", new ByteArrayContent(bytes[..piece]), HttpStatusCode.OK);
        // a break: the app asks how much arrived and goes on from there (a piece sent twice is fine)
        var state = await SendAsync<AppUploadState>(dora, HttpMethod.Get, $"{AppApi.Uploads}/{start.Id:D}", null, HttpStatusCode.OK);
        Assert.Equal(piece, state.Received);
        await SendAsync<AppUploadState>(dora, HttpMethod.Put, $"{AppApi.Uploads}/{start.Id:D}/chunk?offset=0", new ByteArrayContent(bytes[..piece]), HttpStatusCode.OK);
        for (var offset = piece; offset < bytes.Length; offset += piece)
        {
            var end = Math.Min(bytes.Length, offset + piece);
            await SendAsync<AppUploadState>(dora, HttpMethod.Put, $"{AppApi.Uploads}/{start.Id:D}/chunk?offset={offset}", new ByteArrayContent(bytes[offset..end]), HttpStatusCode.OK);
        }

        var made = await SendAsync<AppItem>(dora, HttpMethod.Post, $"{AppApi.Uploads}/{start.Id:D}/finish", null, HttpStatusCode.OK, device: "DORA-PC");
        Assert.Equal((bytes.Length, "DORA-PC"), (made.Size, made.ModifiedBy));
        using (var back = await RawAsync(dora, HttpMethod.Get, AppApi.Content(made.Id)))
        {
            Assert.Equal(bytes, await back.Content.ReadAsByteArrayAsync());
        }

        // a new version in pieces checks If-Match at the start and again at the end
        await SendAsync<AppConflict>(dora, HttpMethod.Post, AppApi.Uploads, Json(new AppUploadRequest(3, ItemId: made.Id)), (HttpStatusCode)428);
        var version = await SendAsync<AppUploadState>(dora, HttpMethod.Post, AppApi.Uploads, Json(new AppUploadRequest(3, ItemId: made.Id, IfMatch: made.ETag)), HttpStatusCode.Created);
        await SendAsync<AppUploadState>(dora, HttpMethod.Put, $"{AppApi.Uploads}/{version.Id:D}/chunk?offset=0", Bytes("abc"), HttpStatusCode.OK);
        await SendAsync<AppItem>(dora, HttpMethod.Put, AppApi.Content(made.Id), Bytes("in between"), HttpStatusCode.OK, ifMatch: made.ETag);
        var late = await SendAsync<AppConflict>(dora, HttpMethod.Post, $"{AppApi.Uploads}/{version.Id:D}/finish", null, HttpStatusCode.PreconditionFailed);
        Assert.Equal(2, late.Current!.Version);

        // given up: the upload is gone
        var given = await SendAsync<AppUploadState>(dora, HttpMethod.Post, AppApi.Uploads, Json(new AppUploadRequest(10, null, "x.bin")), HttpStatusCode.Created);
        using (var cancel = await RawAsync(dora, HttpMethod.Delete, $"{AppApi.Uploads}/{given.Id:D}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        }

        await SendAsync<AppConflict>(dora, HttpMethod.Get, $"{AppApi.Uploads}/{given.Id:D}", null, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task The_space_counts_and_refuses_what_does_not_fit()
    {
        var emil = await PersonAsync("Emil", quota: 10);
        var quota = await SendAsync<AppQuota>(emil, HttpMethod.Get, AppApi.Quota, null, HttpStatusCode.OK);
        Assert.Equal((0L, (long?)10, AppApi.MaxSimpleUploadBytes, AppApi.ChunkBytes), (quota.UsedBytes, quota.QuotaBytes, quota.MaxSimpleUploadBytes, quota.ChunkBytes));

        var file = await SendAsync<AppItem>(emil, HttpMethod.Post, AppApi.Files + "?name=a.txt", Bytes("123456"), HttpStatusCode.Created);
        await SendAsync<AppConflict>(emil, HttpMethod.Post, AppApi.Files + "?name=b.txt", Bytes("123456"), HttpStatusCode.InsufficientStorage);
        await SendAsync<AppConflict>(emil, HttpMethod.Post, AppApi.Uploads, Json(new AppUploadRequest(100, null, "big.bin")), HttpStatusCode.InsufficientStorage);
        Assert.Equal(6, (await SendAsync<AppQuota>(emil, HttpMethod.Get, AppApi.Quota, null, HttpStatusCode.OK)).UsedBytes);
        Assert.Equal(1, file.Version);
    }

    /// <summary>MatDrive on the phone hides what is not named here, so every word needs its route.</summary>
    [DbFact]
    public async Task The_server_says_what_it_can()
    {
        var hanna = await PersonAsync("Hanna");
        var can = await SendAsync<AppCapabilities>(hanna, HttpMethod.Get, AppApi.Capabilities, null, HttpStatusCode.OK);
        Assert.Equal("MatDrive", can.Product);
        Assert.Matches(@"^[1-9]\d*\.\d+\.\d+$", can.Version); // the package's version, not the 0.1.0 of the assembly
        Assert.Equal(AppCapabilities.All, can.Can);
        Assert.Equal((AppApi.MaxSimpleUploadBytes, AppApi.ChunkBytes), (can.MaxSimpleUploadBytes, can.ChunkBytes));
        Assert.Equal((await SendAsync<AppQuota>(hanna, HttpMethod.Get, AppApi.Quota, null, HttpStatusCode.OK)).MaxFileBytes, can.MaxFileBytes);

        // only for somebody who is signed in, as every route here
        using var anonymous = new HttpRequestMessage(HttpMethod.Get, AppApi.Capabilities);
        using var refused = await server.Client.SendAsync(anonymous);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [DbFact]
    public async Task Only_the_person_reaches_their_drive_and_an_app_signs_in()
    {
        var fritz = await PersonAsync("Fritz");
        var greta = await PersonAsync("Greta");
        var file = await SendAsync<AppItem>(fritz, HttpMethod.Post, AppApi.Files + "?name=geheim.txt", Bytes("x"), HttpStatusCode.Created);

        // another person: it does not exist for them
        await SendAsync<AppConflict>(greta, HttpMethod.Get, AppApi.Item(file.Id), null, HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(greta, HttpMethod.Get, AppApi.Content(file.Id), null, HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(greta, HttpMethod.Put, AppApi.Content(file.Id), Bytes("y"), HttpStatusCode.NotFound, ifMatch: "*");

        // without the app password: 401 with the challenge
        using var anonymous = new HttpRequestMessage(HttpMethod.Get, AppApi.Items);
        using var refused = await server.Client.SendAsync(anonymous);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("Basic", refused.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------

    private async Task<Person> PersonAsync(string name, long? quota = null)
    {
        await using var db = server.NewDb();
        var user = new User { Email = $"{name.ToLowerInvariant()}.{Guid.NewGuid():N}@example.com", DisplayName = name, PasswordHash = string.Empty };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var password = await AppPasswords.CreateAsync(db, user.Id, "Apps");
        await using var drive = server.NewDrive();
        await PeopleService.ChangeAsync(drive, UserAdmin.PersonOf(user), p => p.QuotaBytes = quota);
        return new Person(user.Id, user.Email, password.Value!);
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
