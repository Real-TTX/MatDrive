using System.Collections.Concurrent;
using MatDrive.Data;
using MatDrive.Hosting;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services;

/// <summary>
/// The people of MatDrive (<see cref="Person"/>): a row per account of the host, with the host's id. The host's picture of a person (name, address, administrator,
/// active) is copied in whenever MatDrive meets them – the actor of a request, the person a share adds – so every table can point to a person and every list can
/// show names without asking the host. A cache of what was written last keeps the database out of the way of every request.
/// </summary>
public static class PeopleService
{
    // keyed by the database and the id: a host has one database, the tests a database per test
    private static readonly ConcurrentDictionary<(string Database, long Id), int> Known = new();

    private static (string, long) KeyOf(MatDriveDb db, long id) => (db.Database.GetDbConnection().Database, id);

    /// <summary>The person of the actor exists and carries the host's name, address and role.</summary>
    public static Task EnsureAsync(MatDriveDb db, DriveActor actor, CancellationToken ct = default)
        => EnsureAsync(db, new DrivePerson(actor.PersonId, actor.DisplayName, actor.Email, true, actor.IsAdmin), actor.Language, ct);

    /// <summary>A person the host named (a share, a member) exists and carries the host's picture of them.</summary>
    public static async Task EnsureAsync(MatDriveDb db, DrivePerson person, string? language = null, CancellationToken ct = default)
    {
        var email = (person.Email ?? string.Empty).Trim().ToLowerInvariant();
        var mark = HashCode.Combine(person.DisplayName, email, person.IsActive, person.IsAdmin, language);
        if (Known.TryGetValue(KeyOf(db, person.Id), out var known) && known == mark)
        {
            return;
        }

        var row = await db.People.FirstOrDefaultAsync(p => p.Id == person.Id, ct);
        if (row is null)
        {
            row = new Person { Id = person.Id };
            db.People.Add(row);
        }

        row.DisplayName = Limit(person.DisplayName, 120);
        row.Email = Limit(email, 254);
        row.IsActive = person.IsActive;
        row.IsAdmin = person.IsAdmin;
        if (language is not null)
        {
            row.Language = Limit(language, 5);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // two requests of a new person at the same moment: the other one wrote the row
            db.ChangeTracker.Clear();
        }

        Known[KeyOf(db, person.Id)] = mark;
    }

    /// <summary>Makes sure the people of these ids exist (asks the host for the ones MatDrive has not met yet).</summary>
    public static async Task EnsureIdsAsync(MatDriveDb db, IDriveHost host, IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        var missing = ids.Where(id => !Known.ContainsKey(KeyOf(db, id))).Distinct().ToList();
        if (missing.Count == 0)
        {
            return;
        }

        var there = await db.People.AsNoTracking().Where(p => missing.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
        var ask = missing.Except(there).ToList();
        if (ask.Count == 0)
        {
            return;
        }

        foreach (var person in await host.PeopleAsync(ask, ct))
        {
            await EnsureAsync(db, person, ct: ct);
        }
    }

    /// <summary>Forgets what was written (after the host changed a person behind MatDrive's back, and in tests).</summary>
    public static void Forget(long? id = null)
    {
        if (id is { } one)
        {
            foreach (var key in Known.Keys.Where(k => k.Id == one).ToList())
            {
                Known.TryRemove(key, out _);
            }
        }
        else
        {
            Known.Clear();
        }
    }

    /// <summary>Whether the person is an active administrator of the host (as copied at their last request).</summary>
    public static Task<bool> IsAdminAsync(MatDriveDb db, long id, CancellationToken ct = default)
        => db.People.AsNoTracking().AnyAsync(p => p.Id == id && p.IsActive && p.IsAdmin, ct);

    /// <summary>The name of a person (empty when MatDrive never met them).</summary>
    public static async Task<string?> NameOfAsync(MatDriveDb db, long id, CancellationToken ct = default)
        => await db.People.AsNoTracking().Where(p => p.Id == id).Select(p => p.DisplayName).FirstOrDefaultAsync(ct);

    /// <summary>The one person a share adds by what was typed: the host decides (the exact address in the standalone MatDrive), MatDrive keeps them.</summary>
    public static async Task<Person?> FindAsync(MatDriveDb db, IDriveHost host, string text, CancellationToken ct = default)
    {
        var lookup = await host.FindPersonAsync(text.Trim(), ct);
        if (lookup.Person is not { IsActive: true } found)
        {
            return null;
        }

        await EnsureAsync(db, found, ct: ct);
        return await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == found.Id, ct);
    }

    /// <summary>The settings MatDrive keeps for a person (null when MatDrive never met them).</summary>
    public static Task<Person?> SettingsOfAsync(MatDriveDb db, long id, CancellationToken ct = default)
        => db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);

    /// <summary>
    /// Changes the settings MatDrive keeps for a person the host knows (<paramref name="person"/>: made first when MatDrive never met them): the host's pages of a
    /// profile and of the administration of people call it.
    /// </summary>
    public static async Task ChangeAsync(MatDriveDb db, DrivePerson person, Action<Person> change, CancellationToken ct = default)
    {
        await EnsureAsync(db, person, ct: ct);
        var row = await db.People.FirstAsync(p => p.Id == person.Id, ct);
        change(row);
        await db.SaveChangesAsync(ct);
    }

    private static string Limit(string? text, int max) => (text ?? string.Empty).Length > max ? text![..max] : text ?? string.Empty;
}
