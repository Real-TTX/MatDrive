using MatCloud.Modules;
using MatDrive.Hosting;

namespace MatDrive.CloudModule;

/// <summary>
/// MatCloud as MatDrive's host (<see cref="IDriveHost"/>): the translation at the edge (MatDesign docs/PRODUCT-MODULES.md section 1a). MatCloud's <see cref="Actor"/>
/// becomes MatDrive's <see cref="DriveActor"/> (the account id is the person id; a device keeps its name and its app, which a version names), its accounts answer
/// the people (the sign-in name is the address MatDrive keeps), its sharing lookup finds the one person a share or a shared drive adds, its layout draws the pages
/// under <c>/Drive</c>, its database carries the schema <c>matdrive</c>.
/// </summary>
public sealed class CloudDriveHost(ICloudAccounts accounts, IModuleShell shell, IModuleDatabase database, IHttpContextAccessor http) : IDriveHost
{
    /// <summary>MatCloud's layout of a page without its menu (sign-in, setup): a shared link for anybody, the page that opens the office editor.</summary>
    public const string AuthLayout = "_LayoutAuth";

    private bool _read;
    private DriveActor? _actor;
    private bool _named;

    public DriveActor? Actor
    {
        get
        {
            if (!_read)
            {
                _actor = Translate(accounts.Current, null, shell);
                _read = true;
            }

            return _actor;
        }
    }

    public async Task<DriveActor?> ActorAsync(CancellationToken ct = default)
    {
        if (!_named && Actor is { } actor)
        {
            _actor = Translate(accounts.Current, await accounts.FindAsync(actor.PersonId, ct), shell);
            _named = true;
        }

        return _actor;
    }

    public string Layout => shell.Layout;

    public string PlainLayout => AuthLayout;

    public string ConnectionString => database.ConnectionString;

    public Task<string?> PublicUrlAsync(CancellationToken ct = default) => shell.PublicUrlAsync(http.HttpContext, ct);

    /// <summary>MatCloud has no office editor bound (MatDrive's office is off in MatCloud): nobody calls it.</summary>
    public Task<string?> AppsUrlAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);

    public async Task<IReadOnlyList<DrivePerson>> PeopleAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => [.. (await accounts.FindManyAsync(ids, ct)).Values.Select(Person)];

    public async Task<DriveLookup> FindPersonAsync(string text, CancellationToken ct = default)
        => new(await accounts.FindToShareWithAsync(text ?? string.Empty, ct) is { } account ? Person(account) : null);

    /// <summary>MatCloud's actor as MatDrive's: the browser of an account (its versions say "Web"), or a device with its name and app.</summary>
    public static DriveActor? Translate(Actor? actor, CloudAccount? account, IModuleShell shell)
        => actor is null
            ? null
            : new DriveActor(
                actor.UserId,
                account?.DisplayName ?? string.Empty,
                account?.SignInName ?? string.Empty,
                actor.IsAdmin,
                actor.DeviceId is null ? DriveChannel.Browser : DriveChannel.Device,
                actor.DeviceId is null ? null : actor.DeviceName,
                actor.DeviceId is null ? null : actor.App,
                shell.Language,
                shell.TimeZone.Id);

    /// <summary>An account as a person of MatDrive (the sign-in name is the address: mostly the e-mail, LOGIN.md).</summary>
    public static DrivePerson Person(CloudAccount account) => new(account.Id, account.DisplayName, account.SignInName, account.IsActive, account.IsAdmin);
}
