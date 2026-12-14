using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Services;
using MatDrive.Services.Accounts;
using MatDrive.Shell;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Tests;

/// <summary>
/// The browser sign-in of a device in the standalone MatDrive (<c>/api/v1/drive/device/start</c> + <c>/poll</c>, the page <c>/Account/Apps/Link</c>,
/// <c>/api/v1/drive/info</c>): the desktop client shows a code, the person connects it after signing in, the client gets the app password "MatDrive · &lt;device&gt;"
/// once and calls the API for apps with it; refused, expired and unknown sign-ins.
/// </summary>
public sealed class DeviceSignInTests(WebDavServer server) : IClassFixture<WebDavServer>
{
    private sealed record Person(long Id, string Email, string Password);

    [DbFact]
    public async Task A_device_signs_in_in_the_browser_and_gets_an_app_password_once()
    {
        var greta = await PersonAsync("Greta", password: "Start12345");

        // what this server is
        using (var info = await server.Client.GetAsync(StandaloneAppApi.InfoPath))
        {
            Assert.Equal(HttpStatusCode.OK, info.StatusCode);
            var body = await info.Content.ReadAsStringAsync();
            Assert.Contains("\"product\":\"MatDrive\"", body, StringComparison.Ordinal);
            Assert.Contains("\"deviceSignIn\":true", body, StringComparison.Ordinal);
            Assert.Contains("\"version\":", body, StringComparison.Ordinal);
        }

        var start = await StartAsync("PC-TERMINAL");
        Assert.Matches("^[A-Z]{4}-[0-9]{4}$", start.UserCode);
        Assert.EndsWith("/Account/Apps/Link?code=" + start.UserCode, start.VerificationUrl, StringComparison.Ordinal);
        Assert.Equal((3, 600), (start.Interval, start.ExpiresIn));
        Assert.Equal((HttpStatusCode.Accepted, "pending"), await PollAsync(start.DeviceCode));

        // the person signs in, sees the code and connects the device
        using var browser = server.NewBrowser();
        await SignInAsync(browser, greta.Email, "Start12345");
        using (var page = await browser.GetAsync("/Account/Apps/Link?code=" + start.UserCode.ToLowerInvariant().Replace("-", string.Empty, StringComparison.Ordinal)))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var html = await page.Content.ReadAsStringAsync();
            Assert.Contains(start.UserCode, html, StringComparison.Ordinal);
            Assert.Contains("PC-TERMINAL", html, StringComparison.Ordinal);
            Assert.Contains("MatDrive · PC-TERMINAL", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
            using var allow = await PostFormAsync(browser, "/Account/Apps/Link?handler=Allow", html, ("Code", start.UserCode));
            Assert.Equal(HttpStatusCode.Redirect, allow.StatusCode);
            Assert.Equal("/Account/AppPasswords", allow.Headers.Location!.OriginalString);
        }

        // the poll hands out the app password once
        using (var done = await PostJsonAsync(StandaloneAppApi.DevicePollPath, new { deviceCode = start.DeviceCode }))
        {
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
            var answer = (await done.Content.ReadFromJsonAsync<PollAnswer>(AppApi.Json))!;
            Assert.Equal(("done", greta.Email, "Greta"), (answer.Status, answer.Email, answer.Name));

            // and it works with HTTP Basic on the API for apps
            var device = new Person(greta.Id, greta.Email, answer.AppPassword!);
            await SendAsync<AppListing>(device, HttpMethod.Get, AppApi.Items, null, HttpStatusCode.OK, device: "PC-TERMINAL", app: "matdrive");
        }

        Assert.Equal((HttpStatusCode.Gone, "expired"), await PollAsync(start.DeviceCode));
        await using (var db = server.NewDb())
        {
            Assert.Single(await db.AppPasswords.AsNoTracking().Where(p => p.UserId == greta.Id && p.Name == "MatDrive · PC-TERMINAL").ToListAsync());
        }

        // the same device again: the new app password replaces the old one
        var again = await StartAsync("PC-TERMINAL");
        await using (var db = server.NewDb())
        {
            Assert.Equal(DeviceDecision.Allowed, (await DeviceSignIn.DecideAsync(db, greta.Id, again.UserCode, allow: true)).Decision);
        }

        Assert.Equal((HttpStatusCode.OK, "done"), await PollAsync(again.DeviceCode));
        await using (var db = server.NewDb())
        {
            Assert.Single(await db.AppPasswords.AsNoTracking().Where(p => p.UserId == greta.Id && p.Name == "MatDrive · PC-TERMINAL").ToListAsync());
        }
    }

