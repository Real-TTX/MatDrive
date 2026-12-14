namespace MatDrive.Data;

/// <summary>What every record has: an Id (BIGINT) and who created and changed it, and when (the columns are filled by <see cref="MatDriveDb"/>).</summary>
public abstract class Entity
{
    public long Id { get; set; }

    public DateTime CreateDate { get; set; }

    public long? CreateUserId { get; set; }

    public DateTime UpdateDate { get; set; }

    public long? UpdateUserId { get; set; }
}

/// <summary>A record that supports soft delete: 0 = deleted, 1 = created, 2 = updated. A deleted record is hidden by a query filter.</summary>
public abstract class SoftEntity : Entity
{
    public const short Deleted = 0;
    public const short Created = 1;
    public const short Updated = 2;

    public short UpdateState { get; set; } = Created;
}

public enum DriveKind
{
    /// <summary>"My Drive" of one person.</summary>
    Personal = 1,

    /// <summary>A shared drive of a team: it belongs to its members, not to a person; files stay when somebody leaves.</summary>
    Shared = 2,
}

/// <summary>What a person may do with a file, a folder or a whole drive (the best of drive membership, sharing and link wins).</summary>
public enum AccessRole
{
    None = 0,

    /// <summary>May see, preview and download.</summary>
    Viewer = 1,

    /// <summary>May also upload, change, rename, move and delete (into the trash).</summary>
    Editor = 2,

    /// <summary>May also share and manage the members of a shared drive.</summary>
    Manager = 3,

    /// <summary>The owner (of a personal drive, or of an item they created in it).</summary>
    Owner = 4,
}

public enum NodeKind
{
    Folder = 1,
    File = 2,
}

/// <summary>A drive: the "My Drive" of a person, or a shared drive of a team. Files and folders belong to exactly one drive.</summary>
public sealed class Drive : SoftEntity
{
    public DriveKind Kind { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The person of a personal drive; null for a shared drive.</summary>
    public long? OwnerId { get; set; }

    public Person? Owner { get; set; }

    /// <summary>The space of a shared drive in bytes (null = no limit); a personal drive takes the quota of its person.</summary>
    public long? QuotaBytes { get; set; }

    /// <summary>The bytes of every version of every file, the trash included (kept up to date by the business layer).</summary>
    public long UsedBytes { get; set; }

    /// <summary>A colour of a shared drive (#rrggbb).</summary>
    public string? Colour { get; set; }

    public string? Description { get; set; }

    public ICollection<DriveMember> Members { get; set; } = [];
}

/// <summary>A person in a shared drive with their role (Viewer, Editor, Manager).</summary>
public sealed class DriveMember : Entity
{
    public long DriveId { get; set; }

    public Drive? Drive { get; set; }

    public long UserId { get; set; }

    public Person? Person { get; set; }

    public AccessRole Role { get; set; } = AccessRole.Editor;
}

/// <summary>
/// A file or a folder. <see cref="Path"/> is the chain of ids from the top of the drive to the node itself (<c>/12/40/41/</c>), so the parents and everything below a
/// folder are found with one query. A node in the trash keeps its place: <see cref="TrashedDate"/> marks the item that was deleted (and everything below it is
/// hidden with it); restoring puts it back where it was.
/// </summary>
public sealed class Node : SoftEntity
{
    public long DriveId { get; set; }

    public Drive? Drive { get; set; }

    /// <summary>The folder it lies in; null = the top of the drive.</summary>
    public long? ParentId { get; set; }

    public Node? Parent { get; set; }

