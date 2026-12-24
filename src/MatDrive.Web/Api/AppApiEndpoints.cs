using MatDrive.Data;
using MatDrive.Services.Files;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace MatDrive.Api;

/// <summary>
/// The routes of the API for apps (<see cref="AppApi"/>). The host maps them on a group that carries its guard (the standalone MatDrive: HTTP Basic with an app
/// password; MatCloud: its device token, the app and its guests) and makes the actor of the request a <see cref="DriveChannel.Device"/> with the device's name and
/// app (<see cref="IDriveHost.Actor"/>). Every route hands the request to <see cref="AppItems"/>, which checks again. The routes are the same paths in every host
/// (<c>/api/v1/drive/…</c>), not below MatDrive's base path: the apps know them.
/// </summary>
public static class AppApiEndpoints
{
    /// <summary>The default body limit of the routes: one piece of an upload and room around it (a route that takes a whole file raises its own).</summary>
    public const long MaxRequestBodyBytes = AppApi.MaxChunkBytes + 1024 * 1024;

    public static RouteGroupBuilder MapDriveAppApi(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup(string.Empty);
        api.AddEndpointFilter(PersonAsync);

        api.MapGet(AppApi.Items, async (HttpContext http, MatDriveDb db, long? parentId, string? sort, bool? descending, int? offset, int? limit) =>
            Answer(await AppItems.ListAsync(db, ActorOf(http), parentId, SortOf(sort), descending ?? false, offset ?? 0, limit ?? 200, http.RequestAborted)));
        api.MapGet(AppApi.Items + "/{id:long}", async (HttpContext http, MatDriveDb db, long id) =>
        {
            var item = await AppItems.GetAsync(db, ActorOf(http), id, http.RequestAborted);
            return item.Ok
                ? Json(item.Value! with { WebUrl = (await WebAsync(http)).Item(id, item.Value!.Kind == AppItemKind.Folder, item.Value.IsTrashed) })
                : Answer(item);
        });
        api.MapGet(AppApi.Search, async (HttpContext http, MatDriveDb db, string? q, int? offset, int? limit) =>
            Json(await AppItems.SearchAsync(db, ActorOf(http), q, offset ?? 0, limit ?? 200, http.RequestAborted)));
        api.MapGet(AppApi.Recent, async (HttpContext http, MatDriveDb db, int? limit) =>
            Json(await AppItems.RecentAsync(db, ActorOf(http), limit ?? 30, http.RequestAborted)));
        api.MapGet(AppApi.Starred, async (HttpContext http, MatDriveDb db, int? offset, int? limit) =>
            Json(await AppItems.StarredAsync(db, ActorOf(http), offset ?? 0, limit ?? 200, http.RequestAborted)));
        api.MapGet(AppApi.TrashList, async (HttpContext http, MatDriveDb db, int? offset, int? limit) =>
            Json(await AppItems.TrashAsync(db, ActorOf(http), offset ?? 0, limit ?? 200, http.RequestAborted)));
        api.MapGet(AppApi.Quota, async (HttpContext http, MatDriveDb db) => Json(await AppItems.QuotaAsync(db, ActorOf(http), http.RequestAborted)));

        api.MapGet(AppApi.Capabilities, async (HttpContext http, MatDriveDb db) => Json(await AppItems.CapabilitiesAsync(db, http.RequestAborted)));

        // the feed of changes and the wait for the next one (a desktop client keeps one wait open all the time)
        api.MapGet(AppApi.Changes, async (HttpContext http, MatDriveDb db, DriveOptions options, string? cursor, int? limit) =>
            Json(await AppChanges.ChangesAsync(db, ActorOf(http), cursor, limit ?? AppApi.DefaultChangeLimit, options.ChangeSettle, http.RequestAborted)));
        api.MapGet(AppApi.ChangesWait, async (HttpContext http, MatDriveDb db, DriveOptions options, string? cursor, int? timeout) =>
        {
            try
            {
                return Json(await AppChanges.WaitAsync(db, ActorOf(http), cursor, timeout ?? AppApi.DefaultWaitSeconds, options.ChangeSettle, http.RequestAborted));
            }
            catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
            {
                return Results.Empty; // the app went away
            }
        });

        api.MapPost(AppApi.Folders, async (HttpContext http, MatDriveDb db) =>
            await BodyAsync<AppFolderRequest>(http) is not { } request ? BadBody() : Answer(await AppItems.CreateFolderAsync(db, ActorOf(http), request.ParentId, request.Name, http.RequestAborted), StatusCodes.Status201Created));
        api.MapPost(AppApi.Items + "/{id:long}/rename", async (HttpContext http, MatDriveDb db, long id) =>
            await BodyAsync<AppRenameRequest>(http) is not { } request ? BadBody() : Answer(await AppItems.RenameAsync(db, ActorOf(http), id, request.Name, http.RequestAborted)));
        api.MapPost(AppApi.Items + "/{id:long}/move", async (HttpContext http, MatDriveDb db, long id) =>
            await BodyAsync<AppMoveRequest>(http) is not { } request ? BadBody() : Answer(await AppItems.MoveAsync(db, ActorOf(http), id, request.ParentId, http.RequestAborted)));
        api.MapPost(AppApi.Items + "/{id:long}/copy", async (HttpContext http, MatDriveDb db, BlobStore store, long id) =>
            await BodyAsync<AppCopyRequest>(http) is not { } request ? BadBody() : Answer(await AppItems.CopyAsync(db, store, ActorOf(http), id, request.ParentId, request.Name, http.RequestAborted), StatusCodes.Status201Created));
        api.MapPost(AppApi.Items + "/{id:long}/trash", async (HttpContext http, MatDriveDb db, long id) =>
            Answer(await AppItems.TrashAsync(db, ActorOf(http), id, http.RequestAborted)));
        api.MapPost(AppApi.Items + "/{id:long}/restore", async (HttpContext http, MatDriveDb db, long id) =>
            Answer(await AppItems.RestoreAsync(db, ActorOf(http), id, http.RequestAborted)));
        api.MapDelete(AppApi.Items + "/{id:long}", async (HttpContext http, MatDriveDb db, BlobStore store, long id) =>
            NoContent(await AppItems.DeleteAsync(db, store, ActorOf(http), id, http.RequestAborted)));
        api.MapPost(AppApi.Items + "/{id:long}/star", async (HttpContext http, MatDriveDb db, long id) =>
            NoContent(await AppItems.StarAsync(db, ActorOf(http), id, true, http.RequestAborted)));
        api.MapDelete(AppApi.Items + "/{id:long}/star", async (HttpContext http, MatDriveDb db, long id) =>
            NoContent(await AppItems.StarAsync(db, ActorOf(http), id, false, http.RequestAborted)));

        api.MapGet(AppApi.Items + "/{id:long}/content", async (HttpContext http, MatDriveDb db, BlobStore store, long id) =>
            Content(await AppItems.OpenAsync(db, store, ActorOf(http), id, null, http.RequestAborted)));
        api.MapPut(AppApi.Items + "/{id:long}/content", async (HttpContext http, MatDriveDb db, BlobStore store, long id) =>
        {
            AllowBody(http, AppApi.MaxSimpleUploadBytes);
            if (http.Request.ContentLength > AppApi.MaxSimpleUploadBytes)
            {
                return Error(StatusCodes.Status413PayloadTooLarge, Localization.Text.T("Files.TooLarge"), "size");
            }

            return Answer(await AppItems.SaveVersionAsync(db, store, ActorOf(http), id, http.Request.Headers.IfMatch.ToString(), http.Request.Body, http.Request.ContentLength,
                http.RequestAborted));
        });
        api.MapPost(AppApi.Files, async (HttpContext http, MatDriveDb db, BlobStore store, long? parentId, string? name, string? onConflict) =>
        {
            AllowBody(http, AppApi.MaxSimpleUploadBytes);
            if (http.Request.ContentLength > AppApi.MaxSimpleUploadBytes)
            {
                return Error(StatusCodes.Status413PayloadTooLarge, Localization.Text.T("Files.TooLarge"), "size");
            }

            return Answer(await AppItems.CreateFileAsync(db, store, ActorOf(http), parentId, name, ConflictOf(onConflict), http.Request.Body, http.Request.ContentLength,
                http.RequestAborted), StatusCodes.Status201Created);
        });

        api.MapGet(AppApi.Items + "/{id:long}/versions", async (HttpContext http, MatDriveDb db, long id) =>
            Answer(await AppItems.VersionsAsync(db, ActorOf(http), id, http.RequestAborted)));
        api.MapGet(AppApi.Items + "/{id:long}/versions/{versionId:long}/content", async (HttpContext http, MatDriveDb db, BlobStore store, long id, long versionId) =>
            Content(await AppItems.OpenAsync(db, store, ActorOf(http), id, versionId, http.RequestAborted)));
        api.MapPost(AppApi.Items + "/{id:long}/versions/{versionId:long}/restore", async (HttpContext http, MatDriveDb db, BlobStore store, long id, long versionId) =>
            Answer(await AppItems.RestoreVersionAsync(db, store, ActorOf(http), id, versionId, http.RequestAborted)));

        api.MapPost(AppApi.Uploads, async (HttpContext http, MatDriveDb db) =>
            await BodyAsync<AppUploadRequest>(http) is not { } request ? BadBody() : Answer(await AppItems.StartUploadAsync(db, ActorOf(http), request, http.RequestAborted), StatusCodes.Status201Created));
        api.MapGet(AppApi.Uploads + "/{token:guid}", async (HttpContext http, MatDriveDb db, Guid token) =>
            Answer(await AppItems.UploadStateAsync(db, ActorOf(http), token, http.RequestAborted)));
        api.MapPut(AppApi.Uploads + "/{token:guid}/chunk", async (HttpContext http, MatDriveDb db, BlobStore store, Guid token, long? offset) =>
        {
            if (http.Request.ContentLength > AppApi.MaxChunkBytes)
            {
                return Error(StatusCodes.Status413PayloadTooLarge, Localization.Text.T("Files.TooLarge"), "size");
            }

            return Answer(await AppItems.AppendAsync(db, store, ActorOf(http), token, offset ?? 0, http.Request.Body, http.RequestAborted));
        });
        api.MapPost(AppApi.Uploads + "/{token:guid}/finish", async (HttpContext http, MatDriveDb db, BlobStore store, Guid token) =>
            Answer(await AppItems.FinishUploadAsync(db, store, ActorOf(http), token, http.RequestAborted)));
        api.MapDelete(AppApi.Uploads + "/{token:guid}", async (HttpContext http, MatDriveDb db, BlobStore store, Guid token) =>
            await AppItems.CancelUploadAsync(db, store, ActorOf(http), token, http.RequestAborted)
                ? Results.NoContent()
                : Error(StatusCodes.Status404NotFound, Localization.Text.T("Files.Api.UploadMissing"), null));

        return api;
    }

