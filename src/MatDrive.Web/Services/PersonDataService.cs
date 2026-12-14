using MatDrive.Data;
using MatDrive.Services.Files;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services;

/// <summary>
/// MatDrive's part of the data of a person under the GDPR, for every host: the export of what MatDrive keeps about them (Art. 15 and 20) and its erasure (Art. 17).
/// The host adds the account (the standalone MatDrive: <c>AccountDataService</c>; MatCloud: the erasure of an account's data).
/// <para>
/// The export holds the settings MatDrive keeps for the person, the list of the files and folders of "My Drive" (paths, sizes, dates, versions – the files themselves
/// are downloaded as a zip from the drive), the shared drives and the items shared with the person, the shares and links the person made and the activity of the person.
/// </para>
/// <para>
/// The erasure deletes for good: "My Drive" with every file and version (the bytes too), the memberships, shares, stars, visits, uploads and the person. What the
/// person changed in a shared drive stays there, without their name.
/// </para>
/// </summary>
public static class PersonDataService
{
    /// <summary>What MatDrive keeps about the person, as an object for the host's JSON export.</summary>
    public static async Task<object> ExportAsync(MatDriveDb db, long personId, CancellationToken ct = default)
    {
        var person = await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == personId, ct);
        var drive = await DriveService.MyDriveAsync(db, personId, ct);
        var nodes = await db.Nodes.AsNoTracking().Where(n => n.DriveId == drive.Id).OrderBy(n => n.Path).ToListAsync(ct);
        var ids = nodes.Select(n => n.Id).ToList();
        var versions = await db.NodeVersions.AsNoTracking().Where(v => ids.Contains(v.NodeId)).OrderBy(v => v.Number).ToListAsync(ct);
        var names = nodes.ToDictionary(n => n.Id, n => n.Name);
        string PathOf(Node n) => "/" + string.Join('/', DriveAccess.IdsOf(n.Path).Select(id => names.GetValueOrDefault(id, "?")));

        return new
        {
            Settings = person is null ? null : new { person.QuotaBytes, person.MailOnShare, person.View },
            MyDrive = new
            {
                drive.UsedBytes,
                Items = nodes.Select(n => new
                {
                    Path = PathOf(n),
                    Kind = n.Kind,
                    n.Size,
                    n.MimeType,
                    n.CreateDate,
                    n.ModifiedDate,
                    InTrash = n.InTrash ? true : (bool?)null,
                    n.Description,
                    Versions = n.Kind == NodeKind.File ? versions.Where(v => v.NodeId == n.Id).Select(v => new { v.Number, v.Size, v.CreateDate, v.Source, v.KeepForever, v.Sha256 }).ToList() : null,
                }).ToList(),
            },
            SharedDrives = await db.DriveMembers.AsNoTracking().Where(m => m.UserId == personId).Select(m => new { m.Drive!.Name, m.Role, Since = m.CreateDate }).ToListAsync(ct),
            SharedWithYou = await db.NodeShares.AsNoTracking().Where(s => s.UserId == personId).Select(s => new { s.Node!.Name, s.Role, Since = s.CreateDate }).ToListAsync(ct),
            YourShares = await db.NodeShares.AsNoTracking().Where(s => s.CreateUserId == personId).Select(s => new { Item = s.Node!.Name, Person = s.Person!.DisplayName, s.Role, s.CreateDate }).ToListAsync(ct),
            YourLinks = await db.ShareLinks.AsNoTracking().Where(l => l.CreateUserId == personId).Select(l => new { Item = l.Node!.Name, l.Role, l.ExpiresDate, l.Visits, l.Downloads, l.CreateDate }).ToListAsync(ct),
            Activity = await db.Activities.AsNoTracking().Where(a => a.UserId == personId).OrderByDescending(a => a.OccurredDate).Take(5000)
                .Select(a => new { a.OccurredDate, a.Action, a.Target, a.Detail }).ToListAsync(ct),
        };
    }

    /// <summary>Erases what MatDrive keeps about the person for good (see the class); the host deletes its account afterwards.</summary>
    public static async Task EraseAsync(MatDriveDb db, BlobStore store, long personId, CancellationToken ct = default)
    {
        var drives = await db.Drives.IgnoreQueryFilters().Where(d => d.Kind == DriveKind.Personal && d.OwnerId == personId).Select(d => d.Id).ToListAsync(ct);
        var nodeIds = db.Nodes.IgnoreQueryFilters().Where(n => drives.Contains(n.DriveId)).Select(n => n.Id);
        var blobs = await db.NodeVersions.Where(v => nodeIds.Contains(v.NodeId)).Select(v => v.BlobId).ToListAsync(ct);

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // what the person did in shared drives stays, without their name
            await db.Nodes.IgnoreQueryFilters().Where(n => n.ModifiedById == personId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ModifiedById, (long?)null), ct);
            await db.NodeVersions.Where(v => v.CreateUserId == personId).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreateUserId, (long?)null), ct);
            await db.Activities.Where(a => a.UserId == personId).ExecuteDeleteAsync(ct);
            await db.NodeStars.Where(s => s.UserId == personId).ExecuteDeleteAsync(ct);
            await db.NodeVisits.Where(v => v.UserId == personId).ExecuteDeleteAsync(ct);
            await db.UploadSessions.Where(u => u.UserId == personId).ExecuteDeleteAsync(ct);

            // the personal drive with everything in it, then the person (memberships, shares and access to storage locations go with them)
            await db.Nodes.IgnoreQueryFilters().Where(n => drives.Contains(n.DriveId)).ExecuteDeleteAsync(ct);
            await db.Drives.IgnoreQueryFilters().Where(d => drives.Contains(d.Id)).ExecuteDeleteAsync(ct);
            await db.NodeTombstones.Where(t => drives.Contains(t.DriveId)).ExecuteDeleteAsync(ct); // nobody follows a drive that is gone
            await db.People.Where(p => p.Id == personId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
        }

        PeopleService.Forget(personId);
        foreach (var blob in blobs)
        {
            store.Delete(blob);
        }
    }
}
