using System.Text.Json;
using System.Text.Json.Serialization;

namespace MatDrive.Api;

/// <summary>
/// The API for apps of MatDrive (<c>/api/v1/drive</c>): the files and folders of the person's own drive for the apps of a device – MatDrive's desktop and the office
/// apps open, save, upload and browse here. Its paths, bodies, status codes and the meaning of <c>ETag</c>/<c>If-Match</c> are those of MatCloud's
/// <c>DriveContract</c> (the "MatCloud drive" the apps already speak), so an app talks to MatCloud's Drive module and to a standalone MatDrive alike
/// (docs/CLOUD-MODULE.md, "The contract of the devices"). The types are MatDrive's own: the product knows nothing of MatCloud.
/// <para>
/// Opening and saving: GET <see cref="Content"/> answers the bytes and the header <c>ETag</c> of the version (<c>"&lt;version id&gt;"</c>); PUT with
/// <c>If-Match: &lt;that ETag&gt;</c> saves a new version (200 + the item), 412 + <see cref="AppConflict"/> when somebody saved in between, 428 without If-Match
/// (<c>*</c> overwrites). A new file: POST <see cref="Files"/> (up to <see cref="MaxSimpleUploadBytes"/>), larger ones in pieces through <see cref="Uploads"/>.
/// Errors are <c>{"message", "field"}</c>; 409 and 412 carry <c>current</c>, the item as it is: 400 a bad value, 404 not found (also an item that is not the
/// person's), 409 the name is taken (or a move into itself, a delete outside the trash), 412, 413 too large, 416 a bad range, 428, 507 the space is full.
/// </para>
/// </summary>
public static class AppApi
{
    public const string Root = "/api/v1/drive";

    public const string Items = Root + "/items";

    public const string Files = Root + "/files";

    public const string Folders = Root + "/folders";

    public const string Search = Root + "/search";

    public const string Recent = Root + "/recent";

    public const string Starred = Root + "/starred";

    public const string TrashList = Root + "/trash";

    public const string Quota = Root + "/quota";

    /// <summary>What this server can (<see cref="AppCapabilities"/>): an app hides what is not in it. A server without this route is one of before it.</summary>
    public const string Capabilities = Root + "/capabilities";

    public const string Uploads = Root + "/uploads";

    /// <summary>
    /// GET ?cursor=&amp;limit=: the feed of changes of the person's drive since a cursor → <see cref="AppChangePage"/> (no cursor or <c>0</c>: the whole live tree).
    /// The cursor is a string to keep as it is (<c>"4711"</c>, also <c>"4711:4720"</c> while the last changes are younger than a few seconds).
    /// </summary>
    public const string Changes = Root + "/changes";

    /// <summary>GET ?cursor=&amp;timeout=: waits until there is a change beyond the cursor (or the timeout, in seconds) → <see cref="AppChangesWait"/>.</summary>
    public const string ChangesWait = Changes + "/wait";

    public static string Item(long id) => $"{Items}/{id}";

    public static string Content(long id) => $"{Item(id)}/content";

    /// <summary>GET: who an item is shared with and its links → <see cref="AppShares"/> (MatCloud contract 1.34.0).</summary>
    public static string Shares(long id) => $"{Item(id)}/shares";

    /// <summary>POST <see cref="AppLinkRequest"/>: a new link of an item → 201 <see cref="AppLink"/>.</summary>
    public static string Links(long id) => $"{Item(id)}/links";

    /// <summary>PUT <see cref="AppLinkRequest"/> (the whole state of the link; a password left out stays): changes a link → <see cref="AppLink"/>; DELETE → 204.</summary>
    public static string Link(long id, long linkId) => $"{Links(id)}/{linkId}";

    /// <summary>POST <see cref="AppShareRequest"/>: shares an item with a person → 201 <see cref="AppSharePerson"/> (404 when nobody has that address or name).</summary>
    public static string People(long id) => $"{Item(id)}/people";