    public NodeKind Kind { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The ids from the top of the drive to this node, each followed by a slash: <c>/12/40/41/</c>.</summary>
    public string Path { get; set; } = "/";

    /// <summary>The bytes of the current version (a folder: 0).</summary>
    public long Size { get; set; }

    public string? MimeType { get; set; }

    /// <summary>The current version of a file.</summary>
    public long? CurrentVersionId { get; set; }

    /// <summary>The person who created the node (in a personal drive: always its owner).</summary>
    public long OwnerId { get; set; }

    /// <summary>When the content of a file changed last (a folder: when something in it changed).</summary>
    public DateTime ModifiedDate { get; set; }

    public long? ModifiedById { get; set; }

    /// <summary>When the node was put into the trash (itself, not because a folder above it was); null while it is not.</summary>
    public DateTime? TrashedDate { get; set; }

    public long? TrashedById { get; set; }

    /// <summary>True for everything that is in the trash, also through a folder above (the lists hide these).</summary>
    public bool InTrash { get; set; }

    public string? Description { get; set; }

    /// <summary>The colour of a folder (#rrggbb), chosen by a person.</summary>
    public string? Colour { get; set; }

    /// <summary>The first characters of a text file (the search looks into them); null for other files.</summary>
    public string? TextContent { get; set; }

    /// <summary>
    /// The change number of the node's current state (the feed of the API for apps, <c>AppChanges</c>): the database's sequence <c>NodeChangeSeq</c>, set by a trigger
    /// on every insert and update of the row (also bulk updates and WebDAV), never by the code.
    /// </summary>
    public long ChangeSeq { get; set; }

    /// <summary>When the trigger took <see cref="ChangeSeq"/> (the database's clock): the feed does not pass a change younger than a few seconds.</summary>
    public DateTime ChangeDate { get; set; }

    public ICollection<NodeShare> Shares { get; set; } = [];
}

/// <summary>
/// A node that left a drive: deleted for good (also by the housekeeping, the erasure of a person, the delete of a shared drive) or moved into another drive. Written by
/// the trigger of <see cref="Node"/> with a change number of the same sequence, so the feed of the API for apps answers it as <c>removed</c>; kept
/// <c>AppChanges.TombstoneDays</c> days (<see cref="CreateDate"/> = when it left), then the housekeeping removes it and raises <see cref="DriveSetting.ChangeHorizon"/>.
/// </summary>
public sealed class NodeTombstone : Entity
{
    public long NodeId { get; set; }

    /// <summary>The drive the node left.</summary>
    public long DriveId { get; set; }

    public long ChangeSeq { get; set; }
}

/// <summary>One state of a file. The bytes lie in the data volume under <see cref="BlobId"/> (<c>/data/files/ab/cd/&lt;blob&gt;</c>).</summary>
public sealed class NodeVersion : Entity
{
    public long NodeId { get; set; }

    public Node? Node { get; set; }

    /// <summary>1, 2, 3 … per file.</summary>
    public int Number { get; set; }

    public Guid BlobId { get; set; } = Guid.NewGuid();

    public long Size { get; set; }

    /// <summary>SHA-256 of the bytes (hex): the ETag of the file, and a check after a copy.</summary>
    public string Sha256 { get; set; } = string.Empty;

    public string? MimeType { get; set; }

    /// <summary>Keep this version for good (otherwise old versions are thinned out after the days of the system settings).</summary>
    public bool KeepForever { get; set; }

    /// <summary>Where the version came from: upload, webdav, office, restore, editor, copy.</summary>
    public string Source { get; set; } = "upload";

    public string? Comment { get; set; }

    /// <summary>The device that saved it ("ANNA-PC"), when an app saved it through the API for apps; null in the browser, WebDAV and the office editor.</summary>
    public string? Device { get; set; }

    /// <summary>The app that saved it (<c>write</c>, <c>drive</c>), with <see cref="Device"/>.</summary>
    public string? App { get; set; }
}

/// <summary>A file or folder shared with a person (the access holds for everything below a folder).</summary>
public sealed class NodeShare : Entity
{
    public long NodeId { get; set; }

    public Node? Node { get; set; }

    public long UserId { get; set; }

    public Person? Person { get; set; }

    public AccessRole Role { get; set; } = AccessRole.Viewer;
}

/// <summary>A link to a file or folder that anybody who has it can open (optionally with a password, until a date).</summary>
public sealed class ShareLink : Entity
{
    public long NodeId { get; set; }

    public Node? Node { get; set; }

    /// <summary>The secret of the address <c>/l/&lt;token&gt;</c>.</summary>
    public Guid Token { get; set; } = Guid.NewGuid();

    /// <summary>Viewer: look and download; Editor: a folder link also takes uploads.</summary>
    public AccessRole Role { get; set; } = AccessRole.Viewer;

    /// <summary>A hash of the password of the link (PBKDF2, like the passwords of accounts); null = none.</summary>
    public string? PasswordHash { get; set; }

    public DateTime? ExpiresDate { get; set; }

    /// <summary>False: the link shows and previews, but offers no download.</summary>
    public bool AllowDownload { get; set; } = true;

    public int Visits { get; set; }

    public int Downloads { get; set; }

    public string? Note { get; set; }
}

/// <summary>A file or folder a person starred.</summary>
public sealed class NodeStar : Entity
{
    public long NodeId { get; set; }

    public Node? Node { get; set; }

    public long UserId { get; set; }
}

/// <summary>When a person opened a file last (the list "Recent").</summary>
public sealed class NodeVisit : Entity
{
    public long NodeId { get; set; }

