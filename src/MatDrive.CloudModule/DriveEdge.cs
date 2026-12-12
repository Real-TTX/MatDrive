using System.Globalization;
using MatCloud.Modules;
using MatDrive.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace MatDrive.CloudModule;

/// <summary>
/// The edge of MatDrive in MatCloud, around every page and every endpoint of MatDrive.Web (the device API has MatCloud's guard, <see cref="IDeviceRoutes.ForApp"/>):
/// only while the app <c>drive</c> is on (else 404, as MatCloud's own pages), the pages only for the browser of an account (a device: 404), in the language of
/// the host (MatCloud sets no request culture: <see cref="IModuleShell.Language"/> is the UI culture, around the whole page with its rendering). MatDrive.Web
/// itself makes the account its person at every visit (<c>PeopleService.EnsureAsync</c>).
/// </summary>
public sealed class DriveEdge(ICloudAccounts accounts, ICloudAppSwitch apps, IModuleShell shell) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var ct = context.HttpContext.RequestAborted;
        if (!await apps.IsEnabledAsync(DriveModule.Id, ct) || accounts.Current is { DeviceId: not null })
        {
            context.Result = new NotFoundResult();
            return;
        }

        CultureInfo.CurrentUICulture = Languages.UiCulture(shell.Language);
        await next();
    }

    /// <summary>The same for the endpoints of the pages (content, uploads, the live list, links): 404 while the app is off, the host's language.</summary>
    public static async ValueTask<object?> EndpointAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var services = context.HttpContext.RequestServices;
        if (!await services.GetRequiredService<ICloudAppSwitch>().IsEnabledAsync(DriveModule.Id, context.HttpContext.RequestAborted))
        {
            return Results.NotFound();
        }

        CultureInfo.CurrentUICulture = Languages.UiCulture(services.GetRequiredService<IModuleShell>().Language);
        return await next(context);
    }
}
