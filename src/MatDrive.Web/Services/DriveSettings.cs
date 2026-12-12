using MatDrive.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services;

/// <summary>The one row of MatDrive's settings (Id 1): read it, and make it the first time (two requests at the same moment both end with the same row).</summary>
public static class DriveSettings
{
    public static async Task<DriveSetting> LoadAsync(MatDriveDb db, CancellationToken ct = default)
    {
        var s = await db.Settings.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (s is not null)
        {
            return s;
        }

        s = new DriveSetting { Id = 1 };
        db.Settings.Add(s);
        try
        {
            await db.SaveChangesAsync(ct);
            return s;
        }
        catch (DbUpdateException)
        {
            db.Entry(s).State = EntityState.Detached;
            return await db.Settings.FirstAsync(x => x.Id == 1, ct);
        }
    }
}
