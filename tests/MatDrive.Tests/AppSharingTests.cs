using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services;
using MatDrive.Services.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDrive.Tests;

/// <summary>The app with a mail box in memory instead of MatSMTP (what a share tells the person).</summary>
public sealed class SharingServer : WebDavServer
{
    public RecordingMail Mail { get; } = new();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IDriveMail>(Mail);
}

public sealed class RecordingMail : IDriveMail
{
    public ConcurrentQueue<(string To, string Subject, string Text)> Sent { get; } = new();

    public bool CanSend => true;

    public void Send(string to, string toName, string subject, string text) => Sent.Enqueue((to, subject, text));
}

/// <summary>
/// Sharing in the API for apps (<c>/api/v1/drive/items/{id}/shares|links|people</c>, MatCloud contract 1.34.0) in the standalone MatDrive: what MatDrive's desktop app
/// ("Freigeben" in the app and in the Explorer/Finder) does – links with a password, a day and uploads, people by their address with a role and a mail, the address of
/// the item in the browser – with the rules of the browser: only the person's own items, 404 for everything else, the activity marked with the device.
/// </summary>
public sealed class AppSharingTests(SharingServer server) : IClassFixture<SharingServer>
{
    private const string Device = "ANNA-PC";

    private sealed record Person(long Id, string Email, string Password, string Name);

