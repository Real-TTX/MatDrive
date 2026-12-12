using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services;
using MatDrive.Services.WebDav;
using MatPlatform;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Shell;

/// <summary>
/// The standalone MatDrive as the host of the product (<see cref="IDriveHost"/>, MatDesign docs/PRODUCT-MODULES.md section 1): the person of the cookie (or of an app
/// password, see <see cref="StandaloneDriveHost.DeviceKey"/>), its layout, its PostgreSQL, its addresses (<c>MAT_PUBLIC_URL</c> / <c>MAT_INTERNAL_URL</c> or the page
/// System) and its accounts, found by the exact address.
/// </summary>
public sealed class StandaloneDriveHost(CurrentUser me, AppDbContext db, IConfiguration configuration, MatPlatformSettings platform, IHttpContextAccessor http) : IDriveHost
{
    /// <summary>The item of a request that a device signed in to with an app password (the API for apps): the actor of the request.</summary>
    public const string DeviceKey = "MatDrive.DeviceActor";

    public DriveActor? Actor
    {
        get
        {
            if (http.HttpContext?.Items[DeviceKey] is DriveActor device)
            {
                return device;
            }

            return me.Snapshot is { } u
                ? new DriveActor(u.Id, u.DisplayName, u.Email, u.Role == UserRole.Admin, DriveChannel.Browser, null, null, u.Language, u.TimeZone)
                : null;
        }
    }

    public string Layout => "_Layout";

    public string PlainLayout => "_LayoutAuth";

    public string ConnectionString => ConnectionOf(configuration);

    /// <summary>The connection string of the installation: appsettings.json fits the compose files, no variable is needed.</summary>
    public static string ConnectionOf(IConfiguration configuration)
        => configuration.GetConnectionString("Default") ?? "Host=db;Port=5432;Database=matdrive;Username=matdrive;Password=matdrive";

    public async Task<string?> PublicUrlAsync(CancellationToken ct = default)
        => platform.AppPublicUrl ?? InstanceService.NormalizePublicUrl(await db.SystemSettings.AsNoTracking().Where(s => s.Id == 1).Select(s => s.PublicUrl).FirstOrDefaultAsync(ct));

    public async Task<string?> AppsUrlAsync(CancellationToken ct = default)
        => platform.AppInternalUrl ?? InstanceService.NormalizePublicUrl(await db.SystemSettings.AsNoTracking().Where(s => s.Id == 1).Select(s => s.DriveUrlForOffice).FirstOrDefaultAsync(ct));

    public async Task<IReadOnlyList<DrivePerson>> PeopleAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new DrivePerson(u.Id, u.DisplayName, u.Email, u.IsActive, u.Role == UserRole.Admin)).ToListAsync(ct);

    public async Task<DriveLookup> FindPersonAsync(string text, CancellationToken ct = default)
    {
        var address = AccountService.Normalize(text);
        var user = await db.Users.AsNoTracking().Where(u => u.Email == address && u.IsActive)
            .Select(u => new DrivePerson(u.Id, u.DisplayName, u.Email, u.IsActive, u.Role == UserRole.Admin)).FirstOrDefaultAsync(ct);
        return new DriveLookup(user);
    }
}

/// <summary>The binding of the office editor from MatPlatform's bindings (variables of a broker, or entered by hand in Administration → Connections).</summary>
public sealed class ShellOfficeBindings(MatBindings bindings) : IOfficeBindings
{
    public async Task<OfficeBinding> GetAsync(CancellationToken ct = default) => From(await bindings.GetAsync(Services.Office.OfficeService.Capability, ct));

    /// <summary>MatPlatform's binding as the product's.</summary>
    public static OfficeBinding From(MatBinding binding)
        => binding.IsBound ? new OfficeBinding(binding.Source.ToString(), binding.Url, binding.ServerUrl, binding.Key) : OfficeBinding.None;
}

/// <summary>The WebDAV sign-in of the standalone MatDrive: the address and an app password, or the password of a local account (<see cref="DavAuthenticator"/>).</summary>
public sealed class StandaloneDavSignIn(AppDbContext db, DavAuthenticator authenticator) : IDavSignIn
{
    public Task<(DavSignIn Result, DavUser? User)> SignInAsync(string? authorization, string? address, CancellationToken ct = default)
        => authenticator.SignInAsync(db, authorization, address, ct);
}
