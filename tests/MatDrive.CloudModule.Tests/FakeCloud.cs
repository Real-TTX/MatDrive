using System.Security.Claims;
using System.Text.Encodings.Web;
using MatCloud.Modules;
using MatDrive.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace MatDrive.CloudModule.Tests;

/// <summary>MatCloud's host services as the contract describes them, in memory: the accounts, the app switch, the shell, the database, the files, the device routes.</summary>
public sealed class FakeCloud(string connectionString, string dataDirectory) : ICloudAccounts, ICloudAppSwitch, IModuleShell, IModuleDatabase, IModuleFiles, IDeviceRoutes, ICloudFiles
{
    public Actor? Current { get; set; }

    /// <summary>The file handlers of the other modules (MatCloud.Modules 1.3): the office module's Texte for a Word file by default.</summary>
    public List<FileHandler> Handlers { get; } = [new("office.text", "Texte", ["docx"], FileAction.View | FileAction.Edit | FileAction.Create, "/Office/Open", Icon: "file-doc", Rank: 10,
        NewLabel: "Neues Dokument", NewExtension: "docx")];

    public Task<IReadOnlyList<FileHandler>> HandlersForAsync(string fileName, FileAction action = FileAction.View, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<FileHandler>>([.. Handlers.Where(h => h.Opens(fileName) && h.Can(action)).OrderByDescending(h => h.Rank)]);

    public Task<IReadOnlyList<FileHandler>> CreatorsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FileHandler>>([.. Handlers.Where(h => h.Can(FileAction.Create))]);

    /// <summary>MatCloud's address of a file in a handler: here readable, a real host signs it.</summary>
    public Task<string?> OpenUrlAsync(Actor actor, CloudFileRef file, string fileName, string? handlerId = null, CancellationToken ct = default)
        => Task.FromResult(Handlers.FirstOrDefault(h => h.Opens(fileName) && (handlerId is null || h.Id == handlerId)) is { } h ? $"{h.OpenPath}?file={file.Source}-{file.Id}-{actor.UserId}" : null);

    public CloudFileRef? Resolve(string? token, Actor actor, string app) => null;

    public Task<CloudFileInfo?> InfoAsync(Actor actor, CloudFileRef file, CancellationToken ct = default) => throw new NotSupportedException("the tests call the module's FileSource");

    public Task<Stream?> OpenReadAsync(Actor actor, CloudFileRef file, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<CloudFileSave> SaveAsync(Actor actor, CloudFileRef file, Stream content, string ifMatch, string app, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<CloudFileSave> CreateAsync(Actor actor, CloudFileRef nextTo, string name, Stream content, string app, CancellationToken ct = default) => throw new NotSupportedException();

    public Dictionary<long, CloudAccount> Accounts { get; } = [];

    public bool Enabled { get; set; } = true;

    public string ConnectionString { get; } = connectionString;

    public string DataDirectory { get; } = dataDirectory;


    public string Layout => "_Layout";

    public string Language => "de";

    public TimeZoneInfo TimeZone => TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public Task<string?> PublicUrlAsync(HttpContext? http, CancellationToken ct = default) => Task.FromResult<string?>("https://cloud.example.com");

    public Task<CloudAccount?> FindAsync(long id, CancellationToken ct = default) => Task.FromResult(Accounts.GetValueOrDefault(id));

    public Task<IReadOnlyDictionary<long, CloudAccount>> FindManyAsync(IEnumerable<long> ids, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<long, CloudAccount>>(ids.Where(Accounts.ContainsKey).Distinct().ToDictionary(id => id, id => Accounts[id]));

    public Task<CloudAccount?> FindBySignInNameAsync(string signInName, CancellationToken ct = default)
        => Task.FromResult(Accounts.Values.FirstOrDefault(a => string.Equals(a.SignInName, signInName, StringComparison.OrdinalIgnoreCase)));

    public Task<CloudAccount?> FindToShareWithAsync(string typed, CancellationToken ct = default)
        => Task.FromResult(Accounts.Values.FirstOrDefault(a => a.IsActive && string.Equals(a.SignInName, typed.Trim(), StringComparison.OrdinalIgnoreCase)));

    public Task<bool> IsEnabledAsync(string appId, CancellationToken ct = default) => Task.FromResult(Enabled);

    public string SwitchedOffText(string appId) => "Die App ist ausgeschaltet.";

    public string DirectoryOf(string appId)
    {
        var folder = Path.Combine(DataDirectory, appId);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>The guard of MatCloud in short: a device of the app or of a guest, while the app is on (403 otherwise).</summary>
    public RouteGroupBuilder ForApp(IEndpointRouteBuilder routes, string appId, bool guests = false)
    {
        var group = routes.MapGroup(string.Empty);
        group.AddEndpointFilter(async (context, next) =>
        {
            if (Current is not { DeviceId: not null } device || (device.App != appId && !(guests && DriveModule.Guests.Contains(device.App!))) || !Enabled)
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return await next(context);
        });
        return group;
    }

    public Actor ActorOf(HttpContext http) => Current ?? throw new InvalidOperationException("no device");

    public CloudAccount Add(long id, string name)
    {
        var account = new CloudAccount(id, name.ToLowerInvariant() + "@example.com", name, false, true);
        Accounts[id] = account;
        return account;
    }

    /// <summary>MatCloud with the module installed, in memory (TestServer): the host services, the module's services, its migrations, its endpoints.</summary>
    public async Task<WebApplication> StartAsync(DriveModule module)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton<ICloudAccounts>(this);
        builder.Services.AddSingleton<ICloudAppSwitch>(this);
        builder.Services.AddSingleton<IModuleShell>(this);
        builder.Services.AddSingleton<IModuleDatabase>(this);
        builder.Services.AddSingleton<IModuleFiles>(this);
        builder.Services.AddSingleton<IDeviceRoutes>(this);
        builder.Services.AddSingleton<ICloudFiles>(this);
        builder.Services.AddSingleton(this);
        builder.Services.AddAuthentication("fake").AddScheme<AuthenticationSchemeOptions, FakeAuth>("fake", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRazorPages(o => module.ConfigurePages(o.Conventions)).AddApplicationPart(typeof(MatDrive.Hosting.MatDriveWeb).Assembly).AddApplicationPart(typeof(MatUi.Razor.UiAssets).Assembly);
        module.AddServices(builder.Services);
        var app = builder.Build();

        // the host's start: its migrations, then the module's DbContexts
        using (var scope = app.Services.CreateScope())
        {
            foreach (var type in module.DbContexts)
            {
                await ((DbContext)scope.ServiceProvider.GetRequiredService(type)).Database.MigrateAsync();
            }
        }

        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRazorPages();
        module.MapEndpoints(app);
        await app.StartAsync();
        return app;
    }

    /// <summary>A browser signed in as the actor of the fake (any request is that account).</summary>
    private sealed class FakeAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, FakeCloud cloud)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (cloud.Current is not { } actor)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture))], "fake");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "fake")));
        }
    }
}

/// <summary>Databases of their own on the server of <c>MATDRIVE_TEST_DB</c>.</summary>
public static class TestDb
{
    public static string? Admin => Environment.GetEnvironmentVariable("MATDRIVE_TEST_DB") is { Length: > 0 } v ? v : null;

    public static async Task<string> CreateAsync()
    {
        var database = "matdrive_m_" + Guid.NewGuid().ToString("N")[..12];
        await ExecuteAsync(Admin!, $"CREATE DATABASE \"{database}\"");
        return new NpgsqlConnectionStringBuilder(Admin!) { Database = database }.ConnectionString;
    }

    public static async Task DropAsync(string connection)
    {
        NpgsqlConnection.ClearAllPools();
        await ExecuteAsync(Admin!, $"DROP DATABASE IF EXISTS \"{new NpgsqlConnectionStringBuilder(connection).Database}\" WITH (FORCE)");
    }

    public static async Task ExecuteAsync(string connection, string sql)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        await using var command = new NpgsqlCommand(sql, c);
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class DbFactAttribute : FactAttribute
{
    public DbFactAttribute()
    {
        if (TestDb.Admin is null)
        {
            Skip = "MATDRIVE_TEST_DB is not set.";
        }
    }
}
