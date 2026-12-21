using MatDrive.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services.Files;

/// <summary>
/// Puts right what requests left half-made that broke off while a node was added in several writes (until module 1.10.1; since then a node is added in one step,
/// <see cref="MatDriveDb.AsOneStepAsync"/>): nodes with the path "/" (at the start and with the housekeeping) and files without a current version (with the housekeeping).
/// Nothing is ever deleted here.
/// </summary>
public static class NodeRepair
{
    /// <summary>
    /// The path of a node whose second write never came. It is the beginning of every path of every drive, so nothing may take it for the path of a subtree
    /// (<see cref="NodeService.Subtree"/>).
    /// </summary>
    public const string NoPath = "/";

    // Every path anew from the folders; written are only the nodes without a path and what lies below them (a node made in such a folder began its path at itself, and the
    // trash of a folder above did not reach it). One statement, so nobody sees half of it; the trigger tells the feed. The tables are named here.
    private const string PathsSql = """
        WITH RECURSIVE tree AS (
            SELECT n."Id", '/' || n."Id" || '/' AS "Path", n."Path" = '/' AS "Lost", n."TrashedDate" IS NOT NULL AS "InTrash"
            FROM matdrive."Node" n WHERE n."ParentId" IS NULL
            UNION ALL
            SELECT n."Id", t."Path" || n."Id" || '/', t."Lost" OR n."Path" = '/', t."InTrash" OR n."TrashedDate" IS NOT NULL
            FROM matdrive."Node" n JOIN tree t ON n."ParentId" = t."Id")
        UPDATE matdrive."Node" n SET "Path" = t."Path", "InTrash" = n."InTrash" OR t."InTrash", "UpdateDate" = now()
        FROM tree t WHERE n."Id" = t."Id" AND t."Lost" AND n."Path" <> t."Path"
        """;

    /// <summary>Gives the nodes without a path theirs, and everything below them; answers how many changed. Without such a node it is one look into an index.</summary>
    public static async Task<int> PathsAsync(MatDriveDb db, CancellationToken ct = default)
        => await db.Nodes.IgnoreQueryFilters().AnyAsync(n => n.Path == NoPath, ct) ? await db.Database.ExecuteSqlRawAsync(PathsSql, ct) : 0;

    /// <summary>
    /// Gives the files without a current version their newest one whose bytes are there; answers how many got one, and how many have none. Those stay as they are: the
    /// person sees the name of what did not arrive, a new upload of that name fills the file, and a sync client that knows it does not take a clean-up for a delete.
    /// </summary>
    public static async Task<(int Repaired, int WithoutContent)> ContentsAsync(MatDriveDb db, BlobStore store, CancellationToken ct = default)
    {
        var files = await db.Nodes.AsNoTracking().Where(n => n.Kind == NodeKind.File && n.CurrentVersionId == null).Select(n => new { n.Id, n.Name }).ToListAsync(ct);
        var repaired = 0;
        foreach (var file in files)
        {
            var versions = await db.NodeVersions.AsNoTracking().Where(v => v.NodeId == file.Id).OrderByDescending(v => v.Number).ToListAsync(ct);
            if (versions.FirstOrDefault(v => store.Exists(v.BlobId)) is not { } newest)
            {
                continue;
            }

            var text = await FileService.TextStartAsync(store, file.Name, newest.BlobId, newest.Size, ct);
            repaired += await db.Nodes.Where(n => n.Id == file.Id && n.CurrentVersionId == null).ExecuteUpdateAsync(s => s
                .SetProperty(n => n.CurrentVersionId, newest.Id)
                .SetProperty(n => n.Size, newest.Size)
                .SetProperty(n => n.MimeType, newest.MimeType)
                .SetProperty(n => n.TextContent, text)
                .SetProperty(n => n.UpdateDate, DateTime.UtcNow), ct);
        }

        return (repaired, files.Count - repaired);
    }
}
