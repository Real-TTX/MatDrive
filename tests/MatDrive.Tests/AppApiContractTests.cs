using System.Text.Json;
using MatDrive.Api;

namespace MatDrive.Tests;

/// <summary>
/// The API for apps speaks MatCloud's <c>DriveContract</c> on the wire (MatCloud.Contract/Drive/DriveContract.cs, read on 2026-12-12 from MatCloud origin/dev 799a009):
/// the same routes, limits, names of the JSON properties and enum values. MatDrive does not reference MatCloud, so the contract is written down here; a change on
/// either side fails this test and is decided on purpose (docs/CLOUD-MODULE.md, "The contract of the devices").
/// </summary>
public sealed class AppApiContractTests
{
    [Fact]
    public void The_routes_and_limits_are_those_of_the_drive_contract()
    {
        Assert.Equal("/api/v1/drive", AppApi.Root);
        Assert.Equal(["/api/v1/drive/items", "/api/v1/drive/files", "/api/v1/drive/folders", "/api/v1/drive/search", "/api/v1/drive/recent", "/api/v1/drive/starred",
            "/api/v1/drive/trash", "/api/v1/drive/quota", "/api/v1/drive/capabilities", "/api/v1/drive/uploads"],
            [AppApi.Items, AppApi.Files, AppApi.Folders, AppApi.Search, AppApi.Recent, AppApi.Starred, AppApi.TrashList, AppApi.Quota, AppApi.Capabilities, AppApi.Uploads]);
        Assert.Equal("/api/v1/drive/items/7/content", AppApi.Content(7));

        // the feed of changes (MatCloud contract 1.33.0: DriveContract.Changes, ChangesWait)
        Assert.Equal(("/api/v1/drive/changes", "/api/v1/drive/changes/wait"), (AppApi.Changes, AppApi.ChangesWait));
        Assert.Equal((500, 1000, 55, 90, "0"), (AppApi.DefaultChangeLimit, AppApi.MaxChangeLimit, AppApi.DefaultWaitSeconds, AppApi.MaxWaitSeconds, AppApi.StartCursor));
        Assert.Equal((64L * 1024 * 1024, 8 * 1024 * 1024, 16 * 1024 * 1024, 500, 24, "*"),
            (AppApi.MaxSimpleUploadBytes, AppApi.ChunkBytes, AppApi.MaxChunkBytes, AppApi.MaxPageSize, AppApi.UploadHours, AppApi.AnyVersion));
    }

    [Fact]
    public void The_json_has_the_names_of_the_drive_contract()
    {
        var item = new AppItem
        {
            Id = 1, ParentId = 2, Kind = AppItemKind.File, Name = "a", Size = 3, ContentType = "t", ETag = "\"4\"", Sha256 = "s", Version = 1,
            CreatedAt = DateTimeOffset.UnixEpoch, ModifiedAt = DateTimeOffset.UnixEpoch, ModifiedBy = "Web", Location = "/", IsStarred = true, IsTrashed = true,
            TrashedAt = DateTimeOffset.UnixEpoch, Ancestors = [new AppCrumb(2, "b")],
        };
        Assert.Equal(["id", "parentId", "kind", "name", "size", "contentType", "eTag", "sha256", "version", "createdAt", "modifiedAt", "modifiedBy", "location", "isStarred",
            "isTrashed", "trashedAt", "ancestors"], Names(item));
        Assert.Equal("File", Element(item).GetProperty("kind").GetString());
        Assert.Equal(["folder", "ancestors", "items", "total", "offset", "limit"], Names(new AppListing(item, [], [], 0, 0, 1)));
        Assert.Equal(["items", "total", "offset", "limit"], Names(new AppItemPage([], 0, 0, 1)));
        Assert.Equal(["id", "size", "received", "chunkBytes", "expiresAt"], Names(new AppUploadState(Guid.Empty, 1, 0, 1, DateTimeOffset.UnixEpoch)));
        Assert.Equal(["id", "number", "size", "eTag", "sha256", "createdAt", "source", "app", "isCurrent", "keepForever"],
            Names(new AppVersion(1, 1, 1, "\"1\"", "s", DateTimeOffset.UnixEpoch, "Web", "write", true)));
        Assert.Equal(["itemId", "versions"], Names(new AppVersionList(1, [])));
        Assert.Equal(["usedBytes", "quotaBytes", "trashBytes", "olderVersionsBytes", "maxFileBytes", "maxSimpleUploadBytes", "chunkBytes"],
            Names(new AppQuota(1, 2, 3, 4, 5, 6, 7)));
        Assert.Equal(["product", "version", "can", "maxFileBytes", "maxSimpleUploadBytes", "chunkBytes"], Names(new AppCapabilities("MatDrive", "1", [], 1, 2, 3)));
        Assert.Equal(["message", "field", "current"], Names(new AppConflict("m", "f", item)));
        Assert.Equal(["size", "parentId", "name", "itemId", "ifMatch", "onConflict"], Names(new AppUploadRequest(1, 2, "n", 3, "i", AppNameConflict.Rename)));
        Assert.Equal("Rename", Element(new AppUploadRequest(1, OnConflict: AppNameConflict.Rename)).GetProperty("onConflict").GetString());

        // what the apps send reads back (enums by name)
        var request = JsonSerializer.Deserialize<AppUploadRequest>("""{"size":5,"itemId":9,"ifMatch":"\"3\"","onConflict":"Fail"}""", AppApi.Json)!;
        Assert.Equal((5L, 9L, "\"3\"", AppNameConflict.Fail), (request.Size, request.ItemId!.Value, request.IfMatch, request.OnConflict));
        Assert.Equal([AppSort.Name, AppSort.Modified, AppSort.Size, AppSort.Type], Enum.GetValues<AppSort>());

        // the feed: a removed item says "item": null
        Assert.Equal(["cursor", "hasMore", "reset", "changes"], Names(new AppChangePage("4711", false, false, [])));
        Assert.Equal(["id", "removed", "item"], Names(new AppChange(1, true, null)));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, Element(new AppChange(1, true, null)).GetProperty("item").ValueKind);
        Assert.Equal(["changed", "cursor"], Names(new AppChangesWait(true, "4711")));

