using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MatDrive.Services.WebDav;

/// <summary>The registration of the WebDAV server: its services and the endpoint <c>/dav/</c>.</summary>
public static class WebDavEndpoints
{
    /// <summary>
    /// <c>/dav</c> and everything below it, every method. Anonymous for the cookie sign-in of the pages (no redirect to the sign-in page, no anti-forgery
    /// token): WebDAV signs in with HTTP Basic itself (<see cref="WebDavHandler"/>).
    /// </summary>
    public static IEndpointConventionBuilder MapWebDav(this IEndpointRouteBuilder app)
        => app.Map("/dav/{**path}", WebDavHandler.HandleAsync)
            .AllowAnonymous()
            .WithMetadata(new DisableRequestSizeLimitAttribute())
            .WithDisplayName("WebDAV");
}