    /// <summary>PUT <see cref="AppShareRoleRequest"/>: the role of a person → <see cref="AppSharePerson"/>; DELETE → 204 (the sharing ends).</summary>
    public static string Person(long id, long shareId) => $"{People(id)}/{shareId}";

    /// <summary>The largest body of <see cref="Files"/> and of PUT <see cref="Content"/>; larger files go through <see cref="Uploads"/>.</summary>
    public const long MaxSimpleUploadBytes = 64L * 1024 * 1024;

    /// <summary>The size of a piece an app should send (the last one is smaller).</summary>
    public const int ChunkBytes = 8 * 1024 * 1024;

    /// <summary>The largest piece MatDrive takes.</summary>
    public const int MaxChunkBytes = 16 * 1024 * 1024;

    /// <summary>The most items one page of a list carries.</summary>
    public const int MaxPageSize = 500;

    /// <summary>An upload in pieces that is not finished is given up after these hours.</summary>
    public const int UploadHours = 24;

    /// <summary>The value of If-Match that overwrites whatever is there.</summary>
    public const string AnyVersion = "*";

    /// <summary>The changes of one page of <see cref="Changes"/> when the app names no limit.</summary>
    public const int DefaultChangeLimit = 500;

    /// <summary>The most changes one page of <see cref="Changes"/> carries.</summary>
    public const int MaxChangeLimit = 1000;

    /// <summary>The seconds <see cref="ChangesWait"/> waits when the app names no timeout.</summary>
    public const int DefaultWaitSeconds = 55;

    /// <summary>The longest wait of <see cref="ChangesWait"/> (seconds).</summary>
    public const int MaxWaitSeconds = 90;

    /// <summary>The apps that keep files the same as their own (a MatNote server: the notes): what they read and write is nothing the person opened ("Recent").</summary>
    public static readonly IReadOnlyCollection<string?> SyncApps = ["matnote"];

    /// <summary>The cursor of the feed that starts from the beginning (a full listing of the live tree).</summary>
    public const string StartCursor = "0";

    /// <summary>The JSON of the API: camelCase, nulls left out, enums by name (as MatCloud's contract).</summary>
    public static readonly JsonSerializerOptions Json = CreateJson();

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

public enum AppItemKind
{
    Folder = 1,
    File = 2,
}

/// <summary>The order of a folder (folders always come first).</summary>
public enum AppSort
{
    Name = 1,
    Modified = 2,
    Size = 3,
    Type = 4,
}

/// <summary>What happens when a new file meets an item of the same name in the folder.</summary>
public enum AppNameConflict
{
    /// <summary>409 with the item that has the name.</summary>
    Fail = 1,

    /// <summary>A free name: "Offer (2).docx".</summary>
    Rename = 2,
}

/// <summary>A folder above an item.</summary>
public sealed record AppCrumb(long Id, string Name);

/// <summary>A file or a folder. <see cref="Id"/> never changes; <see cref="ETag"/> (a file) names its current version; <see cref="Location"/> is the path of its folder.</summary>
public sealed record AppItem
{
    public required long Id { get; init; }

    public long? ParentId { get; init; }

    public required AppItemKind Kind { get; init; }

    public required string Name { get; init; }

    public long Size { get; init; }

    public string? ContentType { get; init; }

    /// <summary>The ETag of the current version, with its quotes (<c>"1234"</c>: the id of the version); null for a folder.</summary>
    public string? ETag { get; init; }

    public string? Sha256 { get; init; }

