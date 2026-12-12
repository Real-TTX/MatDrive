using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services.WebDav;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Shell;

/// <summary>
/// The API for apps (<see cref="AppApi"/>, <c>/api/v1/drive</c>) in the standalone MatDrive: an app signs in like a WebDAV client, with HTTP Basic, the address and an
/// app password (or the password of a local account; <see cref="DavAuthenticator"/>: remembered for two minutes, 10 failures a minute per address answer 429). The
/// headers <c>X-Device-Name</c> (the name of the device, "ANNA-PC") and <c>X-App</c> (the app, <c>write</c>) name who saves a version; without them the device is "App".
/// MatCloud hosts the same routes behind its device token (MatDrive.CloudModule).
/// </summary>
public static class StandaloneAppApi
{
    public const string DeviceHeader = "X-Device-Name";

    public const string AppHeader = "X-App";

    public static RouteGroupBuilder MapStandaloneAppApi(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup(string.Empty).AllowAnonymous();
        group.AddEndpointFilter(SignInAsync);
        group.MapDriveAppApi();
        return group;
    }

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
