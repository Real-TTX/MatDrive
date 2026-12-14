using System.Threading.RateLimiting;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Localization;
using MatDrive.Services.Accounts;
using MatDrive.Services.WebDav;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Shell;

/// <summary>The body of <c>device/start</c>: the app (<c>matdrive</c>) and the name of the device (<c>PC-TERMINAL</c>).</summary>
public sealed record DeviceStartRequest(string? App, string? DeviceName);

/// <summary>The body of <c>device/poll</c>.</summary>
public sealed record DevicePollRequest(string? DeviceCode);

/// <summary>
/// The answer of <c>device/poll</c>: <c>pending</c> (202), <c>done</c> (200, once: the address and the name of the person and the app password), <c>refused</c> (403),
/// <c>expired</c> (410: unknown, expired or fetched already).
/// </summary>
public sealed record DevicePollAnswer(string Status, string? Email = null, string? Name = null, string? AppPassword = null, string? Message = null);

/// <summary>The answer of <c>/api/v1/drive/info</c>.</summary>
public sealed record DriveInfo(string Product, string Version, bool DeviceSignIn);

/// <summary>
/// The API for apps (<see cref="AppApi"/>, <c>/api/v1/drive</c>) in the standalone MatDrive: an app signs in like a WebDAV client, with HTTP Basic, the address and an
/// app password (or the password of a local account; <see cref="DavAuthenticator"/>: remembered for two minutes, 10 failures a minute per address answer 429). The
/// headers <c>X-Device-Name</c> (the name of the device, "ANNA-PC") and <c>X-App</c> (the app, <c>write</c>) name who saves a version; without them the device is "App".
/// MatCloud hosts the same routes behind its device token (MatDrive.CloudModule). Before a device has an app password it signs in in the browser (anonymous, rate
/// limited): <c>device/start</c>, the person allows the code on <c>/Account/Apps/Link</c>, <c>device/poll</c> hands out the app password "MatDrive · &lt;device&gt;" once
/// (<see cref="DeviceSignIn"/>); <c>/api/v1/drive/info</c> tells a client that this is a MatDrive.
/// </summary>
public static class StandaloneAppApi
{
    public const string DeviceHeader = "X-Device-Name";

    public const string AppHeader = "X-App";

    /// <summary>The sign-in of a device in the browser: <c>device/start</c> (the device asks for a code).</summary>
    public const string DeviceStartPath = AppApi.Root + "/device/start";

    /// <summary><c>device/poll</c>: the device asks whether the person allowed it (202 pending, 200 done once, 403 refused, 410 expired).</summary>
    public const string DevicePollPath = AppApi.Root + "/device/poll";

    /// <summary>What this server is (anonymous): lets a client tell a standalone MatDrive from a MatCloud.</summary>
    public const string InfoPath = AppApi.Root + "/info";

    /// <summary>The rate limit of the sign-in of devices (start and poll, anonymous): per address.</summary>
    public const string SignInPolicy = "appsignin";

    public static RouteGroupBuilder MapStandaloneAppApi(this IEndpointRouteBuilder routes)
    {
        // before there is an app password: anonymous, outside the group of HTTP Basic
        routes.MapGet(InfoPath, () => Results.Json(new DriveInfo("MatDrive", AppInfo.Version, true), AppApi.Json)).AllowAnonymous();
        var device = routes.MapGroup(string.Empty).AllowAnonymous().RequireRateLimiting(SignInPolicy);
        device.MapPost(DeviceStartPath, StartAsync);
        device.MapPost(DevicePollPath, PollAsync);

        var group = routes.MapGroup(string.Empty).AllowAnonymous();
        group.AddEndpointFilter(SignInAsync);
        group.MapDriveAppApi();
        group.MapDriveAppSharing();
        return group;
    }

    /// <summary>The sign-in of devices: 40 requests a minute per address (a start and a poll every 3 s).</summary>
    public static void AddRateLimit(RateLimiterOptions options)
        => options.AddPolicy(SignInPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 40, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    private static async Task<IResult> StartAsync(HttpContext http, AppDbContext db, IDriveHost host)
    {
        if (await BodyAsync<DeviceStartRequest>(http) is not { } body)
        {
            return BadBody();
        }

        var origin = (await host.PublicUrlAsync(http.RequestAborted))?.TrimEnd('/') ?? $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
        return Results.Json(await DeviceSignIn.StartAsync(db, body.App, body.DeviceName, origin, http.RequestAborted), AppApi.Json);
    }

    private static async Task<IResult> PollAsync(HttpContext http, AppDbContext db)
    {
        if (await BodyAsync<DevicePollRequest>(http) is not { } body)
        {
            return BadBody();
        }

        var poll = await DeviceSignIn.PollAsync(db, body.DeviceCode, http.RequestAborted);
        return poll.State switch
        {
            DevicePollState.Pending => Results.Json(new DevicePollAnswer("pending"), AppApi.Json, statusCode: StatusCodes.Status202Accepted),
            DevicePollState.Done => Results.Json(new DevicePollAnswer("done", poll.Email, poll.Name, poll.AppPassword), AppApi.Json),
            DevicePollState.Refused => Results.Json(new DevicePollAnswer("refused", Message: Text.T("Apps.Link.Api.Refused")), AppApi.Json, statusCode: StatusCodes.Status403Forbidden),
            _ => Results.Json(new DevicePollAnswer("expired", Message: Text.T("Apps.Link.Api.Expired")), AppApi.Json, statusCode: StatusCodes.Status410Gone),
        };
    }

    private static async Task<T?> BodyAsync<T>(HttpContext http)
        where T : class
    {
        try
        {
            return await http.Request.ReadFromJsonAsync<T>(AppApi.Json, http.RequestAborted);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or BadHttpRequestException)
        {
            return null;
        }
    }

    private static IResult BadBody()
        => Results.Json(new AppConflict(Text.T("Files.Api.BadBody"), null, null), AppApi.Json, statusCode: StatusCodes.Status400BadRequest);

    private static async ValueTask<object?> SignInAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        var db = services.GetRequiredService<AppDbContext>();
        var (result, user) = await services.GetRequiredService<DavAuthenticator>()
            .SignInAsync(db, http.Request.Headers.Authorization, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
        if (result == DavSignIn.Throttled)
        {
            return Results.Json(new AppConflict(Localization.Text.T("Files.Api.SignIn"), null, null), AppApi.Json, statusCode: StatusCodes.Status429TooManyRequests);
        }

        var account = user is null ? null : await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == user.Id && u.IsActive, http.RequestAborted);
        if (result != DavSignIn.Ok || account is null)
        {
            http.Response.Headers.WWWAuthenticate = "Basic realm=\"MatDrive\", charset=\"UTF-8\"";
            return Results.Json(new AppConflict(Localization.Text.T("Files.Api.SignIn"), null, null), AppApi.Json, statusCode: StatusCodes.Status401Unauthorized);
        }

        var device = http.Request.Headers[DeviceHeader].ToString();
        var app = http.Request.Headers[AppHeader].ToString();
        http.Items[StandaloneDriveHost.DeviceKey] = new DriveActor(account.Id, account.DisplayName, account.Email, account.Role == UserRole.Admin, DriveChannel.Device,
            string.IsNullOrWhiteSpace(device) ? "App" : device, string.IsNullOrWhiteSpace(app) ? null : app, account.Language, account.TimeZone);
        return await next(context);
    }
}
