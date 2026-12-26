using MatCloud.Modules;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services;
using MatDrive.Services.Files;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MatDrive.CloudModule;

/// <summary>
/// MatDrive in MatCloud (MatDesign docs/PRODUCT-MODULES.md, MatDrive docs/CLOUD-MODULE.md): the module <c>drive</c> is MatDrive.Web, hosted a second time. This
/// adapter only translates: MatCloud's accounts become MatDrive's people (<see cref="CloudDriveHost"/>), MatDrive.Web's pages and the endpoints they fetch live
/// under <c>/Drive</c>, the API for apps (MatCloud's <c>DriveContract</c>, unchanged) under <c>/api/v1/drive</c> behind MatCloud's device tokens of the app
/// <c>drive</c> and of its guests (the office apps ThixWrite, ThixCalc, ThixShow, ThixSync and ThixPdf, as before), the bytes in the module's folder of the data
/// volume (<c>&lt;data&gt;/drive</c>). Usage, erasure and housekeeping are MatDrive's. MatCloud's old Drive moves in at the start (<see cref="DriveStart"/>), the
/// addresses of its pages lead to MatDrive's (<see cref="DriveRedirects"/>). In MatCloud MatDrive has no storage locations, no WebDAV, no office editor and no mail.
/// </summary>
public sealed class DriveModule : ICloudModule
{
    public const string Id = "drive";

    public const string HomePath = "/Drive";

    /// <summary>The apps whose devices reach the Drive of their account besides MatDrive's own (MatCloud's <c>DriveContract.GuestApps</c>); <c>matnote</c> is a MatNote
    /// server that keeps the notes of the person as files in their Drive (MatNote docs/DRIVE.md), <c>shred</c> is ThixShred, which puts its certificates of erased disks there, <c>data</c> is ThixData with its databases,
    /// <c>pixel</c> is MatPixel (Windows and macOS) with its pictures.</summary>
    public static readonly IReadOnlyList<string> Guests = ["write", "calc", "show", "sync", "pdf", "matnote", "shred", "data", "pixel"];

    /// <summary>The apps whose module keeps something of a person as files in their drive (MatCloud.Modules 1.7), with the name their versions carry: MatNote's notes
    /// (MatNote docs/DRIVE.md step 5). Their devices get nothing by this: those are <see cref="Guests"/>.</summary>
    public static readonly IReadOnlyDictionary<string, string> Neighbours = new Dictionary<string, string>(StringComparer.Ordinal) { ["note"] = "MatNote" };

    public string AppId => Id;

    public string Home => HomePath;

    public string Icon => "folder";

    public string MenuTitle => "Ablage";

    public string MenuPartial => "_DriveCloudMenu";

    /// <summary>One piece of an upload and room around it (a route that takes a whole file raises its own: the API for apps up to 64 MB).</summary>
    public long? MaxRequestBodyBytes => AppApiEndpoints.MaxRequestBodyBytes;

    public IReadOnlyList<string> GuestApps => Guests;

    public IReadOnlyList<string> Stylesheets => [DriveAssets.Content + "/css/app.css"];

    public IReadOnlyList<Type> DbContexts => [typeof(MatDriveDb)];

    /// <summary>The files of the person's drive for the file handlers of other modules (MatCloud's office module opens a Word file in its editor).</summary>
    public ICloudFileSource? FileSource(IServiceProvider services)
        => new DriveFileSource(services.GetRequiredService<MatDriveDb>(), services.GetRequiredService<BlobStore>(), services.GetRequiredService<DriveOptions>(),
            services.GetRequiredService<IDriveHost>());

    public IReadOnlyList<string> DriveApps => [.. Neighbours.Keys];

    /// <summary>The own drive of the account for the module of another app (the notes as files).</summary>
    public ICloudDrive? DriveOf(IServiceProvider services, CloudAccount account, string app)
        => Neighbours.TryGetValue(app, out var name)
            ? new NeighbourDrive(services.GetRequiredService<MatDriveDb>(), services.GetRequiredService<BlobStore>(), services.GetRequiredService<DriveOptions>(), account, app, name)
            : null;