    /// <summary>1, 2, 3 … the number of the current version; null for a folder.</summary>
    public int? Version { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ModifiedAt { get; init; }

    /// <summary>Who changed it last: the device of the current version, or "Web".</summary>
    public string? ModifiedBy { get; init; }

    public string Location { get; init; } = "/";

    public bool IsStarred { get; init; }

    public bool IsTrashed { get; init; }

    public DateTimeOffset? TrashedAt { get; init; }

    /// <summary>The folders above it, from the top (only in the answer of <see cref="AppApi.Item"/>).</summary>
    public IReadOnlyList<AppCrumb>? Ancestors { get; init; }

    /// <summary>
    /// The address of the item in the browser (only in the answer of <see cref="AppApi.Item"/>): a folder opens in the explorer, a file on its own page, an item in the
    /// trash in the trash (MatCloud contract 1.34.0).
    /// </summary>
    public string? WebUrl { get; init; }
}

public sealed record AppListing(AppItem? Folder, IReadOnlyList<AppCrumb> Ancestors, IReadOnlyList<AppItem> Items, int Total, int Offset, int Limit);

public sealed record AppItemPage(IReadOnlyList<AppItem> Items, int Total, int Offset, int Limit);

public sealed record AppFolderRequest(long? ParentId, string? Name);

public sealed record AppRenameRequest(string? Name);

public sealed record AppMoveRequest(long? ParentId);

public sealed record AppCopyRequest(long? ParentId, string? Name = null);

/// <summary>Starts an upload in pieces: a new file (<see cref="ParentId"/> + <see cref="Name"/>) or a new version of a file (<see cref="ItemId"/> + <see cref="IfMatch"/>).</summary>
public sealed record AppUploadRequest(long Size, long? ParentId = null, string? Name = null, long? ItemId = null, string? IfMatch = null, AppNameConflict OnConflict = AppNameConflict.Fail);

public sealed record AppUploadState(Guid Id, long Size, long Received, int ChunkBytes, DateTimeOffset ExpiresAt);

/// <summary>
/// One version of a file: <see cref="Source"/> the device that saved it (or "Web"), <see cref="App"/> its app (null in the browser). Since MatCloud contract 1.34.0
/// also: <see cref="ModifiedAt"/> when its bytes were written last (saves merged into one version move it, <see cref="CreatedAt"/> stays the first), <see cref="Origin"/>
/// how it came (<c>upload</c>, <c>app</c>, <c>webdav</c>, <c>office</c>, <c>editor</c>, <c>restore</c>, <c>copy</c>), <see cref="CreatedBy"/> the name of the person who
/// saved it (somebody the file is shared with can save too), <see cref="KeepForever"/> kept for good (never thinned out).
/// </summary>
public sealed record AppVersion(long Id, int Number, long Size, string ETag, string Sha256, DateTimeOffset CreatedAt, string? Source, string? App, bool IsCurrent,
    DateTimeOffset? ModifiedAt = null, string? Origin = null, string? CreatedBy = null, bool KeepForever = false);

public sealed record AppVersionList(long ItemId, IReadOnlyList<AppVersion> Versions);

/// <summary>The space of the person's drive (every version, the trash included; <see cref="QuotaBytes"/> null = no limit) and the limits of this installation.</summary>
public sealed record AppQuota(long UsedBytes, long? QuotaBytes, long TrashBytes, long OlderVersionsBytes, long MaxFileBytes, long MaxSimpleUploadBytes, int ChunkBytes);

/// <summary>
/// What a server of this API can, in words, and its limits. An app shows a button only for a word it finds here (it never asks which product or version answers) and
/// skips words it does not know; a word is only ever added. The routes a host maps in groups of their own (sharing, <see cref="AppApi.Shares"/>) are not named.
/// </summary>
public sealed record AppCapabilities(string Product, string Version, IReadOnlyList<string> Can, long MaxFileBytes, long MaxSimpleUploadBytes, int ChunkBytes)
{
    /// <summary>What MatDrive can, for everything in the person's own drive.</summary>
    public static readonly IReadOnlyList<string> All =
        ["download", "upload", "createFolder", "rename", "move", "copy", "trash", "restore", "delete", "star", "recent", "search", "sort", "quota", "versions", "changes"];
}

/// <summary>The body of an error: the message, the field, and with 409 and 412 the item as it is now.</summary>
public sealed record AppConflict(string Message, string? Field, AppItem? Current);

/// <summary>
/// One change of the feed: the item as it is now (<see cref="Removed"/> false), or gone from the person's drive (true: in the trash, deleted for good, moved out of
/// the drive; <see cref="Item"/> null, written as <c>null</c>).
/// </summary>
public sealed record AppChange(long Id, bool Removed, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] AppItem? Item);

/// <summary>
/// One page of the feed (<see cref="AppApi.Changes"/>): the changes after the cursor in the order of their numbers, every item at most once (its latest state). The app
/// keeps <see cref="Cursor"/> for the next call and calls again at once while <see cref="HasMore"/>. <see cref="Reset"/>: the cursor is too old (or unknown) – list
/// from <see cref="AppApi.StartCursor"/> again and remove what is no longer there (<see cref="Cursor"/> is then <c>"0"</c>, <see cref="Changes"/> empty).
/// </summary>
public sealed record AppChangePage(string Cursor, bool HasMore, bool Reset, IReadOnlyList<AppChange> Changes);

/// <summary>The answer of <see cref="AppApi.ChangesWait"/>: whether there is something to fetch with <see cref="Cursor"/> (the cursor the app sent).</summary>
public sealed record AppChangesWait(bool Changed, string Cursor);

/// <summary>The role a person gets on a shared item (and everything below a folder): look, or also change.</summary>
public enum AppShareRole
{
    Viewer = 1,
    Editor = 2,
}

/// <summary>
/// The sharing of an item (<see cref="AppApi.Shares"/>, MatCloud contract 1.34.0): <see cref="WebUrl"/> the item in the browser, its <see cref="Links"/> (newest first),
/// the <see cref="People"/> it is shared with (by name), and whether the person may change any of it (<see cref="CanShare"/>: always for their own items).
/// </summary>
public sealed record AppShares(string WebUrl, IReadOnlyList<AppLink> Links, IReadOnlyList<AppSharePerson> People, bool CanShare);

/// <summary>
/// A link of an item that anybody who has it can open: <see cref="Url"/> to hand on, a password (<see cref="HasPassword"/>, never the password itself), a day until which it works
/// (<see cref="ExpiresAt"/>, null = always), <see cref="AllowUpload"/> (a folder link also takes files), <see cref="AllowDownload"/> (false: it shows, but offers no download),
/// a <see cref="Note"/> of the person, and how often it was opened and downloaded.
/// </summary>
public sealed record AppLink(long Id, string Url, bool HasPassword, DateTimeOffset? ExpiresAt, bool AllowUpload, bool AllowDownload, string? Note, int Visits, int Downloads,
    DateTimeOffset CreatedAt);

/// <summary>
/// A new link, or the whole state of a link (PUT): <see cref="Password"/> sets one (at least 6 characters; left out or null keeps the one there is), <see cref="RemovePassword"/>
/// takes it away; <see cref="ExpiresAt"/> null = always; <see cref="AllowUpload"/> only for a folder; <see cref="AllowDownload"/> default true.
/// </summary>
public sealed record AppLinkRequest(string? Password = null, bool RemovePassword = false, DateTimeOffset? ExpiresAt = null, bool AllowUpload = false, bool AllowDownload = true,
    string? Note = null);

/// <summary>A person an item is shared with: <see cref="Id"/> names the sharing (for PUT and DELETE <see cref="AppApi.Person"/>), <see cref="Email"/> the address (MatCloud: the sign-in name).</summary>
public sealed record AppSharePerson(long Id, string Email, string Name, AppShareRole Role, DateTimeOffset CreatedAt);

/// <summary>Shares an item with a person: <see cref="Email"/> exactly their address (MatCloud: their sign-in name, mostly the address), <see cref="Role"/> default Viewer.</summary>
public sealed record AppShareRequest(string? Email, AppShareRole Role = AppShareRole.Viewer);

public sealed record AppShareRoleRequest(AppShareRole Role);