    /// <summary>
    /// The routes of sharing (<see cref="AppApi.Shares"/>, links and people of an item; MatCloud contract 1.34.0), a group of their own: the host decides who reaches them
    /// (MatCloud: the devices of MatDrive's own app, not the office apps that are its guests; the standalone MatDrive: every app with an app password).
    /// </summary>
    public static RouteGroupBuilder MapDriveAppSharing(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup(string.Empty);
        api.AddEndpointFilter(PersonAsync);

        api.MapGet(AppApi.Items + "/{id:long}/shares", async (HttpContext http, MatDriveDb db, long id) =>
            Answer(await AppSharing.SharesAsync(db, ActorOf(http), id, await WebAsync(http), http.RequestAborted)));

        api.MapPost(AppApi.Items + "/{id:long}/links", async (HttpContext http, MatDriveDb db, Services.PasswordService passwords, long id) =>
            await BodyAsync<AppLinkRequest>(http) is not { } request
                ? BadBody()
                : Answer(await AppSharing.SaveLinkAsync(db, passwords, ActorOf(http), id, null, request, await WebAsync(http), http.RequestAborted), StatusCodes.Status201Created));
        api.MapPut(AppApi.Items + "/{id:long}/links/{linkId:long}", async (HttpContext http, MatDriveDb db, Services.PasswordService passwords, long id, long linkId) =>
            await BodyAsync<AppLinkRequest>(http) is not { } request
                ? BadBody()
                : Answer(await AppSharing.SaveLinkAsync(db, passwords, ActorOf(http), id, linkId, request, await WebAsync(http), http.RequestAborted)));
        api.MapDelete(AppApi.Items + "/{id:long}/links/{linkId:long}", async (HttpContext http, MatDriveDb db, long id, long linkId) =>
            NoContent(await AppSharing.DeleteLinkAsync(db, ActorOf(http), id, linkId, http.RequestAborted)));

        api.MapPost(AppApi.Items + "/{id:long}/people", async (HttpContext http, MatDriveDb db, IDriveHost host, IDriveMail mail, long id) =>
            await BodyAsync<AppShareRequest>(http) is not { } request
                ? BadBody()
                : Answer(await AppSharing.AddPersonAsync(db, host, mail, ActorOf(http), id, request, await WebAsync(http), http.RequestAborted), StatusCodes.Status201Created));
        api.MapPut(AppApi.Items + "/{id:long}/people/{shareId:long}", async (HttpContext http, MatDriveDb db, long id, long shareId) =>
            await BodyAsync<AppShareRoleRequest>(http) is not { } request
                ? BadBody()
                : Answer(await AppSharing.SetRoleAsync(db, ActorOf(http), id, shareId, request, http.RequestAborted)));
        api.MapDelete(AppApi.Items + "/{id:long}/people/{shareId:long}", async (HttpContext http, MatDriveDb db, long id, long shareId) =>
            NoContent(await AppSharing.RemovePersonAsync(db, ActorOf(http), id, shareId, http.RequestAborted)));

        return api;
    }

