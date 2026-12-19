namespace MatDrive.Services.Files;

/// <summary>
/// Where the changes of the current flow of work come from: the device and the app of a request through the API for apps (<c>ANNA-PC</c>, <c>write</c>). A new
/// version names them (<see cref="MatDrive.Data.NodeVersion.Device"/>, <see cref="MatDrive.Data.NodeVersion.App"/>) and "Recent" names the app (<see cref="MatDrive.Data.NodeVisit.App"/>); the
/// browser, WebDAV and the office editor set none. Like <see cref="ActivityLog.From"/>: dispose the answer to end it.
/// </summary>
public static class Saves
{
    private static readonly AsyncLocal<(string? Device, string? App, bool IsSync)> Current = new();

    /// <summary>The device of the current flow (null: the browser and the others).</summary>
    public static string? Device => Current.Value.Device;

    /// <summary>The app of the current flow.</summary>
    public static string? App => Current.Value.App;

    /// <summary>A program keeps the files the same as its own in this flow, nobody opens them: they do not belong into "Recent".</summary>
    public static bool IsSync => Current.Value.IsSync;

    public static IDisposable From(string? device, string? app, bool isSync = false)
    {
        var before = Current.Value;
        Current.Value = (Trim(device, 100), Trim(app, 32), isSync);
        return new Scope(before);
    }

    private static string? Trim(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().Length > max ? text.Trim()[..max] : text.Trim();

    private sealed class Scope((string?, string?, bool) before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}