    [DbFact]
    public async Task Links_are_made_changed_and_deleted_and_open_for_anybody()
    {
        var anna = await PersonAsync("Anna");
        var folder = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(null, "Fotos")), HttpStatusCode.Created);
        var file = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Files + "?name=a.txt", Bytes("x"), HttpStatusCode.Created);

        // nothing shared yet: the address of the item in the browser, no links, no people
        var none = await SendAsync<AppShares>(anna, HttpMethod.Get, AppApi.Shares(folder.Id), null, HttpStatusCode.OK);
        Assert.Equal((0, 0, true), (none.Links.Count, none.People.Count, none.CanShare));
        Assert.EndsWith($"/drive/folder/{folder.Id}", none.WebUrl, StringComparison.Ordinal);
        Assert.StartsWith("http", none.WebUrl, StringComparison.Ordinal);

        // a folder link with a password, a day and uploads
        var expires = DateTimeOffset.UtcNow.AddDays(7);
        var link = await SendAsync<AppLink>(anna, HttpMethod.Post, AppApi.Links(folder.Id), Json(new AppLinkRequest("geheim1", false, expires, true)), HttpStatusCode.Created);
        Assert.Equal((true, true, true), (link.HasPassword, link.AllowUpload, link.AllowDownload));
        Assert.Equal(expires.ToUnixTimeSeconds(), link.ExpiresAt!.Value.ToUnixTimeSeconds());
        Assert.Matches("^https?://[^/]+/l/[0-9a-f]{32}$", link.Url);

        // the link opens for anybody (its page asks for the password)
        using (var page = await server.Client.GetAsync(new Uri(link.Url).PathAndQuery))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }

        // the whole state again: the password stays when it is left out, goes with removePassword
        var kept = await SendAsync<AppLink>(anna, HttpMethod.Put, AppApi.Link(folder.Id, link.Id), Json(new AppLinkRequest(AllowUpload: true, Note: "Für Bert")), HttpStatusCode.OK);
        Assert.Equal((true, (DateTimeOffset?)null, "Für Bert"), (kept.HasPassword, kept.ExpiresAt, kept.Note));
        var open = await SendAsync<AppLink>(anna, HttpMethod.Put, AppApi.Link(folder.Id, link.Id), Json(new AppLinkRequest(RemovePassword: true, AllowDownload: false)), HttpStatusCode.OK);
        Assert.Equal((false, false, false, link.Url), (open.HasPassword, open.AllowUpload, open.AllowDownload, open.Url));

        var shares = await SendAsync<AppShares>(anna, HttpMethod.Get, AppApi.Shares(folder.Id), null, HttpStatusCode.OK);
        Assert.Equal([link.Id], shares.Links.Select(l => l.Id));

        // what a link cannot be: uploads into a file, a day in the past, a short password
        Assert.Equal("allowUpload", (await SendAsync<AppConflict>(anna, HttpMethod.Post, AppApi.Links(file.Id), Json(new AppLinkRequest(AllowUpload: true)), HttpStatusCode.BadRequest)).Field);
        Assert.Equal("expiresAt", (await SendAsync<AppConflict>(anna, HttpMethod.Post, AppApi.Links(file.Id), Json(new AppLinkRequest(ExpiresAt: DateTimeOffset.UtcNow.AddDays(-1))), HttpStatusCode.BadRequest)).Field);
        Assert.Equal("password", (await SendAsync<AppConflict>(anna, HttpMethod.Post, AppApi.Links(file.Id), Json(new AppLinkRequest("kurz")), HttpStatusCode.BadRequest)).Field);
        await SendAsync<AppConflict>(anna, HttpMethod.Post, AppApi.Links(file.Id), new StringContent("no json", Encoding.UTF8, "application/json"), HttpStatusCode.BadRequest);
        var fileLink = await SendAsync<AppLink>(anna, HttpMethod.Post, AppApi.Links(file.Id), Json(new AppLinkRequest()), HttpStatusCode.Created);
        Assert.Equal((false, true), (fileLink.HasPassword, fileLink.AllowDownload));

        // a link of another item is not this item's
        await SendAsync<AppConflict>(anna, HttpMethod.Put, AppApi.Link(folder.Id, fileLink.Id), Json(new AppLinkRequest()), HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(anna, HttpMethod.Delete, AppApi.Link(folder.Id, fileLink.Id), null, HttpStatusCode.NotFound);

        // deleted: gone, and the address no longer opens
        await NoContentAsync(anna, HttpMethod.Delete, AppApi.Link(folder.Id, link.Id));
        await SendAsync<AppConflict>(anna, HttpMethod.Delete, AppApi.Link(folder.Id, link.Id), null, HttpStatusCode.NotFound);
        Assert.Empty((await SendAsync<AppShares>(anna, HttpMethod.Get, AppApi.Shares(folder.Id), null, HttpStatusCode.OK)).Links);
        using (var gone = await server.Client.GetAsync(new Uri(link.Url).PathAndQuery))
        {
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }

        // the activity says it came from the device
        await using var db = server.NewDrive();
        var activity = await db.Activities.AsNoTracking().Where(a => a.UserId == anna.Id && a.Action == "link").Select(a => a.Detail).ToListAsync();
        Assert.Contains("created · " + Device, activity);
        Assert.Contains("deleted · " + Device, activity);
    }

    [DbFact]
    public async Task People_are_added_by_address_get_a_mail_change_role_and_are_removed()
    {
        var anna = await PersonAsync("Anna");
        var bert = await PersonAsync("Bert");
        var folder = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(null, "Projekt")), HttpStatusCode.Created);

        var added = await SendAsync<AppSharePerson>(anna, HttpMethod.Post, AppApi.People(folder.Id), Json(new AppShareRequest(bert.Email.ToUpperInvariant())), HttpStatusCode.Created);
        Assert.Equal((bert.Email, "Bert", AppShareRole.Viewer), (added.Email, added.Name, added.Role));

        // Bert got a mail with the address of the folder
        var mail = Assert.Single(server.Mail.Sent, m => m.To == bert.Email);
        Assert.Contains("Projekt", mail.Subject, StringComparison.Ordinal);
        Assert.Contains($"/drive/folder/{folder.Id}", mail.Text, StringComparison.Ordinal);

        // Bert sees it in "Shared with me" (WebDAV), Anna in the list of the item
        var shares = await SendAsync<AppShares>(anna, HttpMethod.Get, AppApi.Shares(folder.Id), null, HttpStatusCode.OK);
        Assert.Equal([added.Id], shares.People.Select(p => p.Id));
        using (var dav = await DavAsync(bert, "/dav/Shared%20with%20me/Projekt/"))
        {
            Assert.Equal(HttpStatusCode.MultiStatus, dav.StatusCode);
        }

        // the role, then a second time, unknown people, the person themselves
        var editor = await SendAsync<AppSharePerson>(anna, HttpMethod.Put, AppApi.Person(folder.Id, added.Id), Json(new AppShareRoleRequest(AppShareRole.Editor)), HttpStatusCode.OK);
        Assert.Equal((added.Id, AppShareRole.Editor), (editor.Id, editor.Role));
        Assert.Equal("email", (await SendAsync<AppConflict>(anna, HttpMethod.Post, AppApi.People(folder.Id), Json(new AppShareRequest(bert.Email)), HttpStatusCode.Conflict)).Field);
        var unknown = await SendAsync<AppConflict>(anna, HttpMethod.Post, AppApi.People(folder.Id), Json(new AppShareRequest("nobody@example.com")), HttpStatusCode.NotFound);
        Assert.Equal("email", unknown.Field);
        Assert.Contains("nobody@example.com", unknown.Message, StringComparison.Ordinal);
        await SendAsync<AppConflict>(anna, HttpMethod.Post, AppApi.People(folder.Id), Json(new AppShareRequest(anna.Email)), HttpStatusCode.BadRequest);
        await SendAsync<AppConflict>(anna, HttpMethod.Post, AppApi.People(folder.Id), Json(new AppShareRequest(" ")), HttpStatusCode.BadRequest);
        await SendAsync<AppConflict>(anna, HttpMethod.Put, AppApi.Person(folder.Id, added.Id + 1000), Json(new AppShareRoleRequest(AppShareRole.Viewer)), HttpStatusCode.NotFound);

        // the sharing ends
        await NoContentAsync(anna, HttpMethod.Delete, AppApi.Person(folder.Id, added.Id));
        await SendAsync<AppConflict>(anna, HttpMethod.Delete, AppApi.Person(folder.Id, added.Id), null, HttpStatusCode.NotFound);
        Assert.Empty((await SendAsync<AppShares>(anna, HttpMethod.Get, AppApi.Shares(folder.Id), null, HttpStatusCode.OK)).People);

        await using var db = server.NewDrive();
        Assert.Contains(await db.Activities.AsNoTracking().Where(a => a.UserId == anna.Id && a.Action == "share").Select(a => a.Detail).ToListAsync(),
            d => d == "Bert · Viewer · " + Device);
    }

    [DbFact]
    public async Task Only_the_owner_shares_and_an_item_of_another_or_in_the_trash_does_not_exist()
    {
        var anna = await PersonAsync("Anna");
        var bert = await PersonAsync("Bert");
        var file = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Files + "?name=geheim.txt", Bytes("x"), HttpStatusCode.Created);
        var link = await SendAsync<AppLink>(anna, HttpMethod.Post, AppApi.Links(file.Id), Json(new AppLinkRequest()), HttpStatusCode.Created);
        var share = await SendAsync<AppSharePerson>(anna, HttpMethod.Post, AppApi.People(file.Id), Json(new AppShareRequest(bert.Email, AppShareRole.Editor)), HttpStatusCode.Created);

        // Bert may edit the file, but it is not in his drive: nothing of its sharing exists for him
        await SendAsync<AppConflict>(bert, HttpMethod.Get, AppApi.Shares(file.Id), null, HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(bert, HttpMethod.Post, AppApi.Links(file.Id), Json(new AppLinkRequest()), HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(bert, HttpMethod.Put, AppApi.Link(file.Id, link.Id), Json(new AppLinkRequest()), HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(bert, HttpMethod.Delete, AppApi.Link(file.Id, link.Id), null, HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(bert, HttpMethod.Post, AppApi.People(file.Id), Json(new AppShareRequest(bert.Email)), HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(bert, HttpMethod.Put, AppApi.Person(file.Id, share.Id), Json(new AppShareRoleRequest(AppShareRole.Viewer)), HttpStatusCode.NotFound);
        await SendAsync<AppConflict>(bert, HttpMethod.Delete, AppApi.Person(file.Id, share.Id), null, HttpStatusCode.NotFound);

        // in the trash it is not shared any more through the API (the browser restores it first)
        await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Item(file.Id) + "/trash", null, HttpStatusCode.OK);
        await SendAsync<AppConflict>(anna, HttpMethod.Get, AppApi.Shares(file.Id), null, HttpStatusCode.NotFound);
        var trashed = await SendAsync<AppItem>(anna, HttpMethod.Get, AppApi.Item(file.Id), null, HttpStatusCode.OK);
        Assert.EndsWith($"/drive/item/{file.Id}", trashed.WebUrl, StringComparison.Ordinal);

        // without the app password: 401
        using var anonymous = await server.Client.GetAsync(AppApi.Shares(file.Id));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [DbFact]
    public async Task An_item_names_its_address_in_the_browser_and_its_versions_say_how_and_by_whom()
    {
        var anna = await PersonAsync("Anna");
        var folder = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Folders, Json(new AppFolderRequest(null, "Ordner")), HttpStatusCode.Created);
        var file = await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Files + $"?name=b.txt&parentId={folder.Id}", Bytes("v1"), HttpStatusCode.Created);
        var item = await SendAsync<AppItem>(anna, HttpMethod.Get, AppApi.Item(file.Id), null, HttpStatusCode.OK);
        Assert.EndsWith($"/drive/item/{file.Id}", item.WebUrl, StringComparison.Ordinal);
        Assert.EndsWith($"/drive/folder/{folder.Id}", (await SendAsync<AppItem>(anna, HttpMethod.Get, AppApi.Item(folder.Id), null, HttpStatusCode.OK)).WebUrl, StringComparison.Ordinal);
        Assert.Null((await SendAsync<AppListing>(anna, HttpMethod.Get, AppApi.Items + $"?parentId={folder.Id}", null, HttpStatusCode.OK)).Items[0].WebUrl);

        await SendAsync<AppItem>(anna, HttpMethod.Put, AppApi.Content(file.Id), Bytes("v22"), HttpStatusCode.OK, ifMatch: file.ETag);
        var versions = (await SendAsync<AppVersionList>(anna, HttpMethod.Get, AppApi.Item(file.Id) + "/versions", null, HttpStatusCode.OK)).Versions;
        await SendAsync<AppItem>(anna, HttpMethod.Post, AppApi.Item(file.Id) + $"/versions/{versions[1].Id}/restore", null, HttpStatusCode.OK);
        versions = (await SendAsync<AppVersionList>(anna, HttpMethod.Get, AppApi.Item(file.Id) + "/versions", null, HttpStatusCode.OK)).Versions;

        Assert.Equal([3, 2, 1], versions.Select(v => v.Number));
        Assert.Equal(["restore", "app", "app"], versions.Select(v => v.Origin));
        Assert.All(versions, v => Assert.Equal((Device, "Anna", false), (v.Source, v.CreatedBy, v.KeepForever)));
        Assert.Equal([2L, 3L, 2L], versions.Select(v => v.Size));
        Assert.All(versions, v => Assert.True(v.ModifiedAt >= v.CreatedAt));
        Assert.Equal(versions[2].Sha256, versions[0].Sha256);

        // the bytes of a version carry its ETag
        using var old = await RawAsync(anna, HttpMethod.Get, AppApi.Item(file.Id) + $"/versions/{versions[1].Id}/content");
        Assert.Equal((versions[1].ETag, "v22"), (old.Headers.ETag!.Tag, await old.Content.ReadAsStringAsync()));
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------

    private async Task<Person> PersonAsync(string name)
    {
        await using var db = server.NewDb();
        var user = new User { Email = $"{name.ToLowerInvariant()}.{Guid.NewGuid():N}@example.com", DisplayName = name, PasswordHash = string.Empty };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var password = await AppPasswords.CreateAsync(db, user.Id, "Apps");
        await using var drive = server.NewDrive();
        await PeopleService.ChangeAsync(drive, UserAdmin.PersonOf(user), _ => { });
        return new Person(user.Id, user.Email, password.Value!, name);
    }

    private static ByteArrayContent Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private static JsonContent Json<T>(T value) => JsonContent.Create(value, options: AppApi.Json);

    private static AuthenticationHeaderValue Basic(Person person)
        => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(person.Email + ":" + person.Password)));

    private async Task<HttpResponseMessage> DavAsync(Person person, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), path);
        request.Headers.Authorization = Basic(person);
        request.Headers.Add("Depth", "0");
        return await server.Client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> RawAsync(Person person, HttpMethod method, string url, HttpContent? content = null, string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = Basic(person);
        request.Headers.Add("X-Device-Name", Device);
        request.Headers.Add("X-App", "matdrive");
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await server.Client.SendAsync(request);
    }

    private async Task<T> SendAsync<T>(Person person, HttpMethod method, string url, HttpContent? content, HttpStatusCode expected, string? ifMatch = null)
    {
        using var response = await RawAsync(person, method, url, content, ifMatch);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{method} {url}: {(int)response.StatusCode} {body}");
        return System.Text.Json.JsonSerializer.Deserialize<T>(body, AppApi.Json)!;
    }

    private async Task NoContentAsync(Person person, HttpMethod method, string url)
    {
        using var response = await RawAsync(person, method, url);
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"{method} {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }
}
