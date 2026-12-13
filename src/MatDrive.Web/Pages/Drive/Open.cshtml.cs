using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services.Files;
using Microsoft.AspNetCore.Mvc;

namespace MatDrive.Pages.Drive;

/// <summary>
/// Opens a file in an app of the host (<see cref="IFileOpeners"/>: MatCloud's office module for a Word file …): <c>/drive/open/{id}?with=&lt;opener&gt;</c> goes there,
/// with an address the host makes fresh for this person and this file. A file the person may not see, or one no app opens, answers 404 / its item page.
/// </summary>
public sealed class OpenModel(MatDriveDb db, IFileOpeners openers) : AppPageModel
{
    public async Task<IActionResult> OnGetAsync(long id, string? with)
    {
        if (await DriveAccess.FindAsync(db, Actor.Of(UserId), id, ct: HttpContext.RequestAborted) is not { Node.Kind: NodeKind.File } found)
        {
            return NotFound();
        }

        var url = await openers.OpenUrlAsync(found.Node.Id, found.Node.Name, string.IsNullOrWhiteSpace(with) ? null : with, HttpContext.RequestAborted);
        return url is null ? Redirect(At($"/drive/item/{id}")) : LocalRedirect(url);
    }
}
