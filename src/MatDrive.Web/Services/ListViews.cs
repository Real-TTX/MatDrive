using MatUi.Razor;
using Microsoft.AspNetCore.WebUtilities;

namespace MatDrive.Services;

/// <summary>
/// The two ways to show the explorer of a drive or a storage location (a table or a gallery). MatUi's toolbar switches them with links (the choice is
/// part of the address, <c>?show=gallery</c>); the last choice of a list is remembered in a cookie, so the next folder opens the same way.
/// </summary>
public static class ListViews
{
    public const string Query = "show";

    public const string List = "list";

    public const string Gallery = "gallery";

    /// <summary>The view of the list <paramref name="key"/> for this request: the address's choice (remembered), else the remembered one, else the table.</summary>
    public static string Current(HttpContext http, string key)
    {
        var cookie = "md-show-" + key;
        var asked = http.Request.Query[Query].ToString();
        if (asked is List or Gallery)
        {
            http.Response.Cookies.Append(cookie, asked, new CookieOptions
            {
                HttpOnly = true,
                IsEssential = true,
                SameSite = SameSiteMode.Lax,
                Secure = http.Request.IsHttps,
                MaxAge = TimeSpan.FromDays(365),
            });
            return asked;
        }

        return http.Request.Cookies[cookie] is Gallery ? Gallery : List;
    }

    /// <summary>The links of the toolbar's views switch: this address with the other view (the page starts again at 1).</summary>
    public static IReadOnlyList<ViewOption> Options(HttpRequest request, string current) =>
    [
        new(UrlOf(request, List), "list", Localization.Text.T("Lists.View.Table"), current == List),
        new(UrlOf(request, Gallery), "grid", Localization.Text.T("Lists.View.Gallery"), current == Gallery),
    ];

    private static string UrlOf(HttpRequest request, string view)
    {
        var pairs = request.Query
            .Where(q => q.Key is not (Query or "page" or "handler"))
            .SelectMany(q => q.Value.Select(v => new KeyValuePair<string, string?>(q.Key, v)))
            .Append(new KeyValuePair<string, string?>(Query, view));
        return QueryHelpers.AddQueryString(request.PathBase + request.Path, pairs);
    }
}
