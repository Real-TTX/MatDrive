using MatDrive.Data;
using MatDrive.Pages.Drive.Item;
using MatDrive.Services.Files;
using Microsoft.AspNetCore.Mvc;

namespace MatDrive.Pages.Drive;

/// <summary>
/// A file as a page of its own (<c>/drive/view/42</c>): where the links of a Markdown file lead. The explorer shows the same in its preview; this page has an address, so a
/// link can be opened in a new tab and sent to somebody who may see the file.
/// </summary>
public sealed class ViewModel(MatDriveDb db, BlobStore store, Hosting.IFileOpeners openers) : ItemPageModel(db)
{
    /// <summary>A Markdown file as its text instead of the page.</summary>
    [BindProperty(SupportsGet = true)] public bool Source { get; set; }

    public string Preview { get; private set; } = "none";

    /// <summary>The page of a Markdown file; null for other files, for its source, and when it cannot be shown as one.</summary>
    public string? Html { get; private set; }

    /// <summary>The text of a text file.</summary>
    public string? Text { get; private set; }

    /// <summary>The app of the host that opens the file too (MatCloud: a note in MatNote), or null.</summary>
    public Hosting.FileOpener? Opener { get; private set; }

    public string ContentUrl => Where.At($"/files/{Id}/content");

    public async Task<IActionResult> OnGetAsync(long id)
    {
        if (!await LoadAsync(id) || IsFolder || Node.InTrash)
        {
            return NotFound();
        }

        Preview = FileTypes.PreviewOf(Node.Name, Node.Size);
        if (Preview is "markdown" or "text")
        {
            var read = await FileService.ReadTextAsync(Db, store, Actor.Of(UserId), id, HttpContext.RequestAborted);
            Text = read.Ok ? read.Value.Text : null;
            if (Preview == "markdown" && !Source && Text is not null)
            {
                Html = await MarkdownView.RenderAsync(Db, Actor.Of(UserId), Node, Text, MarkdownAddresses.Drive(Where), HttpContext.RequestAborted);
            }
        }

        Opener = (await openers.ForAsync(Node.Name, HttpContext.RequestAborted)).FirstOrDefault();
        ViewData["Width"] = "wide";
        return Page();
    }
}
