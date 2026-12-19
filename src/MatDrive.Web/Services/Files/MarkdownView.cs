using System.Globalization;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MatDrive.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services.Files;

/// <summary>What a relative link of a Markdown file leads to: the item, as far as the viewer needs it.</summary>
public sealed record MarkdownTarget(long Id, string Name, bool IsFolder);

/// <summary>Where the page that shows a Markdown file has its addresses (the Drive, or a shared link).</summary>
/// <param name="Open">The page of an item (a file or a folder).</param>
/// <param name="Content">The bytes of a file (a picture in the text).</param>
public sealed record MarkdownAddresses(Func<MarkdownTarget, string> Open, Func<MarkdownTarget, string> Content)
{
    /// <summary>In the Drive of the person.</summary>
    public static MarkdownAddresses Drive(DriveOptions where)
        => new(t => where.At(t.IsFolder ? $"/drive/folder/{t.Id}" : $"/drive/view/{t.Id}"), t => where.At($"/files/{t.Id}/content"));

    /// <summary>Behind a shared link (<c>/l/…</c>).</summary>
    public static MarkdownAddresses Link(string link) => new(t => $"{link}?f={t.Id}", t => $"{link}/files/{t.Id}/content");
}

/// <summary>
/// A Markdown file (<c>.md</c>) as a page: headings, lists, tables, code, task lists. Its relative links (<c>../Prompts/Tone.md</c>, as MatNote, VS Code or Obsidian write
/// them) open the file they name on the Drive, pictures of the Drive are shown. The text is somebody's, so nothing of it is trusted: HTML in it is shown as text, only
/// web and mail addresses become links, and nothing is ever loaded from elsewhere – a picture on another server is a link to it, or opening a file would tell that server
/// who reads it. A relative link leads only to what the reader may open; to everything else it is plain text, so it tells nobody what exists.
/// </summary>
public static class MarkdownView
{
    /// <summary>A larger text is shown as it is.</summary>
    public const long MaxSize = 1024 * 1024;

    /// <summary>At most this many different relative links of a file are looked up.</summary>
    private const int MaxTargets = 500;

