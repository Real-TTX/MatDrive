using System.Reflection;
using System.Text.RegularExpressions;
using MatUi.Razor;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace MatDrive.Tests;

/// <summary>
/// The forms, lists and tabs of MatDrive are MatUi's Razor helpers from the package MatUi (MatDesign docs/RAZOR.md): no copy of a helper, a model, a
/// partial or a file of the toolkit lives in this repository – neither in the product (MatDrive.Web) nor in its standalone shell. A change is made in
/// MatDesign and taken by raising MatUiVersion.
/// </summary>
public sealed partial class MatUiKitTests
{
    private static readonly Assembly Kit = typeof(ToolbarModel).Assembly;

    private static readonly Assembly[] Ours = [typeof(MatDrive.Hosting.MatDriveWeb).Assembly, typeof(MatDrive.Services.Assets).Assembly];

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatDrive.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("MatDrive.slnx not found");
    }

    private static IEnumerable<string> Files(string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Root(), "src"), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [Fact]
    public void No_type_of_ours_is_named_like_a_type_of_the_kit()
    {
        var kit = Kit.GetExportedTypes().Where(t => t.Namespace == "MatUi.Razor").Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("ToolbarModel", kit);
        var copies = Ours.SelectMany(a => a.GetTypes()).Where(t => kit.Contains(t.Name)).Select(t => t.FullName);
        Assert.Empty(copies);
    }

    [Fact]
    public void No_tag_helper_of_ours_draws_a_field_buttons_a_table_or_tabs()
    {
        // MatPlatform's own (the Connections area, the menus of a shell) are no form helpers; nothing of ours targets md-* or an element of the kit
        var kitElements = Kit.GetExportedTypes().SelectMany(t => t.GetCustomAttributes<HtmlTargetElementAttribute>()).Select(a => a.Tag).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("mat-field", kitElements);
        var ours = Ours.SelectMany(a => a.GetTypes()).Where(t => typeof(ITagHelper).IsAssignableFrom(t))
            .SelectMany(t => t.GetCustomAttributes<HtmlTargetElementAttribute>().Select(a => (t.FullName, a.Tag)))
            .Where(x => kitElements.Contains(x.Tag) || x.Tag.StartsWith("md-", StringComparison.Ordinal) || x.Tag.StartsWith("mat-", StringComparison.Ordinal) && x.Tag is not ("mat-connections" or "mat-app-menu"));
        Assert.Empty(ours);
    }

    [Fact]
    public void The_pages_use_the_kit_and_draw_none_of_its_parts_by_hand()
    {
        var pages = Files("*.cshtml").ToList();
        Assert.NotEmpty(pages);
        Assert.Contains(pages, p => File.ReadAllText(p).Contains("<mat-field", StringComparison.Ordinal));
        Assert.Contains(pages, p => File.ReadAllText(p).Contains("partial name=\"_MatToolbar\"", StringComparison.Ordinal));
        var byHand = pages.Select(p => (Path.GetFileName(p), Match: HandDrawn().Match(File.ReadAllText(p)))).Where(x => x.Match.Success).Select(x => $"{x.Item1}: {x.Match.Value}");
        Assert.Empty(byHand);
    }

    [Fact]
    public void No_partial_of_ours_has_the_name_of_a_partial_of_the_kit_or_of_the_old_copies()
    {
        string[] names = ["_MatToolbar", "_MatPager", "_MatEmpty", "_MatFormSummary", "_DriveToolbar", "_DriveToolbarTop", "_DrivePager", "_DriveEmpty", "_DriveFormSummary"];
        Assert.DoesNotContain(Files("*.cshtml").Select(Path.GetFileNameWithoutExtension), n => names.Contains(n));
    }

    [Fact]
    public void No_file_of_the_toolkit_is_copied_into_a_web_root()
    {
        var copies = Files("*.*").Where(f => f.Contains($"{Path.DirectorySeparatorChar}wwwroot{Path.DirectorySeparatorChar}") && Path.GetFileName(f).StartsWith("matui", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(copies);
        foreach (var layout in new[] { "_Layout.cshtml", "_LayoutAuth.cshtml" })
        {
            var text = File.ReadAllText(Path.Combine(Root(), "src", "MatDrive", "Pages", "Shared", layout));
            Assert.Contains("UiAssets.Stylesheets", text);
            Assert.Contains("UiAssets.Script", text);
            Assert.DoesNotContain("~/matui/", text);
        }
    }

    [Fact]
    public void The_service_worker_keeps_the_files_of_the_kit_the_pages_link()
    {
        var sw = File.ReadAllText(Path.Combine(Root(), "src", "MatDrive", "wwwroot", "sw.js"));
        foreach (var file in UiAssets.Stylesheets.Append(UiAssets.Script).Append(UiAssets.BootScript))
        {
            Assert.Contains($"'{file}'", sw);
        }

        Assert.DoesNotContain("'/matui/", sw);
        var offline = File.ReadAllText(Path.Combine(Root(), "src", "MatDrive", "wwwroot", "offline.html"));
        Assert.DoesNotContain("/matui/", offline);
    }

    /// <summary>The markup the kit draws (the old helpers' elements, a pager, an empty state, a tab bar, a table's wrapper, a form field, a form's summary).</summary>
    [GeneratedRegex("""<md-[a-z]+|class="(mat-pager|mat-empty|mat-tabs|mat-table-wrap|mat-field)[ "]|data-validation-summary""")]
    private static partial Regex HandDrawn();
}