    public Node? Node { get; set; }

    public long UserId { get; set; }

    public DateTime VisitDate { get; set; }

    /// <summary>The app that opened or saved it last (<c>write</c>); null in the browser.</summary>
    public string? App { get; set; }
}

/// <summary>What happened in the drives: uploaded, renamed, moved, shared … (the activity of a file and the log of the administration).</summary>
public sealed class Activity : Entity
{
    public long? UserId { get; set; }

    public long? DriveId { get; set; }

    public long? NodeId { get; set; }

    /// <summary>upload, version, create, rename, move, copy, trash, restore, delete, share, unshare, link, download, webdav, office, location …</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>The name of the item at the time (it may be gone later).</summary>
    public string? Target { get; set; }

    public string? Detail { get; set; }

    public DateTime OccurredDate { get; set; }
}

public enum LocationKind
{
    /// <summary>A folder of the server (a bind mount of the NAS below /storage).</summary>
    Local = 1,
    Smb = 2,
    Sftp = 3,
    Ftp = 4,
    WebDav = 5,
}

/// <summary>
/// A storage location outside the drives (like MatFile): a folder of the server or a share of another machine, browsed live. Its files are not in the database;
/// the administrators decide who may see and change it.
/// </summary>
public sealed class StorageLocation : SoftEntity
{
    public string Name { get; set; } = string.Empty;

    public LocationKind Kind { get; set; }

    /// <summary>The folder (local: inside the container, e.g. /storage/photos; remote: the path on the server).</summary>
    public string RootPath { get; set; } = "/";

    public string? Host { get; set; }

    public int? Port { get; set; }

    /// <summary>The share of an SMB server (empty: every share is a folder on the top level).</summary>
    public string? Share { get; set; }

    public string? Username { get; set; }

    /// <summary>The password, encrypted with the keys of the data volume (DataProtection). Never sent to a browser. With a private key (SFTP) it is the passphrase of the key.</summary>
    public string? SecretProtected { get; set; }

    /// <summary>The domain of an SMB account (empty: the account of the server itself).</summary>
    public string? Domain { get; set; }

    /// <summary>The address of a WebDAV share (https://cloud.example.com/remote.php/dav/files/anna).</summary>
    public string? Url { get; set; }

    /// <summary>FTP: an encrypted connection (FTPS, explicit TLS).</summary>
    public bool UseTls { get; set; }

    /// <summary>FTPS and WebDAV over https: accept a certificate that is not trusted (a NAS with a certificate of its own).</summary>
    public bool AcceptAnyCertificate { get; set; }

    /// <summary>SFTP: the private key (OpenSSH or PEM), encrypted like the password. Never sent to a browser.</summary>
    public string? PrivateKeyProtected { get; set; }

    public bool IsReadOnly { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Every person may see it (with <see cref="EveryoneRole"/>); otherwise only the people in <see cref="Access"/>.</summary>
    public bool ForEveryone { get; set; }

    public AccessRole EveryoneRole { get; set; } = AccessRole.Viewer;

    public string? Note { get; set; }

    public ICollection<StorageLocationAccess> Access { get; set; } = [];
}

public sealed class StorageLocationAccess : Entity
{
    public long LocationId { get; set; }

    public StorageLocation? Location { get; set; }

    public long UserId { get; set; }

    public Person? Person { get; set; }

    public AccessRole Role { get; set; } = AccessRole.Viewer;
}

/// <summary>An upload in pieces (large files): the pieces are written to a temporary file in the data volume until the last one arrives.</summary>
public sealed class UploadSession : Entity
{
    public Guid Token { get; set; } = Guid.NewGuid();

    public long UserId { get; set; }

    public long DriveId { get; set; }

    public long? ParentId { get; set; }

    /// <summary>The path of the file below the folder (an upload of a folder: <c>photos/2026/a.jpg</c>).</summary>
    public string RelativePath { get; set; } = string.Empty;

    public long Size { get; set; }

    public long Received { get; set; }

    public DateTime ExpiresDate { get; set; }

    /// <summary>A new version of this file (the API for apps), instead of a new file below <see cref="ParentId"/>.</summary>
    public long? NodeId { get; set; }

    /// <summary>The version a new version is based on (the ETag the file was opened with, or *), checked again when the last piece arrived.</summary>
    public string? IfMatch { get; set; }

    /// <summary>A new file whose name is taken: 0 = what the explorer does (a new version of the file of that name), 1 = refuse (409), 2 = a free name.</summary>
    public int OnConflict { get; set; }