    /// <summary>In front of the ids of the headings, so a text cannot take the id of something on the page.</summary>
    private const string IdPrefix = "md-doc-";

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UseYamlFrontMatter()
        .UsePipeTables()
        .UseTaskLists()
        .UseAutoLinks()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough)
        .UseAutoIdentifiers(Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions.GitHub)
        .Build();

    public static bool IsMarkdown(string name, long size) => size <= MaxSize && Path.GetExtension(name).ToLowerInvariant() is ".md" or ".markdown";

    /// <summary>
    /// The file <paramref name="node"/> as HTML, its links resolved for <paramref name="actor"/>; null when its text cannot be shown that way (nested without end).
    /// </summary>
    public static async Task<string?> RenderAsync(MatDriveDb db, Actor actor, Node node, string text, MarkdownAddresses addresses, CancellationToken ct = default)
    {
        MarkdownDocument document;
        try
        {
            document = Markdown.Parse(text, Pipeline);
        }
        catch (ArgumentException)
        {
            return null; // Markdig refuses a text that is nested too deeply
        }

        var links = document.Descendants<LinkInline>().ToList();
        var targets = new Dictionary<string, MarkdownTarget?>(StringComparer.Ordinal);
        var walker = new Walker(db, actor, node);
        foreach (var path in links.Select(l => RelativePath(l.Url)).OfType<string>().Distinct(StringComparer.Ordinal).Take(MaxTargets))
        {
            targets[path] = await walker.FindAsync(path, ct);
        }

        foreach (var link in links)
        {
            Rewrite(link, targets, addresses);
        }

        foreach (var auto in document.Descendants<AutolinkInline>().ToList())
        {
            // <https://…> and <a@b.c> stay, <javascript:…> is text
            if (auto.IsEmail || IsWeb(auto.Url))
            {
                if (!auto.IsEmail)
                {
                    Outside(auto.GetAttributes());
                }
            }
            else
            {
                auto.ReplaceBy(new LiteralInline(auto.Url));
            }
        }

        foreach (var heading in document.Descendants<HeadingBlock>())
        {
            if (heading.TryGetAttributes()?.Id is { Length: > 0 } id)
            {
                heading.GetAttributes().Id = IdPrefix + id;
            }
        }

        foreach (var table in document.Descendants<Table>())
        {
            Align(table);
        }

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.Render(document);
        return writer.ToString();
    }

    private static void Rewrite(LinkInline link, Dictionary<string, MarkdownTarget?> targets, MarkdownAddresses addresses)
    {
        link.GetDynamicUrl = null;
        var url = link.Url ?? string.Empty;
        var target = RelativePath(url) is { } path ? targets.GetValueOrDefault(path) : null;
        if (link.IsImage)
        {
            if (target is { IsFolder: false } && FileTypes.PreviewOf(target.Name, 0) == "image" && FileEndpoints.IsSafeInline(FileTypes.MimeOf(target.Name)))
            {
                link.Url = addresses.Content(target);
                link.GetAttributes().AddProperty("loading", "lazy");
                return;
            }

            // a picture somewhere else, or none: a link with its description
            link.IsImage = false;
            if (link.FirstChild is null)
            {
                link.AppendChild(new LiteralInline(url));
            }
        }

        if (target is not null)
        {
            link.Url = addresses.Open(target) + (url.IndexOf('#') is var mark and >= 0 && !target.IsFolder ? "#" + IdPrefix + Uri.EscapeDataString(Uri.UnescapeDataString(url[(mark + 1)..])) : string.Empty);
            if (!target.IsFolder)
            {
                link.GetAttributes().AddProperty("data-md-open", target.Id.ToString(CultureInfo.InvariantCulture)); // the preview goes there without leaving the page
            }
        }
        else if (url.StartsWith('#') && url.Length > 1)
        {
            link.Url = "#" + IdPrefix + Uri.EscapeDataString(Uri.UnescapeDataString(url[1..]));
        }
        else if (IsWeb(url))
        {
            Outside(link.GetAttributes());
        }
        else if (!url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            // nothing the reader can open: its text stays
            var text = new ContainerInline();
            link.ReplaceBy(text);
            while (link.FirstChild is { } child)
            {
                child.Remove();
                text.AppendChild(child);
            }
        }
    }

    private static void Outside(HtmlAttributes attributes)
    {
        attributes.AddPropertyIfNotExist("target", "_blank");
        attributes.AddPropertyIfNotExist("rel", "noopener noreferrer nofollow");
    }

    /// <summary>The columns of a table as classes: Markdig writes a style attribute, which the page's policy does not allow.</summary>
    private static void Align(Table table)
    {
        for (var column = 0; column < table.ColumnDefinitions.Count; column++)
        {
            var name = table.ColumnDefinitions[column].Alignment switch { TableColumnAlign.Center => "md-doc-center", TableColumnAlign.Right => "md-doc-right", _ => null };
            table.ColumnDefinitions[column].Alignment = null;
            if (name is null)
            {
                continue;
            }

            foreach (var row in table.OfType<TableRow>().Where(r => r.Count > column))
            {
                ((TableCell)row[column]).GetAttributes().AddClass(name);
            }
        }
    }

    private static bool IsWeb(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary>Whether the Drive has to be asked to show a text.</summary>
    internal static bool HasRelativeLinks(string text) => Markdown.Parse(text, Pipeline).Descendants<LinkInline>().Any(l => RelativePath(l.Url) is not null);

    /// <summary>The path of a relative link without the place in the file (<c>../Tone.md#examples</c> → <c>../Tone.md</c>); null for every other address.</summary>
    internal static string? RelativePath(string? url)
    {
        var path = (url ?? string.Empty).Trim().Split('#')[0].Replace('\\', '/');
        return path.Length == 0 || path[0] == '/' || path.AsSpan().IndexOfAny(':', '?') >= 0 ? null : path;
    }

    /// <summary>Goes the way of a relative path through the folders of the drive the file lies in.</summary>
    private sealed class Walker(MatDriveDb db, Actor actor, Node from)
    {
        private readonly Dictionary<(long? Parent, string Name), Node?> _known = [];

        public async Task<MarkdownTarget?> FindAsync(string path, CancellationToken ct)
        {
            // the folders the file lies in, from the top: the ids of its path without itself
            var above = DriveAccess.IdsOf(from.Path)[..^1].ToList();
            Node? at = null;
            foreach (var raw in path.Split('/'))
            {
                var name = Uri.UnescapeDataString(raw);
                if (name is "" or ".")
                {
                    continue;
                }

                if (name == "..")
                {
                    if (above.Count == 0)
                    {
                        return null;
                    }

                    above.RemoveAt(above.Count - 1);
                    at = null;
                    continue;
                }

                if (at is { Kind: NodeKind.File } || name.Contains('/'))
                {
                    return null; // nothing is inside a file
                }

                at = await ChildAsync(above.Count == 0 ? null : above[^1], name, ct);
                if (at is null)
                {
                    return null;
                }

                if (at.Kind == NodeKind.Folder)
                {
                    above.Add(at.Id);
                }
            }

            // "..": a folder above; its right is asked like that of every other item
            var id = at?.Id ?? (above.Count > 0 ? above[^1] : null as long?);
            return id is { } found && await DriveAccess.FindAsync(db, actor, found, ct: ct) is { } access
                ? new MarkdownTarget(access.Node.Id, access.Node.Name, access.Node.Kind == NodeKind.Folder)
                : null;
        }

        /// <summary>The item of a name in a folder (null: the top of the drive): exactly, else without case, else a note without its ending (<c>Tone</c> → <c>Tone.md</c>).</summary>
        private async Task<Node?> ChildAsync(long? parent, string name, CancellationToken ct)
        {
            if (_known.TryGetValue((parent, name), out var known))
            {
                return known;
            }

            var lower = name.Normalize().ToLowerInvariant();
            var note = lower + ".md";
            var found = await db.Nodes.AsNoTracking()
                .Where(n => n.DriveId == from.DriveId && n.ParentId == parent && !n.InTrash && (n.Name == name || n.Name.ToLower() == lower || n.Name.ToLower() == note))
                .ToListAsync(ct);
            return _known[(parent, name)] = found.OrderBy(n => n.Name == name ? 0 : n.Name.Length == name.Length ? 1 : 2).FirstOrDefault();
        }
    }
}
