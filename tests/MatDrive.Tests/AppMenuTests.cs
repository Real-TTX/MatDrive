using System.Text.Json;
using MatDrive.Services;

namespace MatDrive.Tests;

/// <summary>
/// The menus of MatDrive in a shell's bar (MatDesign docs/PLATFORM.md "The menus of the window in front"): the JSON of the template cannot close it, the commands are
/// in the characters a command may have and match the entries of "New" that the layout marks with <c>data-app-command</c>.
/// </summary>
public sealed class AppMenuTests
{
    private static string Layout() => Read("MatDrive", "_Layout.cshtml");

    /// <summary>The menu "New" is the product's (MatDrive.Web), drawn into the layout of the host.</summary>
    private static string ProductShell() => Read("MatDrive.Web", "_MatDriveShell.cshtml");

    private static string Read(string project, string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatDrive.slnx")))
        {
            dir = dir.Parent;
        }

        return File.ReadAllText(Path.Combine(dir!.FullName, "src", project, "Pages", "Shared", file));
    }

    [Fact]
    public void A_name_can_never_close_the_template()
    {
        var json = AppMenus.ToJson([new AppMenu("Go", [new AppMenuItem("</template><script>alert(1)</script> & co", "/drive/shared-drive/7")])]);
        Assert.DoesNotContain("<", json, StringComparison.Ordinal);
        Assert.DoesNotContain("&", json, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var item = doc.RootElement.GetProperty("menus")[0].GetProperty("items")[0];
        Assert.Equal("</template><script>alert(1)</script> & co", item.GetProperty("label").GetString());
        Assert.False(item.TryGetProperty("command", out _));
        Assert.False(item.TryGetProperty("separator", out _));
    }

    [Theory]
    [InlineData("docs", "new-office-docs")]
    [InlineData("Sheets", "new-office-sheets")]
    [InlineData("a b\"]", "new-office-a-b--")]
    public void The_command_of_a_document_has_only_the_characters_of_a_command(string kind, string command)
        => Assert.Equal(command, MenuModel.OfficeCommand(kind));

    [Fact]
    public void The_layout_writes_the_menus_and_marks_the_entries_of_New_that_the_commands_click()
    {
        var layout = Layout();
        Assert.Contains("<template data-app-menu>@Html.Raw(AppMenus.ToJson(AppMenus.For(menu, Me.IsAdmin)))</template>", layout, StringComparison.Ordinal);
        Assert.Contains("<partial name=\"_MatDriveShell\" model=\"menu\" />", layout, StringComparison.Ordinal);
        var shell = ProductShell();
        Assert.Contains("data-new=\"folder\" data-app-command=\"new-folder\"", shell, StringComparison.Ordinal);
        Assert.Contains("data-new=\"office:@k.Kind\" data-app-command=\"@MenuModel.OfficeCommand(k.Kind)\"", shell, StringComparison.Ordinal);
    }
}