    /// <summary>Where the addresses of the browser start: the host's public address (else the address of this request) and MatDrive's base path.</summary>
    private static async Task<AppWeb> WebAsync(HttpContext http)
    {
        var services = http.RequestServices;
        var origin = (await services.GetRequiredService<IDriveHost>().PublicUrlAsync(http.RequestAborted))?.TrimEnd('/')
            ?? $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
        return new AppWeb(origin, services.GetRequiredService<DriveOptions>());
    }

    /// <summary>The body of a request in the JSON of the API (enums by name, as the apps send them); null when it cannot be read.</summary>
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

    private static IResult BadBody() => Error(StatusCodes.Status400BadRequest, Localization.Text.T("Files.Api.BadBody"), null);

    /// <summary>The person of the request: the host's actor (a device), as the business layer's actor; it exists in MatDrive before the route runs.</summary>
    private static async ValueTask<object?> PersonAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (await http.RequestServices.GetRequiredService<IDriveHost>().ActorAsync(http.RequestAborted) is not { } actor)
        {
            return Error(StatusCodes.Status401Unauthorized, Localization.Text.T("Files.Api.SignIn"), null);
        }

        await Services.PeopleService.EnsureAsync(http.RequestServices.GetRequiredService<MatDriveDb>(), actor, http.RequestAborted);
        http.RequestServices.GetRequiredService<CurrentPerson>().ActingId = actor.PersonId;
        var device = actor.DeviceName ?? (actor.Channel == DriveChannel.Device ? "App" : null);
        using var origin = Saves.From(device, actor.App, AppApi.SyncApps.Contains(actor.App));