    /// <summary>The device and the app the upload comes from (for the version it makes).</summary>
    public string? Device { get; set; }

    public string? App { get; set; }
}


/// <summary>
/// A person as MatDrive keeps them beside the host's account: the id IS the host's account id (not generated), the name and the address are copied from the host
/// (<c>PeopleService.EnsureAsync</c>), the rest is MatDrive's own (the space of My Drive, the view, the mail about shares). The standalone MatDrive keeps the sign-in
/// in its table <c>User</c>, MatCloud in its accounts; neither is known here (MatDesign docs/PRODUCT-MODULES.md section 2).
/// </summary>
public sealed class Person : Entity
{
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>The address of the account, lower case (empty when the host keeps none): a share or a shared drive finds a person by it.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Whether the account still signs in (a share never adds an inactive one).</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>An administrator of the host: manages storage locations and sees the activity (never the files of others).</summary>
    public bool IsAdmin { get; set; }

    /// <summary>The language of the interface (en, de; empty = the browser's): a mail about a share is written in it.</summary>
    public string Language { get; set; } = string.Empty;

    /// <summary>list or grid: how folders are shown.</summary>
    public string View { get; set; } = "list";

    /// <summary>The space of "My Drive" in bytes; null = the default of the installation.</summary>
    public long? QuotaBytes { get; set; }

    /// <summary>
    /// The host fixed the space of "My Drive" (in the standalone MatDrive: the quota <c>storage</c> of MatIdentity's claim <c>mat_quotas</c> at the last sign-in):
    /// <see cref="FixedQuotaBytes"/> counts instead of <see cref="QuotaBytes"/> and the default, and the person's page shows it as fixed.
    /// </summary>
    public bool FixedQuotaSet { get; set; }

    /// <summary>The space the host fixed, in bytes; null = no limit (only while <see cref="FixedQuotaSet"/>).</summary>
    public long? FixedQuotaBytes { get; set; }

    /// <summary>Mail about files and folders that are shared with the person (only when the host can send mail).</summary>
    public bool MailOnShare { get; set; } = true;
}

/// <summary>The settings of MatDrive in this host (one row, Id 1): the limits of the drives and what the office editor answered about its formats.</summary>
public sealed class DriveSetting : Entity
{
    /// <summary>The space of "My Drive" of a person that has no quota of their own (bytes; 0 = no limit).</summary>
    public long DefaultQuotaBytes { get; set; } = 10L * 1024 * 1024 * 1024;

    /// <summary>The largest file that may be uploaded (bytes; 0 = no limit).</summary>
    public long MaxUploadBytes { get; set; }

    /// <summary>How long deleted items stay in the trash.</summary>
    public int TrashDays { get; set; } = 30;

    /// <summary>Older versions of a file (not marked "keep forever") are removed after these days; 0 = keep all.</summary>
    public int VersionDays { get; set; } = 90;

    /// <summary>What the office editor answered on the last fetch of its formats (JSON): which files it opens and writes.</summary>
    public string? OfficeFormats { get; set; }

    /// <summary>When the formats were fetched the last time (or the fetch failed).</summary>
    public DateTime? OfficeCheckedDate { get; set; }

    /// <summary>The mark of the binding the formats were fetched for (<c>OfficeService.Fingerprint</c>): formats of another binding are not used.</summary>
    public string? OfficeFormatsBinding { get; set; }

    /// <summary>Why the last fetch failed (a code, <c>OfficeService.ProblemText</c>); null after a fetch that worked.</summary>
    public string? OfficeProblem { get; set; }

    /// <summary>The highest change number of a tombstone the housekeeping removed: a cursor of the feed below it may have missed a removal (the feed answers reset).</summary>
    public long ChangeHorizon { get; set; }
}

/// <summary>A drive that moved into MatDrive from another store (MatCloud's old Drive: docs/CLOUD-MODULE.md section 5), once per source and person, with its counts.</summary>
public sealed class DriveImport : Entity
{
    /// <summary>Where it came from (<c>matcloud-drive</c>).</summary>
    public string Source { get; set; } = string.Empty;

    public long PersonId { get; set; }

    public DateTime ImportDate { get; set; }

    public int Nodes { get; set; }

    public int Versions { get; set; }

    /// <summary>Versions whose bytes were taken over by a hard link (no byte copied).</summary>
    public int Linked { get; set; }

    /// <summary>Versions whose bytes had to be copied (the file system could not link).</summary>
    public int Copied { get; set; }

    /// <summary>Versions whose bytes were not found (the version is kept, its content answers 404).</summary>
    public int Missing { get; set; }
}
