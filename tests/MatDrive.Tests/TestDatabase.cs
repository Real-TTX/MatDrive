using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MatDrive.Tests;

/// <summary>A test that needs PostgreSQL: it runs when <c>MATDRIVE_TEST_DB</c> names a server (an administrator connection string), else it is skipped.</summary>
public sealed class DbFactAttribute : FactAttribute
{
    public DbFactAttribute()
    {
        if (TestDatabase.Admin is null)
        {
            Skip = "MATDRIVE_TEST_DB is not set (a PostgreSQL connection string with the right to create databases).";
        }
    }
}

/// <summary>
/// A database of its own for one test, migrated like the real one (so the migrations are tested too: the shell's first, which moves the product's tables into the
/// schema matdrive, then the product's), dropped afterwards. <see cref="Db"/> is the product (MatDriveDb), <see cref="Accounts"/> the shell's accounts.
/// </summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _name = "matdrive_t_" + Guid.NewGuid().ToString("N")[..12];

    private TestDatabase()
    {
    }

    public static string? Admin => Environment.GetEnvironmentVariable("MATDRIVE_TEST_DB");

    /// <summary>The product's database (drives, files, shares … in the schema matdrive).</summary>
    public MatDriveDb Db { get; private set; } = null!;

    /// <summary>The standalone shell's accounts (User, sessions, app passwords, settings of the installation).</summary>
    public AppDbContext Accounts { get; private set; } = null!;

    /// <summary>The connection string of this database.</summary>
    public string Connection { get; private set; } = string.Empty;

    /// <summary>A new database; <paramref name="migrate"/> = false leaves it empty (a test of a migration takes it step by step).</summary>
    public static async Task<TestDatabase> CreateAsync(bool migrate = true)
    {
        var test = new TestDatabase();
        await using (var admin = new NpgsqlConnection(Admin))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{test._name}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connection = new NpgsqlConnectionStringBuilder(Admin) { Database = test._name }.ConnectionString;
        test.Connection = connection;
        var accounts = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Use(accounts, connection);
        test.Accounts = new AppDbContext(accounts.Options);
        var options = new DbContextOptionsBuilder<MatDriveDb>();
        MatDriveDb.Use(options, connection);
        test.Db = new MatDriveDb(options.Options);
        if (migrate)
        {
            await test.Accounts.Database.MigrateAsync();
            await test.Db.Database.MigrateAsync();
        }

        return test;
    }

    /// <summary>A person with an account (their own address, a name and a role).</summary>
    public async Task<User> AddUserAsync(string name, UserRole role = UserRole.User)
    {
        var user = new User { Email = $"{name.ToLowerInvariant()}@example.com", DisplayName = name, PasswordHash = "x", Role = role };
        Accounts.Users.Add(user);
        await Accounts.SaveChangesAsync();
        await PeopleService.EnsureAsync(Db, new DrivePerson(user.Id, user.DisplayName, user.Email, true, role == UserRole.Admin));
        return user;
    }

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        await Accounts.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(Admin);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }
}
