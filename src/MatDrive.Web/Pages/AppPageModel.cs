using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatDrive.Pages;

/// <summary>
/// What every page of MatDrive behind the host's sign-in needs: the person (from the host's actor, <see cref="IDriveHost"/>), the messages after a redirect, the
/// addresses below MatDrive's base path. Before a handler runs, the person exists in MatDrive (<see cref="PeopleService.EnsureAsync(MatDriveDb, DriveActor, CancellationToken)"/>).
/// </summary>
public abstract class AppPageModel : PageModel
{
    protected IDriveHost DriveHost => HttpContext.RequestServices.GetRequiredService<IDriveHost>();

    protected CurrentPerson Me => HttpContext.RequestServices.GetRequiredService<CurrentPerson>();

    /// <summary>Where MatDrive lives in its host (the base path of links).</summary>
    public DriveOptions Where => HttpContext.RequestServices.GetRequiredService<DriveOptions>();

    protected long UserId => Me.RequiredId;

    public DateOnly Today => Dates.Today(Me.TimeZone);

    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        if (await DriveHost.ActorAsync(HttpContext.RequestAborted) is { } actor)
        {
            await PeopleService.EnsureAsync(HttpContext.RequestServices.GetRequiredService<MatDriveDb>(), actor, HttpContext.RequestAborted);
        }

        await next();
    }

    protected void Flash(string message) => TempData["Flash"] = message;

    protected void FlashError(string message) => TempData["FlashError"] = message;

    /// <summary>A path of MatDrive in this host (<c>/drive/trash</c> → <c>/Drive/drive/trash</c> in MatCloud).</summary>
    protected string At(string path) => Where.At(path);

    /// <summary>Back to where the person came from, only to an address of this app.</summary>
    protected IActionResult Back(string? returnUrl, string fallback)
        => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : LocalRedirect(fallback);

    /// <summary>The address of this page with its query (the return address of the forms on it).</summary>
    public string Here => Request.Path + Request.QueryString;

    /// <summary>The public address of the host (links in mails, shared links): the host's, else the address of this request.</summary>
    protected async Task<string> OriginAsync()
        => (await DriveHost.PublicUrlAsync(HttpContext.RequestAborted))?.TrimEnd('/') ?? $"{Request.Scheme}://{Request.Host}{Request.PathBase}";
}
