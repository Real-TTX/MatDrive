using MatDrive.Data;
using MatDrive.Services.Files;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services.Import;

/// <summary>A file or folder of the store that moves in. <see cref="Path"/> is the chain of ids from the top (<c>/12/40/41/</c>), with the ids kept.</summary>
public sealed record ImportNode(long Id, long? ParentId, NodeKind Kind, string Name, string Path, long Size, string? ContentType, long? CurrentVersionId,
    DateTime CreateDate, DateTime ModifiedDate, DateTime? TrashedDate, bool InTrash);

/// <summary>One version: its id (the ETag the apps keep), number, bytes and who saved it (<see cref="Device"/> null or "Web" = the browser).</summary>
/// <param name="BlobPath">Where its bytes lie in the same volume (they are linked, not copied).</param>
public sealed record ImportVersion(long Id, long NodeId, int Number, string Sha256, long Size, string? ContentType, string? Device, string? App, DateTime CreateDate,
    string BlobPath);

public sealed record ImportStar(long NodeId);

public sealed record ImportVisit(long NodeId, DateTime VisitDate, string? App);

/// <summary>The drive of one person of the store: everything of it except what was deleted for good.</summary>
public sealed record ImportDrive(DrivePerson Person, long? QuotaBytes, IReadOnlyList<ImportNode> Nodes, IReadOnlyList<ImportVersion> Versions,
    IReadOnlyList<ImportStar> Stars, IReadOnlyList<ImportVisit> Visits);

public sealed record ImportCounts(int Nodes, int Versions, int Linked, int Copied, int Missing);

/// <summary>
/// Moves the drive of a person of another store into MatDrive (docs/CLOUD-MODULE.md section 5: MatCloud's old Drive), once per source and person: the files
/// and folders keep their ids, the versions keep theirs (so an app keeps its open documents and their ETags), the bytes are hard links into MatDrive's store
/// (no byte copied), stars and "recent" come along, the used space is counted. It knows no table of the store: the host's adapter reads them and hands the
/// rows over. The ids come from the store, so <see cref="ReserveIdsAsync"/> moves MatDrive's sequences past the store's highest ids before the first import.
/// </summary>
public static class DriveImportService
{
    /// <summary>Whether the drive of the person moved in from <paramref name="source"/> already.</summary>
    public static Task<bool> DoneAsync(MatDriveDb db, string source, long personId, CancellationToken ct = default)
        => db.Imports.AnyAsync(i => i.Source == source && i.PersonId == personId, ct);

    /// <summary>Moves the identities of nodes and versions past these ids, so that nothing MatDrive makes meets an id of the store (never backwards).</summary>
    public static async Task ReserveIdsAsync(MatDriveDb db, long maxNodeId, long maxVersionId, CancellationToken ct = default)
    {
        // the tables are named here, the highest ids are parameters
        if (maxNodeId > 0)
        {
            await db.Database.ExecuteSqlAsync(
                $"SELECT setval(pg_get_serial_sequence('matdrive.\"Node\"', 'Id'), GREATEST({maxNodeId}, (SELECT COALESCE(MAX(\"Id\"), 1) FROM matdrive.\"Node\")), true)", ct);
        }

        if (maxVersionId > 0)
        {
            await db.Database.ExecuteSqlAsync(
                $"SELECT setval(pg_get_serial_sequence('matdrive.\"NodeVersion\"', 'Id'), GREATEST({maxVersionId}, (SELECT COALESCE(MAX(\"Id\"), 1) FROM matdrive.\"NodeVersion\")), true)", ct);
        }
    }

    /// <summary>Moves one drive in, in one transaction; nothing happens when it moved in before.</summary>
    public static async Task<ImportCounts?> ImportAsync(MatDriveDb db, BlobStore store, string source, ImportDrive drive, CancellationToken ct = default)
    {
        var person = drive.Person;
        if (await DoneAsync(db, source, person.Id, ct))
        {
            return null;
        }

        await PeopleService.EnsureAsync(db, person, ct: ct);
        var linkedFiles = new List<Guid>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (drive.QuotaBytes is { } quota)
            {
                await db.People.Where(p => p.Id == person.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.QuotaBytes, quota), ct);
            }

