using System.Security.Cryptography;
using System.Text;
using MatDrive.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services.Accounts;

/// <summary>What a device gets when it starts its sign-in (the answer of <c>POST /api/v1/drive/device/start</c>).</summary>
public sealed record DeviceStart(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

/// <summary>A sign-in that waits for the person, as the page <c>/Account/Apps/Link</c> shows it.</summary>
public sealed record DeviceRequest(string UserCode, string App, string AppName, string DeviceName, DateTime ExpiresDate);

/// <summary>What polling a device code gives.</summary>
public enum DevicePollState
{
    /// <summary>The person has not decided yet (202 <c>pending</c>).</summary>
    Pending,

    /// <summary>Allowed: the app password is handed out this once (200 <c>done</c>).</summary>
    Done,

    /// <summary>The person refused it (403 <c>refused</c>).</summary>
    Refused,

    /// <summary>Unknown, expired, fetched already, or the person was switched off (410 <c>expired</c>).</summary>
    Expired,
}

public sealed record DevicePoll(DevicePollState State, string? Email = null, string? Name = null, string? AppPassword = null);

/// <summary>What became of the decision on the page.</summary>
public enum DeviceDecision
{
    Allowed,
    Refused,

    /// <summary>The code waits for nobody (unknown, expired, decided already).</summary>
    Unknown,

    /// <summary>The person has the most app passwords already.</summary>
    TooMany,
}

/// <summary>
/// The sign-in of a device in the browser for the standalone MatDrive (RFC 8628 in short, like MatDo and MatBill): the desktop client of MatDrive starts it and shows a
/// code (<see cref="StartAsync"/>), the person opens <see cref="LinkPath"/> (behind the normal sign-in: the password or MatIdentity), compares the code and allows the
/// device for their own account (<see cref="DecideAsync"/>); the device, polling with its secret device code (<see cref="PollAsync"/>), then gets an app password
/// "MatDrive · &lt;device&gt;" once (it replaces an older one of the same name) and calls the API for apps with HTTP Basic, as WebDAV does. Only the hash of the
/// device code is kept, the app password only as a hash (<see cref="AppPasswords"/>). MatCloud has its own sign-in of devices; this is the shell's.
/// </summary>
public static class DeviceSignIn
{
    /// <summary>Seconds the device waits between two polls.</summary>
    public const int Interval = 3;

    /// <summary>Seconds a sign-in waits for its person.</summary>
    public const int ExpiresInSeconds = 600;

    /// <summary>The page where the person allows the device.</summary>
    public const string LinkPath = "/Account/Apps/Link";

    /// <summary>The desktop client of MatDrive (its <c>app</c>).</summary>
    public const string DesktopApp = "matdrive";

    // no 0/O, 1/I/L: what a person reads off a screen and types
    private const string Letters = "ABCDEFGHJKMNPQRSTUVWXYZ";

    /// <summary>A MatNote server that keeps the notes as files in the Drive (its <c>app</c>; MatNote docs/DRIVE.md).</summary>
    public const string NoteServerApp = "matnote";

    /// <summary>How an app is named ("matdrive" is "MatDrive", "matnote" is "MatNote"); another app as it calls itself.</summary>
    public static string AppName(string? app) => app?.ToLowerInvariant() switch
    {
        DesktopApp => "MatDrive",
        NoteServerApp => "MatNote",
        _ => app ?? string.Empty,
    };

    /// <summary>The name of the app password a device gets: "MatDrive · PC-TERMINAL".</summary>
    public static string PasswordName(string app, string deviceName)
    {
        var name = $"{AppName(app)} · {deviceName}";
        return name.Length > 80 ? name[..80] : name;
    }

    /// <summary>A code as the person may type it (<c>wxyz1234</c>, <c>WXYZ 1234</c>) in its stored form <c>WXYZ-1234</c>.</summary>
    public static string NormalizeUserCode(string? code)
    {
        var clean = new string((code ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return clean.Length == 8 ? $"{clean[..4]}-{clean[4..]}" : clean;
    }

    /// <summary>Starts the sign-in of a device; <paramref name="origin"/> is the public address of MatDrive (the page of <see cref="DeviceStart.VerificationUrl"/>).</summary>
    public static async Task<DeviceStart> StartAsync(AppDbContext db, string? app, string? deviceName, string origin, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        await db.DeviceLinks.Where(d => d.ExpiresDate < now.AddDays(-1)).ExecuteDeleteAsync(ct);

        var deviceCode = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string userCode;
        do
        {
            var letters = new string(Enumerable.Range(0, 4).Select(_ => Letters[RandomNumberGenerator.GetInt32(Letters.Length)]).ToArray());
            userCode = $"{letters}-{RandomNumberGenerator.GetInt32(10000):D4}";
        }
        while (await db.DeviceLinks.AnyAsync(d => d.UserCode == userCode && d.ExpiresDate > now, ct));

        db.DeviceLinks.Add(new DeviceLink
        {
            DeviceCodeHash = Hash(deviceCode),
            UserCode = userCode,
            App = Clean(app, 40) is { Length: > 0 } a ? a.ToLowerInvariant() : DesktopApp,
            DeviceName = Clean(deviceName, 60) is { Length: > 0 } device ? device : "?",
            ExpiresDate = now.AddSeconds(ExpiresInSeconds),
        });
        await db.SaveChangesAsync(ct);

        var url = $"{origin.TrimEnd('/')}{LinkPath}?code={Uri.EscapeDataString(userCode)}";
        return new DeviceStart(deviceCode, userCode, url, Interval, ExpiresInSeconds);
    }

    /// <summary>
    /// The device asks whether the person decided. Allowed: the app password is made and handed out this once (the link is used up in the same step, so two polls at
    /// the same moment cannot both get one); an older app password of the same name goes.
    /// </summary>
    public static async Task<DevicePoll> PollAsync(AppDbContext db, string? deviceCode, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(deviceCode) || deviceCode.Length > 200)
        {
            return new DevicePoll(DevicePollState.Expired);
        }

        var now = DateTime.UtcNow;
        var hash = Hash(deviceCode);
        var link = await db.DeviceLinks.AsNoTracking().FirstOrDefaultAsync(d => d.DeviceCodeHash == hash, ct);
        switch (link?.State)
        {
            case null or DeviceLinkState.Done:
                return new DevicePoll(DevicePollState.Expired);
            case DeviceLinkState.Refused:
                return new DevicePoll(DevicePollState.Refused);
            case DeviceLinkState.Pending:
                return new DevicePoll(link.ExpiresDate > now ? DevicePollState.Pending : DevicePollState.Expired);
        }

        if (link.ExpiresDate <= now
            || await db.DeviceLinks.Where(d => d.Id == link.Id && d.State == DeviceLinkState.Allowed).ExecuteUpdateAsync(s => s.SetProperty(d => d.State, DeviceLinkState.Done), ct) != 1)
        {
            return new DevicePoll(DevicePollState.Expired);
        }

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == link.UserId && u.IsActive, ct);
        if (user is null)
        {
            return new DevicePoll(DevicePollState.Expired);
        }

        var name = PasswordName(link.App, link.DeviceName);
        await db.AppPasswords.Where(p => p.UserId == user.Id && p.Name == name).ExecuteDeleteAsync(ct);
        var created = await AppPasswords.CreateAsync(db, user.Id, name, ct);
        return created.Ok
            ? new DevicePoll(DevicePollState.Done, user.Email, string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : user.DisplayName, created.Value)
            : new DevicePoll(DevicePollState.Expired);
    }

    /// <summary>The sign-in that waits under this code (case and dash do not matter); null when there is none or it expired.</summary>
    public static async Task<DeviceRequest?> FindAsync(AppDbContext db, string? userCode, CancellationToken ct = default)
    {
        var link = await PendingAsync(db, userCode, track: false, ct);
        return link is null ? null : RequestOf(link);
    }

    /// <summary>The person allows (or refuses) the device that shows this code, for their own account.</summary>
    public static async Task<(DeviceDecision Decision, DeviceRequest? Request)> DecideAsync(AppDbContext db, long userId, string? userCode, bool allow, CancellationToken ct = default)
    {
        var link = await PendingAsync(db, userCode, track: true, ct);
        if (link is null)
        {
            return (DeviceDecision.Unknown, null);
        }

        // the app password of the same name is replaced, so it does not count
        var name = PasswordName(link.App, link.DeviceName);
        if (allow && await db.AppPasswords.CountAsync(p => p.UserId == userId && p.Name != name, ct) >= AppPasswords.MaxPerPerson)
        {
            return (DeviceDecision.TooMany, RequestOf(link));
        }

        link.State = allow ? DeviceLinkState.Allowed : DeviceLinkState.Refused;
        link.UserId = userId;
        await db.SaveChangesAsync(ct);
        return (allow ? DeviceDecision.Allowed : DeviceDecision.Refused, RequestOf(link));
    }

    private static async Task<DeviceLink?> PendingAsync(AppDbContext db, string? userCode, bool track, CancellationToken ct)
    {
        var code = NormalizeUserCode(userCode);
        if (code.Length != 9)
        {
            return null;
        }

        var now = DateTime.UtcNow;
        var links = track ? db.DeviceLinks : db.DeviceLinks.AsNoTracking();
        return await links.FirstOrDefaultAsync(d => d.UserCode == code && d.State == DeviceLinkState.Pending && d.ExpiresDate > now, ct);
    }

    private static DeviceRequest RequestOf(DeviceLink link) => new(link.UserCode, link.App, AppName(link.App), link.DeviceName, link.ExpiresDate);

    private static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>Without control characters, trimmed and cut to <paramref name="max"/> characters.</summary>
    private static string Clean(string? text, int max)
    {
        var value = new string((text ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        return value.Length > max ? value[..max].TrimEnd() : value;
    }
}
