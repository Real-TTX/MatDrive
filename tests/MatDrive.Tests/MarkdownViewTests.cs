using System.Text;
using System.Xml.Linq;
using MatDrive.Data;
using MatDrive.Services;
using MatDrive.Services.Files;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Tests;

/// <summary>A Markdown file as a page (<see cref="MarkdownView"/>): nothing of the file runs or is loaded from elsewhere, and its links open what the reader may open.</summary>
public sealed class MarkdownViewTests
{
    private static readonly MarkdownAddresses Addresses = new(t => (t.IsFolder ? "/folder/" : "/view/") + t.Id, t => "/content/" + t.Id);

    /// <summary>Everything a page may be made of: the elements, and their attributes.</summary>
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["h1"] = ["id"], ["h2"] = ["id"], ["h3"] = ["id"], ["h4"] = ["id"], ["h5"] = ["id"], ["h6"] = ["id"],
        ["p"] = [], ["br"] = [], ["hr"] = [], ["blockquote"] = [], ["ul"] = ["class"], ["ol"] = ["start", "class"], ["li"] = ["class"], ["pre"] = [], ["code"] = ["class"],
        ["strong"] = [], ["em"] = [], ["del"] = [], ["table"] = [], ["thead"] = [], ["tbody"] = [], ["tr"] = [], ["th"] = ["class"], ["td"] = ["class"],
        ["a"] = ["href", "title", "target", "rel", "data-md-open"], ["img"] = ["src", "alt", "title", "loading"], ["input"] = ["type", "disabled", "checked"],
    };

    /// <summary>The page as a tree, checked: only these elements and attributes, only these addresses.</summary>
    private static XElement Check(string html)
    {
        var page = XElement.Parse("<page>" + html + "</page>", LoadOptions.PreserveWhitespace);
        foreach (var element in page.Descendants())
        {
            Assert.True(Allowed.TryGetValue(element.Name.LocalName, out var attributes), $"<{element.Name.LocalName}> in {html}");
            foreach (var attribute in element.Attributes())
            {
                Assert.Contains(attribute.Name.LocalName, attributes!);
            }
        }

        Assert.All(page.Descendants("a"), a => Assert.Matches("^(https?://|mailto:|/view/\\d|/folder/\\d|#md-doc-)", a.Attribute("href")!.Value));
        Assert.All(page.Descendants("img"), i => Assert.Matches("^/content/\\d+$", i.Attribute("src")!.Value)); // never from elsewhere
        Assert.All(page.Descendants().Attributes("id"), id => Assert.StartsWith("md-doc-", id.Value, StringComparison.Ordinal));
        Assert.All(page.Descendants("a").Where(a => a.Attribute("href")!.Value.StartsWith("http", StringComparison.Ordinal)),
            a => Assert.Equal("noopener noreferrer nofollow", a.Attribute("rel")!.Value));
        return page;
    }

    /// <summary>Without a relative link the Drive is not asked.</summary>
    private static async Task<string> RenderAsync(string markdown)
        => (await MarkdownView.RenderAsync(null!, Actor.Of(1), new Node { Id = 5, DriveId = 1, Path = "/5/", Name = "a.md" }, markdown, Addresses))!;

    [Fact]
    public async Task Headings_lists_tables_code_and_tasks()
    {
        var html = await RenderAsync("""
            ---
            tags: [x]
            ---
            # Größe & Form
            Text with **bold**, *italic*, ~~gone~~ and `code`.

            - [x] done
            - [ ] open

            | Name | Size |
            |:-----|-----:|
            | a    | 1    |

            ```js
            alert("<b>");
            ```

            [down](#größe--form) https://example.com <me@example.com>
            """);
        var page = Check(html);
        Assert.Equal("Größe & Form", page.Element("h1")!.Value);
        Assert.DoesNotContain("tags", html);
        Assert.Equal(["strong", "em", "del", "code"], page.Element("p")!.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(2, page.Descendants("input").Count(i => i.Attribute("disabled") is not null));
        Assert.Equal("md-doc-right", page.Descendants("td").Last().Attribute("class")!.Value);
        Assert.Contains("alert(\"<b>\");", page.Element("pre")!.Value);
        Assert.Equal("#" + Uri.EscapeDataString(page.Element("h1")!.Attribute("id")!.Value), "#" + page.Descendants("a").First().Attribute("href")!.Value[1..]);
        Assert.Equal(3, page.Descendants("a").Count());
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("a <b onclick=\"x()\">b</b> <iframe src='https://evil.example'></iframe>")]
    [InlineData("<svg/onload=alert(1)>\n\n<style>*{display:none}</style>\n\n<form action=/x><input name=q></form>")]
    [InlineData("[a](javascript:alert(1)) [b](JaVaScRiPt:alert(1)) [c](java&#115;cript:alert(1)) [d](<java\tscript:alert(1)>)")]
    [InlineData("[a](data:text/html;base64,PHNjcmlwdD4=) [b](vbscript:x) [c](file:///etc/passwd) [d](//evil.example/x) [e](/admin/users)")]
    [InlineData("<javascript:alert(1)> <data:text/html,x>")]
    [InlineData("![track](https://evil.example/pixel.png) ![](http://evil.example/p) ![x](data:image/png;base64,AA==) ![y](//evil.example/p.png)")]
    [InlineData("[![badge](https://evil.example/b.svg)](https://example.com)")]
    [InlineData("[a]: javascript:alert(1)\n\n[a] ![a]")]
    [InlineData("[x](https://example.com \"a\\\" onmouseover=\\\"alert(1)\") ![a\" onerror=\"x](https://e.example/i.png)")]
    [InlineData("# a {#x onclick=alert(1)}\n\ntext {.x style=\"color:red\"}")]
    [InlineData("```\" onclick=\"x\nfoo\n```")]
    [InlineData("# md-shell\n\n# token\n\n[^1]\n\n[^1]: #note")]
    public async Task Nothing_of_a_file_runs_or_is_loaded_from_elsewhere(string markdown)
    {
        var html = await RenderAsync(markdown);
        Check(html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_picture_on_another_server_is_a_link_to_it()
    {
        var page = Check(await RenderAsync("![the cat](https://elsewhere.example/cat.png)"));
        Assert.Equal(("the cat", "https://elsewhere.example/cat.png"), (page.Descendants("a").Single().Value, page.Descendants("a").Single().Attribute("href")!.Value));
    }

    [Fact]
    public async Task Text_nested_without_end_is_shown_as_text()
        => Assert.Null(await MarkdownView.RenderAsync(null!, Actor.Of(1), new Node { Path = "/5/" }, string.Concat(Enumerable.Repeat("> ", 20_000)) + "x", Addresses));

    /// <summary>Pieces put together by chance (always the same ones): whatever comes out, the page is made of what is allowed.</summary>
    [Fact]
    public async Task Whatever_is_in_a_file_the_page_is_made_of_what_is_allowed()
    {
        var random = new Random(7);
        string[] pieces = ["<script>", "</script>", "<a href=\"javascript:x\">", "<", ">", "\"", "'", "&", "&#x6A;", "`", "```\n", "\n", "\n\n", "    ", "\t", "[", "]", "(", ")", "![", "](", "javascript:", "https://e.example/", "data:",
            "//", "#", "# ", "- ", "1. ", "> ", "| ", "|-|\n", "*", "**", "_", "~~", "\\", "{onclick=x}", "{#id}", "[x] ", "---\n", ":", "onerror=", "<!--", "-->", "<![CDATA[", "ä", "🙂", "a b", "<https://e.example>", "<x@y.z>", "www.e.example"];
        for (var i = 0; i < 3000; i++)
        {
            // (relative links would ask the Drive: there are no letters in the pieces that make one)
            var text = string.Concat(Enumerable.Range(0, random.Next(2, 25)).Select(_ => pieces[random.Next(pieces.Length)]));
            if (MarkdownView.HasRelativeLinks(text))
            {
                continue;
            }

            Check(await RenderAsync(text));
        }
    }

    [Theory]
    [InlineData("../A%20b/Tone.md#part", "../A%20b/Tone.md")]
    [InlineData("a\\b.md", "a/b.md")]
    [InlineData("#part", null)]
    [InlineData("/abs.md", null)]
    [InlineData("//host/x", null)]
    [InlineData("https://x/y", null)]
    [InlineData("a.md?x=1", null)]
    [InlineData("", null)]
    public void Only_a_relative_path_is_looked_up(string url, string? path) => Assert.Equal(path, MarkdownView.RelativePath(url));

    [DbFact]
    public async Task Links_open_what_the_reader_may_open_and_say_nothing_about_the_rest()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.AddUserAsync("Ada");
        var ben = await t.AddUserAsync("Ben");
        var drive = await DriveService.MyDriveAsync(t.Db, ada.Id);
        using var temp = new TempFolder();
        var store = new BlobStore(new MatDrive.Hosting.DriveOptions { FilesDirectory = temp.Root });
        async Task<Node> AddAsync(string path, string text)
        {
            var up = await FileService.UploadAsync(t.Db, store, Actor.Of(ada.Id), drive.Id, null, path, new MemoryStream(Encoding.UTF8.GetBytes(text)));
            Assert.True(up.Ok, up.Error);
            return await t.Db.Nodes.AsNoTracking().FirstAsync(n => n.Id == up.Value!.Id);
        }

        var tone = await AddAsync("Prompts/Building blocks/Tön & (1).md", "x");
        var cat = await AddAsync("Prompts/cat.png", "png");
        var vector = await AddAsync("Prompts/x.svg", "<svg/>");
        var secret = await AddAsync("Private/Secret.md", "x");
        var trashed = await AddAsync("Prompts/Old.md", "x");
        await NodeService.TrashAsync(t.Db, Actor.Of(ada.Id), [trashed.Id]);
        var main = await AddAsync("Prompts/Main.md", "x");
        var prompts = main.ParentId!.Value;
        const string text = """
            [tone](Building%20blocks/T%C3%B6n%20%26%20%281%29.md#part) [case](./building%20blocks/T%C3%B6n%20%26%20%281%29) [folder](Building%20blocks/) [up](../Prompts/cat.png)
            ![cat](cat.png "A cat") ![vector](x.svg) [secret](../Private/Secret.md) [none](Nowhere.md) [old](Old.md) [out](../../../x.md) [inside](cat.png/x.md)
            """;

        var page = Check((await MarkdownView.RenderAsync(t.Db, Actor.Of(ada.Id), main, text, Addresses))!);
        var links = page.Descendants("a").ToDictionary(a => a.Value, a => a.Attribute("href")!.Value);
        Assert.Equal(new Dictionary<string, string>
        {
            ["tone"] = $"/view/{tone.Id}#md-doc-part",
            ["case"] = $"/view/{tone.Id}",
            ["folder"] = $"/folder/{tone.ParentId}",
            ["up"] = $"/view/{cat.Id}",
            ["vector"] = $"/view/{vector.Id}", // a picture that could run script is not shown inside the page
            ["secret"] = $"/view/{secret.Id}",
        }, links);
        Assert.Equal($"/content/{cat.Id}", page.Descendants("img").Single().Attribute("src")!.Value);
        Assert.Contains("none", page.Value);

        // somebody the folder is shared with: what lies outside it is as if it did not exist
        Assert.True((await ShareService.AddAsync(t.Db, Actor.Of(ada.Id), prompts, ben.Id, AccessRole.Viewer)).Ok);
        foreach (var reader in new[] { Actor.Of(ben.Id), Actor.ViaLink(null, prompts, AccessRole.Viewer) })
        {
            var seen = Check((await MarkdownView.RenderAsync(t.Db, reader, main, text, Addresses))!);
            Assert.Equal(["tone", "case", "folder", "up", "vector"], seen.Descendants("a").Select(a => a.Value));
            Assert.Contains("secret", seen.Value);
            Assert.DoesNotContain(secret.Id.ToString(), seen.ToString());
        }

        // a link to the file alone shows the file alone
        var alone = Check((await MarkdownView.RenderAsync(t.Db, Actor.ViaLink(null, main.Id, AccessRole.Viewer), main, text, Addresses))!);
        Assert.Empty(alone.Descendants("a"));
        Assert.Empty(alone.Descendants("img"));
    }

    [Fact]
    public void A_small_Markdown_file_is_a_page_and_a_storage_location_shows_its_text()
    {
        Assert.Equal("markdown", FileTypes.PreviewOf("Read me.MD", 10));
        Assert.Equal("text", FileTypes.PreviewOf("a.md", MarkdownView.MaxSize + 1));
        Assert.Equal("text", FileTypes.PreviewOf("a.txt", 10));
        Assert.Equal("text", FileTypes.PlainPreviewOf("a.md", 10));
        Assert.Equal("image", FileTypes.PlainPreviewOf("a.png", 10));
    }
}
