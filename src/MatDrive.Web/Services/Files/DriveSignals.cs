using System.Collections.Concurrent;

namespace MatDrive.Services.Files;

/// <summary>
/// The in-process signal of the feed's waits (<see cref="AppChanges.WaitAsync"/>): a save of <c>MatDriveDb</c> that changes a node of a drive wakes the waits of that
/// drive at once, so they look into the database before their next round (every 2 s). Changes of another process (or a bulk update without a save) are found by that
/// round; the signal only makes it faster.
/// </summary>
public static class DriveSignals
{
    private static readonly ConcurrentDictionary<long, TaskCompletionSource> Waiting = new();

    /// <summary>A task that completes at the next change of the drive in this process (take it before looking into the database, so no change slips in between).</summary>
    public static Task Next(long driveId)
        => Waiting.GetOrAdd(driveId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    /// <summary>Nodes of these drives changed.</summary>
    public static void Notify(IEnumerable<long> driveIds)
    {
        foreach (var id in driveIds.Distinct())
        {
            if (Waiting.TryRemove(id, out var signal))
            {
                signal.TrySetResult();
            }
        }
    }
}