        // contract 1.34.0: the address of an item in the browser, more of a version, sharing
        Assert.Equal("https://x/drive/item/1", Element(item with { WebUrl = "https://x/drive/item/1" }).GetProperty("webUrl").GetString());
        Assert.Equal(["id", "number", "size", "eTag", "sha256", "createdAt", "source", "app", "isCurrent", "modifiedAt", "origin", "createdBy", "keepForever"],
            Names(new AppVersion(1, 1, 1, "\"1\"", "s", DateTimeOffset.UnixEpoch, "Web", "write", true, DateTimeOffset.UnixEpoch, "app", "Anna", false)));
        var link = new AppLink(1, "https://x/l/abc", true, DateTimeOffset.UnixEpoch, true, true, "n", 2, 3, DateTimeOffset.UnixEpoch);
        Assert.Equal(["id", "url", "hasPassword", "expiresAt", "allowUpload", "allowDownload", "note", "visits", "downloads", "createdAt"], Names(link));
        var person = new AppSharePerson(4, "bert@example.com", "Bert", AppShareRole.Editor, DateTimeOffset.UnixEpoch);
        Assert.Equal(["id", "email", "name", "role", "createdAt"], Names(person));
        Assert.Equal("Editor", Element(person).GetProperty("role").GetString());
        Assert.Equal(["webUrl", "links", "people", "canShare"], Names(new AppShares("https://x/drive/item/1", [link], [person], true)));
        Assert.Equal(["password", "removePassword", "expiresAt", "allowUpload", "allowDownload", "note"], Names(new AppLinkRequest("secret", false, DateTimeOffset.UnixEpoch, true, true, "n")));
        Assert.Equal(["email", "role"], Names(new AppShareRequest("bert@example.com", AppShareRole.Viewer)));
        Assert.Equal(["role"], Names(new AppShareRoleRequest(AppShareRole.Editor)));
        var asked = JsonSerializer.Deserialize<AppShareRequest>("""{"email":"bert@example.com","role":"Editor"}""", AppApi.Json)!;
        Assert.Equal(AppShareRole.Editor, asked.Role);
        var linkAsked = JsonSerializer.Deserialize<AppLinkRequest>("""{"expiresAt":"2030-01-31T22:59:59Z"}""", AppApi.Json)!;
        Assert.Equal((true, false, (string?)null), (linkAsked.AllowDownload, linkAsked.AllowUpload, linkAsked.Password));
        Assert.Equal(("/api/v1/drive/items/7/shares", "/api/v1/drive/items/7/links", "/api/v1/drive/items/7/links/3", "/api/v1/drive/items/7/people", "/api/v1/drive/items/7/people/4"),
            (AppApi.Shares(7), AppApi.Links(7), AppApi.Link(7, 3), AppApi.People(7), AppApi.Person(7, 4)));
    }

    private static JsonElement Element<T>(T value) => JsonSerializer.SerializeToElement(value, AppApi.Json);

    private static List<string> Names<T>(T value) => [.. Element(value).EnumerateObject().Select(p => p.Name)];
}