        // the activity of an app is marked with its device, as WebDAV's with "webdav" (the browser's carries no mark)
        using var source = device is null ? null : ActivityLog.From(device);
        return await next(context);
    }

    private static Actor ActorOf(HttpContext http) => Actor.Of(http.RequestServices.GetRequiredService<IDriveHost>().Actor!.PersonId);

    private static IResult Json<T>(T value) => Results.Json(value, AppApi.Json);

    /// <summary>The value (200 or <paramref name="success"/>), or the error with its status (<see cref="AppApi"/>).</summary>
    public static IResult Answer<T>(AppOutcome<T> outcome, int success = StatusCodes.Status200OK)
    {
        if (outcome.Ok)
        {
            return Results.Json(outcome.Value, AppApi.Json, statusCode: success);
        }

        return outcome.Failure switch
        {
            AppFailure.NotFound => Error(StatusCodes.Status404NotFound, outcome.Error!, outcome.Field),
            AppFailure.NameTaken or AppFailure.Conflict => Conflict(StatusCodes.Status409Conflict, outcome),
            AppFailure.Changed => Conflict(StatusCodes.Status412PreconditionFailed, outcome),
            AppFailure.IfMatchMissing => Error(StatusCodes.Status428PreconditionRequired, outcome.Error!, outcome.Field),
            AppFailure.TooLarge => Error(StatusCodes.Status413PayloadTooLarge, outcome.Error!, outcome.Field),
            AppFailure.QuotaFull => Error(StatusCodes.Status507InsufficientStorage, outcome.Error!, outcome.Field),
            _ => Error(StatusCodes.Status400BadRequest, outcome.Error!, outcome.Field),
        };
    }

    private static IResult Conflict<T>(int status, AppOutcome<T> outcome)
        => Results.Json(new AppConflict(outcome.Error!, outcome.Field, outcome.Current), AppApi.Json, statusCode: status);

    private static IResult Error(int status, string message, string? field)
        => Results.Json(new AppConflict(message, field, null), AppApi.Json, statusCode: status);

    private static IResult NoContent<T>(AppOutcome<T> outcome) => outcome.Ok ? Results.NoContent() : Answer(outcome);

    /// <summary>The bytes of a file: ETag (the version), Last-Modified, ranges and If-None-Match by the framework; inline for an app, never as a page.</summary>
    private static IResult Content(AppOutcome<AppContent> outcome)
    {
        if (!outcome.Ok)
        {
            return Answer(outcome);
        }

        var file = outcome.Value!;
        return Results.File(file.PhysicalPath, file.ContentType, fileDownloadName: null, file.LastModified, EntityTagHeaderValue.Parse(file.ETag), enableRangeProcessing: true);
    }

    /// <summary>A route that takes a whole file raises the body limit of its request.</summary>
    private static void AllowBody(HttpContext http, long bytes)
    {
        var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = bytes + 64 * 1024;
        }
    }

    private static AppSort SortOf(string? value)
        => Enum.TryParse<AppSort>(value, ignoreCase: true, out var s) && Enum.IsDefined(s) ? s : AppSort.Name;

    private static AppNameConflict ConflictOf(string? value)
        => Enum.TryParse<AppNameConflict>(value, ignoreCase: true, out var c) && Enum.IsDefined(c) ? c : AppNameConflict.Fail;
}