    [DbFact]
    public async Task A_device_sign_in_that_was_refused_expired_or_is_unknown()
    {
        var hans = await PersonAsync("Hans", password: "Start12345");

        // refused on the page
        var refused = await StartAsync("LAPTOP");
        using (var browser = server.NewBrowser())
        {
            await SignInAsync(browser, hans.Email, "Start12345");
            using var page = await browser.GetAsync("/Account/Apps/Link?code=" + refused.UserCode);
            using var refuse = await PostFormAsync(browser, "/Account/Apps/Link?handler=Refuse", await page.Content.ReadAsStringAsync(), ("Code", refused.UserCode));
            Assert.Equal(HttpStatusCode.Redirect, refuse.StatusCode);

            // a code that waits for nobody: the form to type it, with the message
            using var unknown = await browser.GetAsync("/Account/Apps/Link?code=ABCD-0000");
            Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
            Assert.Contains("name=\"Code\"", await unknown.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal((HttpStatusCode.Forbidden, "refused"), await PollAsync(refused.DeviceCode));

        // expired
        var late = await StartAsync("LAPTOP");
        await using (var db = server.NewDb())
        {
            await db.DeviceLinks.Where(d => d.UserCode == late.UserCode).ExecuteUpdateAsync(s => s.SetProperty(d => d.ExpiresDate, DateTime.UtcNow.AddMinutes(-1)));
            Assert.Equal(DeviceDecision.Unknown, (await DeviceSignIn.DecideAsync(db, hans.Id, late.UserCode, allow: true)).Decision);
        }

        Assert.Equal((HttpStatusCode.Gone, "expired"), await PollAsync(late.DeviceCode));

        // unknown, and a body that cannot be read
        Assert.Equal((HttpStatusCode.Gone, "expired"), await PollAsync("nope"));
        using var bad = await server.Client.PostAsync(StandaloneAppApi.DevicePollPath, new StringContent("{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // the page is behind the sign-in
        using var anonymous = await server.Client.GetAsync("/Account/Apps/Link?code=" + late.UserCode);
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Contains("/Account/Login", anonymous.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------

    private sealed record StartAnswer(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

    private sealed record PollAnswer(string Status, string? Email, string? Name, string? AppPassword, string? Message);

    private async Task<StartAnswer> StartAsync(string device)
    {
        using var response = await PostJsonAsync(StandaloneAppApi.DeviceStartPath, new { app = "matdrive", deviceName = device });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StartAnswer>(AppApi.Json))!;
    }

    private async Task<(HttpStatusCode, string)> PollAsync(string deviceCode)
    {
        using var response = await PostJsonAsync(StandaloneAppApi.DevicePollPath, new { deviceCode });
        return (response.StatusCode, (await response.Content.ReadFromJsonAsync<PollAnswer>(AppApi.Json))!.Status);
    }

    private Task<HttpResponseMessage> PostJsonAsync<T>(string url, T body) => server.Client.PostAsJsonAsync(url, body, AppApi.Json);

    private static async Task SignInAsync(HttpClient browser, string email, string password)
    {
        using var form = await browser.GetAsync("/Account/Login?local=1");
        using var signIn = await PostFormAsync(browser, "/Account/Login?local=1", await form.Content.ReadAsStringAsync(), ("Email", email), ("Password", password));
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
    }

    /// <summary>Posts a form of a page with its antiforgery token.</summary>
    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient browser, string url, string html, params (string Name, string Value)[] fields)
    {
        var token = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(token), "the page has no antiforgery token");
        var values = fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).Append(new("__RequestVerificationToken", token));
        return await browser.PostAsync(url, new FormUrlEncodedContent(values));
    }

    private async Task<Person> PersonAsync(string name, string? password = null)
    {
        await using var db = server.NewDb();
        var user = new User
        {
            Email = $"{name.ToLowerInvariant()}.{Guid.NewGuid():N}@example.com",
            DisplayName = name,
            PasswordHash = password is null ? string.Empty : new PasswordService().Hash(password),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var appPassword = await AppPasswords.CreateAsync(db, user.Id, "Apps");
        await using var drive = server.NewDrive();
        await PeopleService.EnsureAsync(drive, UserAdmin.PersonOf(user));
        return new Person(user.Id, user.Email, appPassword.Value!);
    }

    private async Task<HttpResponseMessage> RawAsync(Person person, HttpMethod method, string url, HttpContent? content = null, string? ifMatch = null, string? device = null,
        string? app = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(person.Email + ":" + person.Password)));
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (device is not null)
        {
            request.Headers.Add("X-Device-Name", device);
        }

        if (app is not null)
        {
            request.Headers.Add("X-App", app);
        }

        return await server.Client.SendAsync(request);
    }

    private async Task<T> SendAsync<T>(Person person, HttpMethod method, string url, HttpContent? content, HttpStatusCode expected, string? ifMatch = null, string? device = null,
        string? app = null)
    {
        using var response = await RawAsync(person, method, url, content, ifMatch, device, app);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{method} {url}: {(int)response.StatusCode} {body}");
        return System.Text.Json.JsonSerializer.Deserialize<T>(body, AppApi.Json)!;
    }
}
