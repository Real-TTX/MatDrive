using MatDrive.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services.Files;

/// <summary>What the housekeeping of the drives removed, what it put right, and how many files have no content (<see cref="NodeRepair"/>).</summary>
public sealed record DriveCleanUp(int Items, int Versions, int Uploads, int Repaired = 0, int WithoutContent = 0);

/// <summary>The numbers of MatDrive in its host (the platform tiles, the page System, the usage a host reports). Only how many and how large, never what is in a file.</summary>
public sealed record DriveNumbers(int SharedDrives, int Files, int Folders, long UsedBytes, int SharedItems, int Links, int Locations, int UploadsLast7Days, int InTrash,
    DateTime? LastActivityUtc);

/// <summary>What one person keeps in MatDrive (a host's usage of an account): their files (trash included), the bytes of every version, the last change.</summary>
public sealed record PersonUsage(long Files, long Bytes, DateTime? LastChange);

/// <summary>
/// The housekeeping of the drives and their numbers (the standalone MatDrive runs it every 6 hours, MatCloud with its hourly housekeeping): half-made nodes of the time
/// before module 1.10.1 are put right (<see cref="NodeRepair"/>, first: what follows goes by the paths and the current versions), items that lie in the trash
/// longer than its days go for good (with their bytes), versions older than the days of the settings go (never the current one, never one marked to keep; 0 days =
/// keep all), broken uploads go, tombstones of the feed older than 90 days go (AppChanges), the used space of every drive is counted again.
/// </summary>
public static class DriveHousekeeping
{
    public static async Task<DriveCleanUp> CleanUpAsync(MatDriveDb db, BlobStore store, CancellationToken ct = default)
    {
        var paths = await NodeRepair.PathsAsync(db, ct);
        var (contents, withoutContent) = await NodeRepair.ContentsAsync(db, store, ct);
        var now = DateTime.UtcNow;
        var settings = await DriveSettings.LoadAsync(db, ct);
        var trashLimit = now.AddDays(-Math.Max(1, settings.TrashDays));
        var expired = await db.Nodes.Where(n => n.TrashedDate != null && n.TrashedDate < trashLimit).ToListAsync(ct);
        var items = 0;
        foreach (var node in expired.OrderBy(n => n.Path.Length))
        {
            if (!await db.Nodes.AnyAsync(n => n.Id == node.Id, ct))
            {
                continue; // gone with a folder above it
            }

            foreach (var blob in await NodeService.RemoveSubtreeAsync(db, node, ct))
            {
                store.Delete(blob);
            }

            items++;
        }

        var versions = 0;
        if (settings.VersionDays > 0)
        {
            var limit = now.AddDays(-settings.VersionDays);
            var old = await db.NodeVersions
                .Where(v => !v.KeepForever && v.CreateDate < limit && db.Nodes.IgnoreQueryFilters().Any(n => n.Id == v.NodeId && n.CurrentVersionId != v.Id))
                .Select(v => new { v.Id, v.BlobId }).ToListAsync(ct);
            foreach (var v in old)
            {
                await db.NodeVersions.Where(x => x.Id == v.Id).ExecuteDeleteAsync(ct);
                store.Delete(v.BlobId);
                versions++;
            }
        }

        var uploads = await db.UploadSessions.Where(u => u.ExpiresDate < now).ExecuteDeleteAsync(ct);
        uploads += store.CleanTemp();
        await AppChanges.PurgeTombstonesAsync(db, now, ct);
        await DriveService.RecountAsync(db, ct);
        return new DriveCleanUp(items, versions, uploads, paths + contents, withoutContent);
    }

    /// <summary>The numbers of the whole installation.</summary>
    public static async Task<DriveNumbers> NumbersAsync(MatDriveDb db, CancellationToken ct = default)
    {
        var weekAgo = DateTime.UtcNow.AddDays(-7);
        return new DriveNumbers(
            SharedDrives: await db.Drives.CountAsync(d => d.Kind == DriveKind.Shared, ct),
            Files: await db.Nodes.CountAsync(n => n.Kind == NodeKind.File && !n.InTrash, ct),
            Folders: await db.Nodes.CountAsync(n => n.Kind == NodeKind.Folder && !n.InTrash, ct),
            UsedBytes: await db.Drives.SumAsync(d => d.UsedBytes, ct),
            SharedItems: await db.NodeShares.Select(s => s.NodeId).Distinct().CountAsync(ct),
            Links: await db.ShareLinks.CountAsync(l => l.ExpiresDate == null || l.ExpiresDate > DateTime.UtcNow, ct),
            Locations: await db.StorageLocations.CountAsync(l => l.IsActive, ct),
            UploadsLast7Days: await db.Activities.CountAsync(a => a.Action == "upload" && a.OccurredDate >= weekAgo, ct),
            InTrash: await db.Nodes.CountAsync(n => n.TrashedDate != null, ct),
            LastActivityUtc: await db.Activities.MaxAsync(a => (DateTime?)a.OccurredDate, ct));
    }

    /// <summary>What one person keeps: the files of their personal drive and the files they own in shared drives (trash included), the bytes of every version, the last change.</summary>
    public static Task<PersonUsage> UsageOfAsync(MatDriveDb db, long personId, CancellationToken ct = default)
        => UsageAsync(db, db.Nodes.IgnoreQueryFilters().Where(n => n.OwnerId == personId), ct);

    /// <summary>What every person keeps together.</summary>
    public static Task<PersonUsage> TotalUsageAsync(MatDriveDb db, CancellationToken ct = default)
        => UsageAsync(db, db.Nodes.IgnoreQueryFilters(), ct);

    private static async Task<PersonUsage> UsageAsync(MatDriveDb db, IQueryable<Node> nodes, CancellationToken ct)
    {
        var files = await nodes.LongCountAsync(n => n.UpdateState != SoftEntity.Deleted && n.Kind == NodeKind.File, ct);
        var bytes = await db.NodeVersions.Where(v => nodes.Any(n => n.Id == v.NodeId && n.UpdateState != SoftEntity.Deleted)).SumAsync(v => (long?)v.Size, ct) ?? 0;
        var last = await nodes.MaxAsync(n => (DateTime?)n.UpdateDate, ct);
        return new PersonUsage(files, bytes, last);
    }
}
