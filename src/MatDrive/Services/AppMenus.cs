using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MatDrive.Localization;

namespace MatDrive.Services;

/// <summary>One menu of the menus a shell shows for the page (MatDesign docs/PLATFORM.md "The menus of the window in front").</summary>
public sealed record AppMenu(string Label, IReadOnlyList<AppMenuItem> Items);

/// <summary>An entry: a link (<see cref="Href"/>, a path of MatDrive), a command (<see cref="Command"/>: the element with that <c>data-app-command</c> is clicked) or a line.</summary>
public sealed record AppMenuItem(string? Label = null, string? Href = null, string? Command = null, bool Separator = false)
{
    public static AppMenuItem Line { get; } = new(Separator: true);
}

/// <summary>
/// The menus of MatDrive in a shell's bar (MatOS shows them in its status bar while MatDrive's window is in front, like the menu bar of a Mac): MatDrive (about, storage,
/// settings, administration), File (a new folder, the documents of MatOffice) and Go (the places of the drive and the shared drives). <c>_Layout</c> writes them into
/// <c>&lt;template data-app-menu&gt;</c>; matui.js gives them to the shell, and MatPlatform's <c>MatAppMenuTagHelper</c> names the shells (<c>MAT_FRAME_ANCESTORS</c>).
/// Uploads are not offered: a file picker needs a click inside the page, which a command from the shell is not.
/// </summary>
public static partial class AppMenus
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    [GeneratedRegex("[^a-z0-9-]")]
    private static partial Regex NotCommand();

    /// <summary>The command of a new document of MatOffice: <c>new-office-&lt;kind&gt;</c>, the kind in the characters a command may have.</summary>
    public static string OfficeCommand(string kind) => "new-office-" + NotCommand().Replace(kind.ToLowerInvariant(), "-");

    public static IReadOnlyList<AppMenu> For(MenuModel menu, bool admin)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var app = new List<AppMenuItem>
        {
            new(Text.T("About.Title"), "/About"),
            AppMenuItem.Line,
            new(Text.T("Drive.Storage"), "/drive/storage"),
            new(Text.T("Settings.Title"), "/Account"),
        };
        if (admin)
        {
            app.Add(new AppMenuItem(Text.T("Admin.Title"), "/Admin/Users"));
        }

        var file = new List<AppMenuItem> { new(Text.T("Drive.NewFolder"), Command: "new-folder") };
        if (menu.OfficeKinds.Count > 0)
        {
            file.Add(AppMenuItem.Line);
            file.AddRange(menu.OfficeKinds.Select(k => new AppMenuItem(k.Name, Command: OfficeCommand(k.Kind))));
        }

        var go = new List<AppMenuItem>
        {
            new(Text.T("Drive.My"), "/drive"),
            new(Text.T("Drive.SharedWithMe"), "/drive/shared"),
            new(Text.T("Drive.Recent"), "/drive/recent"),
            new(Text.T("Drive.Starred"), "/drive/starred"),
            new(Text.T("Drive.Trash"), "/drive/trash"),
            AppMenuItem.Line,
        };
        go.AddRange(menu.SharedDrives.Take(20).Select(d => new AppMenuItem(d.Name, "/drive/shared-drive/" + d.Id)));
        go.Add(new AppMenuItem(Text.T("Drives.Manage"), "/drives"));

        return
        [
            new AppMenu(Ui.AppName, app),
            new AppMenu(Text.T("AppMenu.File"), file),
            new AppMenu(Text.T("AppMenu.Go"), go),
        ];
    }

    /// <summary>
    /// The JSON of the template: <c>{"menus": [...]}</c>. The default encoder writes <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c> as <c><</c> and so on, so a name
    /// (of a shared drive) can never close the template.
    /// </summary>
    public static string ToJson(IReadOnlyList<AppMenu> menus) => JsonSerializer.Serialize(new { menus }, Json);
}