    public void AddServices(IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<IDriveHost, CloudDriveHost>();
        services.AddScoped<IFileOpeners, CloudFileOpeners>();
        services.AddMatDriveWeb(o =>
        {
            o.Prefix = HomePath;
            o.Locations = false;
        });

        // the bytes in the module's folder of the host's data volume (<data>/drive: where MatCloud's old Drive kept its blobs, so the move links them)
        var configured = (DriveOptions)services.Last(d => d.ServiceType == typeof(DriveOptions)).ImplementationInstance!;
        services.Replace(ServiceDescriptor.Singleton(sp =>
        {
            var folder = sp.GetRequiredService<IModuleFiles>().DirectoryOf(Id);
            return new DriveOptions
            {
                Prefix = configured.Prefix,
                Locations = configured.Locations,
                FilesDirectory = folder,
                DataDirectory = Path.GetDirectoryName(Path.GetFullPath(folder)) ?? folder,
                StorageRoot = configured.StorageRoot,
                ChangeSettle = configured.ChangeSettle,
            };
        }));

        services.AddScoped<DriveEdge>();
        services.AddScoped<DriveMove>();
        services.AddHostedService<DriveStart>();
    }

    public void ConfigurePages(PageConventionCollection conventions)
    {
        conventions.PrefixPages(HomePath);

        // no storage locations in MatCloud: their pages are not served (their services are not registered)
        foreach (var folder in new[] { "/Locations", "/Admin/Locations" })
        {
            conventions.AddFolderRouteModelConvention(folder, model => model.Selectors.Clear());
        }

        // a shared link is for anybody who has it (its token is the key)
        conventions.AllowAnonymousToPage("/Public/Link");
        conventions.AddFolderApplicationModelConvention("/", model =>
        {
            if (MatDriveWeb.PageNames.Contains(model.ViewEnginePath) && model.ViewEnginePath != "/Public/Link")
            {
                model.Filters.Add(new ServiceFilterAttribute(typeof(DriveEdge)));
            }
        });
    }

    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        // the endpoints of the pages (content, uploads, the live list, links, the file API of an office editor) below /Drive, behind the sign-in (a link and
        // the office's file API say AllowAnonymous themselves), only while the app is on, in the host's language
        routes.MapMatDriveWeb().RequireAuthorization().AddEndpointFilter(DriveEdge.EndpointAsync);

        // the API for apps: MatCloud's guard of device tokens, the app drive and its guests (the business layer checks the person's drive again)
        var devices = routes.ServiceProvider.GetRequiredService<IDeviceRoutes>();
        devices.ForApp(routes, Id, guests: true).AddEndpointFilter(DriveEdge.EndpointAsync).MapDriveAppApi();

        // sharing (links and people) only for MatDrive's own devices: an office app that is a guest of the Drive opens and saves, it does not share (403)
        devices.ForApp(routes, Id, guests: false).AddEndpointFilter(DriveEdge.EndpointAsync).MapDriveAppSharing();

        DriveRedirects.Map(routes);
    }

    public async Task<int> MaintainAsync(IServiceProvider services, CancellationToken ct)
    {
        var cleaned = await DriveHousekeeping.CleanUpAsync(services.GetRequiredService<MatDriveDb>(), services.GetRequiredService<BlobStore>(), ct);
        if (cleaned.Repaired + cleaned.WithoutContent > 0)
        {
            services.GetRequiredService<ILogger<DriveModule>>().LogInformation("MatDrive: {Repaired} half-made items put right, {WithoutContent} files have no content.",
                cleaned.Repaired, cleaned.WithoutContent);
        }

        return cleaned.Items + cleaned.Versions + cleaned.Uploads;
    }

    public Task DeleteDataAsync(IServiceProvider services, long userId, CancellationToken ct)
        => PersonDataService.EraseAsync(services.GetRequiredService<MatDriveDb>(), services.GetRequiredService<BlobStore>(), userId, ct);

    public async Task<AppUsage> UsageAsync(IServiceProvider services, long userId, CancellationToken ct)
        => Usage(await DriveHousekeeping.UsageOfAsync(services.GetRequiredService<MatDriveDb>(), userId, ct));

    public async Task<AppUsage> TotalUsageAsync(IServiceProvider services, CancellationToken ct)
        => Usage(await DriveHousekeeping.TotalUsageAsync(services.GetRequiredService<MatDriveDb>(), ct));

    private static AppUsage Usage(PersonUsage usage) => new(usage.Files, usage.Bytes, usage.LastChange);
}
