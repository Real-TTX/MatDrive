using MatDrive.Data;
using MatDrive.Localization;
using MatDrive.Services.Accounts;
using Microsoft.AspNetCore.Mvc;

namespace MatDrive.Pages.Account.Apps;

/// <summary>
/// The page of the sign-in of a device (the <c>verificationUrl</c> of <c>/api/v1/drive/device/start</c>): behind the sign-in of MatDrive (the password or MatIdentity,
/// which come back here with the code), it shows the app, the name of the device and the code the device shows, and the person allows or refuses the device for their
/// own account – any person, not only administrators. Allowed, the device gets the app password "MatDrive · &lt;device&gt;" at its next poll. Without a code (or with an
/// old one) the person types the code.
/// </summary>
public sealed class LinkModel(AppDbContext db, MatDrive.Services.CurrentUser account) : AppPageModel
{
    [BindProperty(SupportsGet = true)]
    public string Code { get; set; } = string.Empty;

    public DeviceRequest? Device { get; private set; }

    public string AccountName => account.Snapshot is { } s ? $"{s.DisplayName} ({s.Email})" : string.Empty;

    /// <summary>The name of the app password the device gets.</summary>
    public string PasswordName => Device is null ? string.Empty : DeviceSignIn.PasswordName(Device.App, Device.DeviceName);

    public async Task OnGetAsync()
    {
        Device = await DeviceSignIn.FindAsync(db, Code, HttpContext.RequestAborted);
        if (Device is null && !string.IsNullOrWhiteSpace(Code))
        {
            ModelState.AddModelError(nameof(Code), Text.T("Apps.Link.Unknown"));
        }
    }

    public Task<IActionResult> OnPostAllowAsync() => DecideAsync(true);

    public Task<IActionResult> OnPostRefuseAsync() => DecideAsync(false);

    private async Task<IActionResult> DecideAsync(bool allow)
    {
        var (decision, request) = await DeviceSignIn.DecideAsync(db, UserId, Code, allow, HttpContext.RequestAborted);
        switch (decision)
        {
            case DeviceDecision.Unknown:
                ModelState.AddModelError(nameof(Code), Text.T("Apps.Link.Unknown"));
                return Page();
            case DeviceDecision.TooMany:
                Device = request;
                ModelState.AddModelError(string.Empty, Text.T("AppPasswords.TooMany"));
                return Page();
        }

        Flash(Text.T(allow ? "Apps.Link.Allowed" : "Apps.Link.Refused", request!.AppName, request.DeviceName));
        return LocalRedirect("/Account/AppPasswords");
    }
}
