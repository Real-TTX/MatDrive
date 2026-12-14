using System.Diagnostics;
using System.Globalization;
using MatDrive.Api;
using MatDrive.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services.Files;

/// <summary>
/// The feed of changes of the API for apps (<see cref="AppApi.Changes"/>, <see cref="AppApi.ChangesWait"/>): what changed in the person's own drive ("My Drive", what
/// <see cref="AppItems"/> lists from the top) since a cursor, so a desktop client keeps a folder the same as the drive without listing it again.
/// <para>
/// Every node carries a change number (<see cref="Node.ChangeSeq"/>, the sequence <see cref="MatDriveDb.ChangeSequence"/>, set by a trigger on every insert and update,
/// so bulk updates and WebDAV count); a node that leaves the drive (deleted for good, moved into another drive) leaves a <see cref="NodeTombstone"/> with a number of the
/// same sequence. A change is the node's current state, in the order of the numbers: the item, or <c>removed</c> (in the trash, deleted, moved out). The cursor
/// <c>"0"</c> lists the live tree (no trash, no tombstones).
/// </para>
/// <para>
/// Transactions commit out of order: a number taken a moment ago may still be invisible while a later one is visible. So the cursor never passes a change younger than
/// <see cref="DriveOptions.ChangeSettle"/> (5 s): such changes are delivered, and delivered again next time. The cursor then reads <c>"settled:delivered"</c>
/// (<c>"4711:4720"</c>); the wait answers at once for a change beyond the delivered number, and once the young ones settled (so the app fetches once more and the cursor
/// moves on). Tombstones are kept <see cref="TombstoneDays"/> days; a cursor older than the removed ones (<see cref="DriveSetting.ChangeHorizon"/>), unknown, or beyond
/// the sequence (a database restored from a backup) answers <c>reset</c>.
/// </para>
/// </summary>
public static class AppChanges
{
    /// <summary>How long a tombstone stays (the housekeeping removes older ones and raises the horizon).</summary>
    public const int TombstoneDays = 90;

    /// <summary>How often a wait looks into the database (besides <see cref="DriveSignals"/>).</summary>
    public static readonly TimeSpan Round = TimeSpan.FromSeconds(2);

    /// <summary>The last number the sequence gave (any drive).</summary>
    private const string LastChangeSql = $"SELECT last_value AS \"Value\" FROM {MatDriveDb.Schema}.\"{MatDriveDb.ChangeSequence}\"";

    /// <summary>One page of changes after <paramref name="cursor"/>.</summary>
    public static async Task<AppChangePage> ChangesAsync(MatDriveDb db, Actor actor, string? cursor, int limit, TimeSpan settle, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        if (!FeedCursor.TryParse(cursor, out var from) || await IsTooOldAsync(db, from, ct))
        {
            return new AppChangePage(AppApi.StartCursor, true, true, []);
        }

        var take = Math.Clamp(limit <= 0 ? AppApi.DefaultChangeLimit : limit, 1, AppApi.MaxChangeLimit);
        var start = from.Settled;

        // a fresh start ("0") lists the live tree; "0:N" (a first listing whose changes had not settled) has things to remove like any other cursor
        var fresh = from.Delivered == 0;
        var query = db.Nodes.IgnoreQueryFilters().AsNoTracking().Where(n => n.DriveId == drive.Id && n.ChangeSeq > start);
        if (fresh)
        {
            query = query.Where(n => !n.InTrash && n.UpdateState != SoftEntity.Deleted);
        }

        var entries = (await query.OrderBy(n => n.ChangeSeq).Take(take + 1).ToListAsync(ct)).Select(n => new Entry(n.ChangeSeq, n.Id, n, n.ChangeDate)).ToList();
        if (!fresh)
        {
            var gone = await db.NodeTombstones.AsNoTracking().Where(t => t.DriveId == drive.Id && t.ChangeSeq > start).OrderBy(t => t.ChangeSeq).Take(take + 1)
                .Select(t => new { t.NodeId, t.ChangeSeq, t.CreateDate }).ToListAsync(ct);
            entries.AddRange(gone.Select(t => new Entry(t.ChangeSeq, t.NodeId, null, t.CreateDate)));
            entries.Sort((a, b) => a.Seq.CompareTo(b.Seq));
        }

        var hasMore = entries.Count > take;
        var page = hasMore ? entries.GetRange(0, take) : entries;
        var limitDate = settle > TimeSpan.Zero ? await NowAsync(db, ct) - settle : DateTime.MaxValue;
        var next = hasMore ? PageCursor(page, start, limitDate) : await DriveCursorAsync(db, drive.Id, start, limitDate, ct);

        // every item once, in its latest state
        var latest = new Dictionary<long, Entry>();
        foreach (var entry in page)
        {
            latest[entry.NodeId] = entry;
        }

        var kept = page.Where(e => ReferenceEquals(latest[e.NodeId], e)).ToList();
        var live = kept.Where(e => e.Node is { InTrash: false } n && n.UpdateState != SoftEntity.Deleted).Select(e => e.Node!).ToList();
        var items = (await AppItems.ItemsAsync(db, actor, live, ct)).ToDictionary(i => i.Id);
        var changes = kept
            .Select(e => e.Node is not null && items.TryGetValue(e.NodeId, out var item) ? new AppChange(e.NodeId, false, item) : new AppChange(e.NodeId, true, null))
            .ToList();
        return new AppChangePage(next.ToString(), hasMore, false, changes);
    }

