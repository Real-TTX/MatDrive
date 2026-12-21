using MatDrive.Data;
using MatDrive.Localization;
using MatDrive.Services;
using MatDrive.Services.Files;
using MatDrive.Services.Locations;
using MatDrive.Services.Office;
using MatDrive.Services.WebDav;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Razor.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Localization;

namespace MatDrive.Hosting;

/// <summary>
/// What a host does to carry MatDrive (MatDesign docs/PRODUCT-MODULES.md section 1): register its services next to its own <see cref="IDriveHost"/> (and, when it
/// has them, <see cref="IDriveMail"/>, <see cref="IOfficeBindings"/> and <see cref="IDavSignIn"/>), run its migrations, map its endpoints. The pages come with the
/// assembly (Razor class library); the host maps its Razor Pages and draws its layout with the partials <c>_MatDriveHead</c> and <c>_MatDriveShell</c>.
/// </summary>
public static class MatDriveWeb
{
    /// <summary>MatDrive's services. The host registers its <see cref="IDriveHost"/> (scoped) itself; mail and the office editor are off unless it registers them.</summary>
    public static IServiceCollection AddMatDriveWeb(this IServiceCollection services, Action<DriveOptions>? configure = null)
    {
        var options = new DriveOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);

        services.AddDbContext<MatDriveDb>((sp, o) => MatDriveDb.Use(o, sp.GetRequiredService<IDriveHost>().ConnectionString));
        services.TryAddSingleton<IStringLocalizer<SharedResource>, CatalogLocalizer<SharedResource>>();
        services.TryAddSingleton<IDriveMail, NoMail>();
        services.TryAddScoped<IOfficeBindings, NoOffice>();
        services.TryAddScoped<IFileOpeners, NoOpeners>();
        services.TryAddSingleton(TimeProvider.System);

        // the passwords of links (the pages of a link, the API for apps): the standalone MatDrive registers it for its accounts too, MatCloud did not
        services.TryAddSingleton<PasswordService>();
        services.AddScoped<CurrentPerson>();
        services.AddScoped<MenuService>();
        services.AddSingleton<BlobStore>();

        // the calls to the office editor (the capability office.edit): no redirects, so a sign-in page of a provider that lacks an endpoint is an answer, not a
        // document; the formats of the editor are kept fresh in the background
        services.AddHttpClient(OfficeService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddHostedService<OfficeMonitor>();

        if (options.Locations)
        {
            services.AddLocations();
        }

        services.AddSingleton<DavLockManager>();
        return services;
    }

    /// <summary>
    /// Runs MatDrive's migrations (schema matdrive, history matdrive.__EFMigrationsHistory) on the host's database, and gives nodes without a path theirs before the first
    /// request (<see cref="NodeRepair.PathsAsync"/>; a host that migrates by itself calls that at its start).
    /// </summary>
    public static async Task MigrateMatDriveAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MatDriveDb>();
        await db.Database.MigrateAsync(ct);
        await NodeRepair.PathsAsync(db, ct);
    }

    /// <summary>The Razor Pages of MatDrive.Web, as page names (<c>/Drive/Index</c>, <c>/Drives/Edit</c>): what a host serves of MatDrive, and checks against its own pages.</summary>
    public static IReadOnlyList<string> PageNames { get; } = [.. new RazorCompiledItemLoader().LoadItems(typeof(MatDriveWeb).Assembly)
        .Where(i => i.Kind == "mvc.1.0.razor-page" && i.Identifier.StartsWith("/Pages/", StringComparison.Ordinal))
        .Select(i => i.Identifier["/Pages".Length..^".cshtml".Length])
        .Order(StringComparer.Ordinal)];

    /// <summary>
    /// Serves MatDrive's pages under the base path of <see cref="DriveOptions.Prefix"/> (<c>Drive</c>: <c>/Drive/drive/folder/1</c>) and leaves the host's own pages
    /// alone. A host at <c>/</c> (the standalone MatDrive) adds none.
    /// </summary>
    public static void PrefixPages(this PageConventionCollection conventions, string prefix)
    {
        var mine = PageNames.ToHashSet(StringComparer.Ordinal);
        var trimmed = prefix.Trim('/');
        if (trimmed.Length == 0)
        {
            return;
        }

        conventions.AddFolderRouteModelConvention("/", model =>
        {
            if (!mine.Contains(model.ViewEnginePath))
            {
                return;
            }

            foreach (var selector in model.Selectors)
            {
                if (selector.AttributeRouteModel is { } route)
                {
                    var path = (route.Template ?? string.Empty).TrimStart('~').TrimStart('/');
                    route.Template = path.Length == 0 ? trimmed : trimmed + "/" + path;
                }
            }
        });
    }

    /// <summary>
    /// The endpoints of MatDrive under its base path: the content of files and the JSON of the explorer (behind the host's sign-in: the group the host gets back is
    /// where it puts its guard), the shared links (anonymous: the token is the key) and the file API of the office editor (its own token), the storage locations.
    /// Every request makes sure the person of the host's actor exists in MatDrive.
    /// </summary>
    public static RouteGroupBuilder MapMatDriveWeb(this IEndpointRouteBuilder routes)
    {
        var options = routes.ServiceProvider.GetRequiredService<DriveOptions>();
        var group = routes.MapGroup(options.Prefix);
        group.AddEndpointFilter(EnsurePersonAsync);
        group.MapFileEndpoints();
        group.MapLinkEndpoints();
        if (options.Locations)
        {
            group.MapLocationEndpoints();
        }

        return group;
    }

    /// <summary>WebDAV at <c>/dav/</c> below the base path; the host registers its <see cref="IDavSignIn"/> (HTTP Basic: who may sign in, with what).</summary>
    public static IEndpointConventionBuilder MapMatDriveWebDav(this IEndpointRouteBuilder routes)
    {
        var options = routes.ServiceProvider.GetRequiredService<DriveOptions>();
        return routes.MapGroup(options.Prefix).MapWebDav();
    }

    /// <summary>The person of the host's actor exists in MatDrive before any endpoint of MatDrive runs (a share, a drive and the audit point to them).</summary>
    internal static async ValueTask<object?> EnsurePersonAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var services = context.HttpContext.RequestServices;
        if (await services.GetRequiredService<IDriveHost>().ActorAsync(context.HttpContext.RequestAborted) is { } actor)
        {
            await PeopleService.EnsureAsync(services.GetRequiredService<MatDriveDb>(), actor, context.HttpContext.RequestAborted);
        }

        return await next(context);
    }
}

/// <summary>What a host puts into its pages for MatDrive besides the partials: the icons of MatDrive's own sprite (<c>&lt;use href="#mat-i-…"&gt;</c>, next to MatUi's).</summary>
public static class DriveAssets
{
    private static readonly Lazy<string> Icons = new(() =>
    {
        using var stream = typeof(DriveAssets).Assembly.GetManifestResourceStream("MatDrive.Web.app-icons.svg")!;
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    });

    /// <summary>MatDrive's own icons (an inline SVG sprite of symbols <c>mat-i-…</c>).</summary>
    public static string AppIcons => Icons.Value;

    /// <summary>The address of a script or a stylesheet of MatDrive.Web (static web assets of the library: <c>_content/MatDrive.Web/…</c>).</summary>
    public const string Content = "/_content/MatDrive.Web";
}
