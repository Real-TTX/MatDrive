namespace MatDrive.Hosting;

/// <summary>How a person reaches MatDrive in a request.</summary>
public enum DriveChannel
{
    /// <summary>A page or a script of a browser (the host's sign-in).</summary>
    Browser = 0,

    /// <summary>An app on a device through the API for apps (<c>/api/v1/drive</c>): the MatDrive app itself, the office apps, ThixSync …</summary>
    Device = 1,

    /// <summary>A WebDAV client (<c>/dav/</c>).</summary>
    WebDav = 2,
}

/// <summary>
/// Who acts: MatDrive's own picture of the person of a request, made by the host at its edge (the standalone MatDrive from its cookie, an app password or a device,
/// MatCloud's adapter from MatCloud's actor). Pages and endpoints turn it into the business layer's <see cref="Services.Files.Actor"/>; the business layer never sees
/// the host's user, actor or <c>HttpContext</c> (MatDesign docs/PRODUCT-MODULES.md section 1a).
/// </summary>
/// <param name="PersonId">The host's account id = the id of the <see cref="MatDrive.Data.Person"/>.</param>
/// <param name="DisplayName">The name of the person.</param>
/// <param name="Email">The address of the account, lower case (empty when the host keeps none).</param>
/// <param name="IsAdmin">An administrator of the host (manages storage locations and sees the activity, never the files of others).</param>
/// <param name="Channel">A browser, a device or WebDAV.</param>
/// <param name="DeviceName">The name of the device ("ANNA-PC") a version is saved from; null for a browser (the versions say "Web").</param>
/// <param name="App">The app of the device (<c>write</c>, <c>drive</c>): what saved a version or opened a file last; null for a browser.</param>
/// <param name="Language">en or de; empty = the language of the request.</param>
/// <param name="TimeZone">The IANA zone dates are shown in.</param>
public sealed record DriveActor(
    long PersonId,
    string DisplayName,
    string Email,
    bool IsAdmin,
    DriveChannel Channel = DriveChannel.Browser,
    string? DeviceName = null,
    string? App = null,
    string Language = "",
    string TimeZone = "Europe/Berlin")
{
    /// <summary>Who saved a version, as the versions and the API name it: the device, or "Web".</summary>
    public string Source => DeviceName ?? "Web";
}

/// <summary>A person as the host knows it: for the names of ids and the one person a share or a shared drive adds.</summary>
/// <param name="Id">The host's account id.</param>
/// <param name="DisplayName">The name.</param>
/// <param name="Email">The address of the account, lower case (empty when the host keeps none).</param>
/// <param name="IsActive">Whether the account signs in.</param>
/// <param name="IsAdmin">An administrator of the host.</param>
public sealed record DrivePerson(long Id, string DisplayName, string Email, bool IsActive, bool IsAdmin = false);

/// <summary>What the host found for the text a share adds: the person, or nothing, or why the text cannot name anybody.</summary>
public sealed record DriveLookup(DrivePerson? Person, string? Problem = null);

/// <summary>
/// The seam between MatDrive and the one who hosts it: the standalone MatDrive (<c>src/MatDrive</c>) and MatCloud (through <c>MatDrive.CloudModule</c>) implement it
/// once, as a scoped service. MatDrive.Web knows nothing of its host beyond these answers and <see cref="DriveOptions"/> (MatDesign docs/PRODUCT-MODULES.md sections 1
/// and 1a).
/// </summary>
public interface IDriveHost
{
    /// <summary>Who acts in this request; null outside a request (background work) and for a visitor of a shared link without a sign-in.</summary>
    DriveActor? Actor { get; }

    /// <summary>
    /// Who acts, with the name and the address of the person (a host that has to look them up, as MatCloud does, answers them here; <see cref="Actor"/> may
    /// carry the id and the role only). MatDrive copies it into its people before every page and endpoint.
    /// </summary>
    Task<DriveActor?> ActorAsync(CancellationToken ct = default) => Task.FromResult(Actor);

    /// <summary>The layout of the host that MatDrive's pages are drawn in (its menu, its bar, its brand).</summary>
    string Layout { get; }

    /// <summary>The layout of a page without the host's menu: a shared link for anybody, the page that opens the office editor.</summary>
    string PlainLayout { get; }

    /// <summary>The connection to the host's PostgreSQL: MatDrive's tables are there in the schema <c>matdrive</c>.</summary>
    string ConnectionString { get; }

    /// <summary>The address the host is reached at from outside (the addresses of shared links, mails); null = the address of the request.</summary>
    Task<string?> PublicUrlAsync(CancellationToken ct = default);

    /// <summary>The address other apps (the office editor) reach this host at to read and write files, e.g. inside Docker; null = the public one.</summary>
    Task<string?> AppsUrlAsync(CancellationToken ct = default);

    /// <summary>The people of these ids that the host still knows (a gone account is missing).</summary>
    Task<IReadOnlyList<DrivePerson>> PeopleAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default);

    /// <summary>
    /// The one person a share, a shared drive or a storage location adds, by exactly what was typed (never a list of all accounts): the standalone MatDrive by the
    /// exact address, MatCloud by its exact sign-in name. <see cref="DriveLookup.Person"/> is null when there is no such active account.
    /// </summary>
    Task<DriveLookup> FindPersonAsync(string text, CancellationToken ct = default);
}

/// <summary>Mail of MatDrive (a share tells the person): the host sends it (the standalone MatDrive through MatSMTP); a host without mail registers none.</summary>
public interface IDriveMail
{
    /// <summary>Whether mail can go out at all.</summary>
    bool CanSend { get; }

    /// <summary>Queues one mail in plain text.</summary>
    void Send(string to, string toName, string subject, string text);
}

/// <summary>A host without mail.</summary>
public sealed class NoMail : IDriveMail
{
    public bool CanSend => false;

    public void Send(string to, string toName, string subject, string text)
    {
    }
}

/// <summary>Where the office editor is bound (the capability <c>office.edit</c>): the host knows it (the standalone MatDrive from MatPlatform's bindings).</summary>
/// <param name="Source">Where the binding comes from (variables, by hand, none): a new source is a new binding.</param>
/// <param name="Url">The address of the editor for the browser.</param>
/// <param name="ServerUrl">The address this server calls the editor at.</param>
/// <param name="Key">The key of the calls.</param>
public sealed record OfficeBinding(string Source, string? Url, string? ServerUrl, string? Key)
{
    public static readonly OfficeBinding None = new("None", null, null, null);

    public bool IsBound => Source != None.Source;
}

/// <summary>The binding of the office editor in this request; a host without an office editor registers <see cref="NoOffice"/>.</summary>
public interface IOfficeBindings
{
    Task<OfficeBinding> GetAsync(CancellationToken ct = default);
}

/// <summary>A host without an office editor.</summary>
public sealed class NoOffice : IOfficeBindings
{
    public Task<OfficeBinding> GetAsync(CancellationToken ct = default) => Task.FromResult(OfficeBinding.None);
}