    /// <summary>
    /// Waits until there is a change beyond <paramref name="cursor"/> (or the young changes it was not allowed to pass settled), at most <paramref name="timeoutSeconds"/>
    /// (0 … <see cref="AppApi.MaxWaitSeconds"/>): it looks every <see cref="Round"/> and at once when this process saved a node of the drive. A cursor that needs a reset
    /// answers <c>changed</c> at once (the app then fetches and is told to reset).
    /// </summary>
    public static async Task<AppChangesWait> WaitAsync(MatDriveDb db, Actor actor, string? cursor, int timeoutSeconds, TimeSpan settle, CancellationToken ct = default)
    {
        var drive = await DriveOfAsync(db, actor, ct);
        var echo = string.IsNullOrWhiteSpace(cursor) ? AppApi.StartCursor : cursor.Trim();
        if (!FeedCursor.TryParse(cursor, out var from) || await IsTooOldAsync(db, from, ct))
        {
            return new AppChangesWait(true, echo);
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 0, AppApi.MaxWaitSeconds));
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var signal = DriveSignals.Next(drive.Id);
            if (await ChangedAsync(db, drive.Id, from, settle, ct))
            {
                return new AppChangesWait(true, echo);
            }

            var left = timeout - clock.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                return new AppChangesWait(false, echo);
            }

            await Task.WhenAny(signal, Task.Delay(left < Round ? left : Round, ct));
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>The housekeeping: tombstones older than <see cref="TombstoneDays"/> go, and the horizon rises to the highest number that went.</summary>
    public static async Task<int> PurgeTombstonesAsync(MatDriveDb db, DateTime now, CancellationToken ct = default)
    {
        var limit = now.AddDays(-TombstoneDays);
        var old = db.NodeTombstones.Where(t => t.CreateDate < limit);
        if (await old.MaxAsync(t => (long?)t.ChangeSeq, ct) is not { } highest)
        {
            return 0;
        }

        var settings = await DriveSettings.LoadAsync(db, ct);
        if (settings.ChangeHorizon < highest)
        {
            settings.ChangeHorizon = highest;
            await db.SaveChangesAsync(ct);
        }

        return await db.NodeTombstones.Where(t => t.ChangeSeq <= highest).ExecuteDeleteAsync(ct);
    }

    // ---- the steps ----------------------------------------------------------------------------------------------------------------

    private sealed record Entry(long Seq, long NodeId, Node? Node, DateTime Date);

    private static Task<Drive> DriveOfAsync(MatDriveDb db, Actor actor, CancellationToken ct)
        => DriveService.MyDriveAsync(db, actor.UserId ?? throw new InvalidOperationException("The API for apps needs a person."), ct);

    /// <summary>
    /// The cursor after a full page (more follow): up to the last change older than the settle time, never past a younger one – unless that would not move at all (a page
    /// full of young changes, one large operation): then to the end of the page, so the app goes on.
    /// </summary>
    private static FeedCursor PageCursor(List<Entry> page, long start, DateTime limitDate)
    {
        var settled = start;
        foreach (var entry in page)
        {
            if (entry.Date > limitDate)
            {
                break;
            }

            settled = entry.Seq;
        }

        var last = page[^1].Seq;
        return new FeedCursor(settled == start ? last : settled, last);
    }

    /// <summary>
    /// The cursor after the last page: everything of the drive after <paramref name="start"/> was delivered (or left out on purpose from 0: the trash, tombstones). It
    /// passes every change older than the settle time (the numbers follow the clock, so these come before every younger one) and names the newest as delivered.
    /// </summary>
    private static async Task<FeedCursor> DriveCursorAsync(MatDriveDb db, long driveId, long start, DateTime limitDate, CancellationToken ct)
    {
        var nodes = db.Nodes.IgnoreQueryFilters().Where(n => n.DriveId == driveId && n.ChangeSeq > start);
        var gone = db.NodeTombstones.Where(t => t.DriveId == driveId && t.ChangeSeq > start);
        var newest = Math.Max(await nodes.MaxAsync(n => (long?)n.ChangeSeq, ct) ?? start, await gone.MaxAsync(t => (long?)t.ChangeSeq, ct) ?? start);
        if (limitDate == DateTime.MaxValue)
        {
            return new FeedCursor(newest, newest);
        }

        var settled = Math.Max(
            await nodes.Where(n => n.ChangeDate <= limitDate).MaxAsync(n => (long?)n.ChangeSeq, ct) ?? start,
            await gone.Where(t => t.CreateDate <= limitDate).MaxAsync(t => (long?)t.ChangeSeq, ct) ?? start);
        return new FeedCursor(settled, newest);
    }

    /// <summary>Whether the app has something to fetch: a change beyond what it was given, or the young changes it was given settled (so its cursor can move on).</summary>
    private static async Task<bool> ChangedAsync(MatDriveDb db, long driveId, FeedCursor from, TimeSpan settle, CancellationToken ct)
    {
        var nodes = db.Nodes.IgnoreQueryFilters().Where(n => n.DriveId == driveId);
        var gone = db.NodeTombstones.Where(t => t.DriveId == driveId);
        if (from.Delivered == 0)
        {
            // from the start only the live tree counts (an empty drive with a trash has nothing to list)
            return await nodes.AnyAsync(n => !n.InTrash && n.UpdateState != SoftEntity.Deleted, ct);
        }

        if (await nodes.AnyAsync(n => n.ChangeSeq > from.Delivered, ct) || await gone.AnyAsync(t => t.ChangeSeq > from.Delivered, ct))
        {
            return true;
        }

        if (from.Settled >= from.Delivered)
        {
            return false;
        }

        if (settle <= TimeSpan.Zero)
        {
            return true;
        }

        var limitDate = await NowAsync(db, ct) - settle;
        return !await nodes.AnyAsync(n => n.ChangeSeq > from.Settled && n.ChangeSeq <= from.Delivered && n.ChangeDate > limitDate, ct)
               && !await gone.AnyAsync(t => t.ChangeSeq > from.Settled && t.ChangeSeq <= from.Delivered && t.CreateDate > limitDate, ct);
    }

    /// <summary>A cursor the feed cannot continue: older than the tombstones that are gone, or beyond the sequence (a database restored from a backup).</summary>
    private static async Task<bool> IsTooOldAsync(MatDriveDb db, FeedCursor from, CancellationToken ct)
    {
        if (from.Delivered == 0)
        {
            return false;
        }

        var horizon = await db.Settings.AsNoTracking().Where(s => s.Id == 1).Select(s => (long?)s.ChangeHorizon).FirstOrDefaultAsync(ct) ?? 0;
        if (from.Settled > 0 && from.Settled < horizon)
        {
            return true;
        }

        var last = await db.Database.SqlQueryRaw<long>(LastChangeSql).ToListAsync(ct);
        return from.Delivered > last.FirstOrDefault();
    }

    /// <summary>The database's clock (the trigger dates the changes with it).</summary>
    private static async Task<DateTime> NowAsync(MatDriveDb db, CancellationToken ct)
        => (await db.Database.SqlQueryRaw<DateTime>("SELECT clock_timestamp() AS \"Value\"").ToListAsync(ct))[0];

    /// <summary>The cursor of the feed: everything up to <see cref="Settled"/> is done; up to <see cref="Delivered"/> was delivered (the rest may come again).</summary>
    private readonly record struct FeedCursor(long Settled, long Delivered)
    {
        public static bool TryParse(string? text, out FeedCursor cursor)
        {
            cursor = default;
            var value = (text ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return true;
            }

            var parts = value.Split(':');
            if (parts.Length > 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var settled))
            {
                return false;
            }

            var delivered = settled;
            if (parts.Length == 2 && (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out delivered) || delivered < settled))
            {
                return false;
            }

            cursor = new FeedCursor(settled, delivered);
            return true;
        }

        public override string ToString()
            => Settled == Delivered
                ? Settled.ToString(CultureInfo.InvariantCulture)
                : Settled.ToString(CultureInfo.InvariantCulture) + ":" + Delivered.ToString(CultureInfo.InvariantCulture);
    }
}