            var target = await DriveService.MyDriveAsync(db, person.Id, ct);
            var nodeIds = drive.Nodes.Select(n => n.Id).ToHashSet();
            foreach (var n in drive.Nodes.OrderBy(n => n.Path.Length).ThenBy(n => n.Id))
            {
                db.Nodes.Add(new Node
                {
                    Id = n.Id,
                    DriveId = target.Id,
                    ParentId = n.ParentId is { } p && nodeIds.Contains(p) ? p : null,
                    Kind = n.Kind,
                    Name = n.Name,
                    Path = n.Path,
                    Size = n.Kind == NodeKind.File ? n.Size : 0,
                    MimeType = n.ContentType ?? (n.Kind == NodeKind.File ? FileTypes.MimeOf(n.Name) : null),
                    OwnerId = person.Id,
                    ModifiedDate = n.ModifiedDate,
                    ModifiedById = person.Id,
                    TrashedDate = n.TrashedDate,
                    TrashedById = n.TrashedDate is null ? null : person.Id,
                    InTrash = n.InTrash,
                    CreateDate = n.CreateDate,
                    CreateUserId = person.Id,
                });
            }

            await db.SaveChangesAsync(ct);

            int linked = 0, copied = 0, missing = 0;
            var versions = new List<NodeVersion>();
            foreach (var v in drive.Versions.Where(v => nodeIds.Contains(v.NodeId)).OrderBy(v => v.NodeId).ThenBy(v => v.Number))
            {
                Guid blob;
                if (File.Exists(v.BlobPath))
                {
                    var (id, wasLinked) = store.Link(v.BlobPath);
                    blob = id;
                    linkedFiles.Add(id);
                    if (wasLinked)
                    {
                        linked++;
                    }
                    else
                    {
                        copied++;
                    }
                }
                else
                {
                    blob = Guid.NewGuid();
                    missing++;
                }

                var web = string.IsNullOrEmpty(v.Device) || v.Device == "Web";
                versions.Add(new NodeVersion
                {
                    Id = v.Id,
                    NodeId = v.NodeId,
                    Number = v.Number,
                    BlobId = blob,
                    Size = v.Size,
                    Sha256 = v.Sha256,
                    MimeType = v.ContentType,
                    Source = web && v.App is null ? "upload" : AppItems.Source,
                    Device = web ? null : v.Device,
                    App = v.App,
                    CreateDate = v.CreateDate,
                    CreateUserId = person.Id,
                });
            }

            db.NodeVersions.AddRange(versions);
            await db.SaveChangesAsync(ct);

            // the current version of each file, and the first characters of a text file (the search looks into them)
            var byId = versions.ToDictionary(v => v.Id);
            foreach (var n in drive.Nodes.Where(n => n.Kind == NodeKind.File && n.CurrentVersionId is { } cv && byId.ContainsKey(cv)))
            {
                var version = byId[n.CurrentVersionId!.Value];
                var text = FileTypes.IsIndexable(n.Name, version.Size) && store.Exists(version.BlobId) ? await FileService.ReadTextStartAsync(store, version.BlobId, 20000, ct) : null;
                await db.Nodes.Where(x => x.Id == n.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrentVersionId, version.Id).SetProperty(x => x.TextContent, text), ct);
            }

            foreach (var star in drive.Stars.Where(s => nodeIds.Contains(s.NodeId)).DistinctBy(s => s.NodeId))
            {
                db.NodeStars.Add(new NodeStar { NodeId = star.NodeId, UserId = person.Id });
            }

            foreach (var visit in drive.Visits.Where(v => nodeIds.Contains(v.NodeId)).DistinctBy(v => v.NodeId))
            {
                db.NodeVisits.Add(new NodeVisit { NodeId = visit.NodeId, UserId = person.Id, VisitDate = visit.VisitDate, App = visit.App });
            }

            var counts = new ImportCounts(drive.Nodes.Count, versions.Count, linked, copied, missing);
            db.Imports.Add(new DriveImport
            {
                Source = source,
                PersonId = person.Id,
                ImportDate = DateTime.UtcNow,
                Nodes = counts.Nodes,
                Versions = counts.Versions,
                Linked = linked,
                Copied = copied,
                Missing = missing,
            });
            await db.SaveChangesAsync(ct);
            await db.Drives.Where(d => d.Id == target.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.UsedBytes, d => db.NodeVersions.Where(v => db.Nodes.Any(n => n.Id == v.NodeId && n.DriveId == d.Id)).Sum(v => (long?)v.Size) ?? 0), ct);
            await tx.CommitAsync(ct);
            return counts;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            foreach (var blob in linkedFiles)
            {
                store.Delete(blob);
            }

            throw;
        }
    }
}
