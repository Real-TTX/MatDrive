using System.Reflection;
using MatDrive.Data;
using MatDrive.Data.Migrations;
using MatDrive.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace MatDrive.Tests;

/// <summary>
/// The split of MatDrive into the product (MatDrive.Web, schema matdrive) and its standalone shell (MatDesign docs/PRODUCT-MODULES.md section 6 step 2): the shell's
/// migration MoveToMatdrive gives an existing installation exactly the schema the product's migration Initial makes on an empty database (as MatCloud will run it),
/// it keeps the data of a real installation and it goes back; and the layers know only what they may know (section 1a).
/// </summary>
public sealed class MoveToMatdriveTests
{
    [DbFact]
    public async Task The_moved_schema_is_the_schema_of_the_products_initial_migration()
    {
        await using var moved = await TestDatabase.CreateAsync();
        await using var fresh = await TestDatabase.CreateAsync(migrate: false);
        await fresh.Db.Database.MigrateAsync();

        var expected = (await SchemaAsync(fresh.Connection)).Split('\n');
        var actual = (await SchemaAsync(moved.Connection)).Split('\n');
        var difference = string.Join('\n', expected.Except(actual).Select(l => "- " + l).Concat(actual.Except(expected).Select(l => "+ " + l)));
        Assert.True(difference.Length == 0, "The moved schema differs from Initial (- Initial, + moved):\n" + difference);

        // the shell keeps only its accounts (and the sign-ins of devices) in public, the product's history lives in its schema
        var publicTables = await ListAsync(moved.Connection, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY 1");
        Assert.Equal(["AppPassword", "DeviceLink", "SystemSetting", "User", "UserSession", "__EFMigrationsHistory"], publicTables);
        Assert.Equal([MoveToMatdrive.ProductInitial, .. LaterProductMigrations()], await ListAsync(moved.Connection, "SELECT \"MigrationId\" FROM matdrive.\"__EFMigrationsHistory\" ORDER BY 1"));
    }

    [DbFact]
    public async Task The_data_of_an_installation_moves_into_the_product_and_back()
    {
        await using var t = await TestDatabase.CreateAsync(migrate: false);
        var migrator = t.Accounts.GetService<IMigrator>();
        await migrator.MigrateAsync("20261110200200_IdentityQuota");

        // an installation of before: two accounts (one deleted), the settings, a drive with a folder and a file, a shared drive with a member, a share
        await ExecuteAsync(t.Connection, """
            INSERT INTO "User" ("Id", "Email", "DisplayName", "PasswordHash", "Role", "IsActive", "TimeZone", "Language", "FailedLogins", "Theme", "Scheme", "View",
                "QuotaBytes", "IdentityQuotaSet", "IdentityQuotaBytes", "MailOnShare", "UpdateState", "CreateDate", "UpdateDate")
            VALUES (1, 'ada@example.com', 'Ada', 'x', 1, true, 'Europe/Berlin', 'de', 0, 'dark', 'standard', 'grid', 5000, true, 7000, false, 1, now(), now()),
                   (2, 'bob@example.com', 'Bob', 'x', 2, true, 'Europe/Berlin', '', 0, 'system', 'standard', 'list', NULL, false, NULL, true, 0, now(), now());
            INSERT INTO "SystemSetting" ("Id", "RegistrationOpen", "PublicUrl", "DefaultQuotaBytes", "MaxUploadBytes", "TrashDays", "VersionDays", "OfficeEnabled",
                "OfficeFormats", "OfficeProblem", "CreateDate", "UpdateDate")
            VALUES (1, true, 'https://drive.example.com', 123, 456, 7, 8, false, '{"kinds":[]}', 'KeyWrong', now(), now());
            INSERT INTO "Drive" ("Id", "Kind", "Name", "OwnerId", "UsedBytes", "UpdateState", "CreateDate", "UpdateDate") VALUES (10, 1, 'My Drive', 1, 3, 1, now(), now()),
                (11, 2, 'Team', NULL, 0, 1, now(), now());
            INSERT INTO "DriveMember" ("DriveId", "UserId", "Role", "CreateDate", "UpdateDate") VALUES (11, 2, 2, now(), now());
            INSERT INTO "Node" ("Id", "DriveId", "ParentId", "Kind", "Name", "Path", "Size", "OwnerId", "ModifiedDate", "InTrash", "UpdateState", "CreateDate", "UpdateDate")
            VALUES (100, 10, NULL, 1, 'Projects', '/100/', 0, 1, now(), false, 1, now(), now()),
                   (101, 10, 100, 2, 'a.txt', '/100/101/', 3, 1, now(), false, 1, now(), now());
            INSERT INTO "NodeVersion" ("Id", "NodeId", "Number", "BlobId", "Size", "Sha256", "KeepForever", "Source", "CreateDate", "UpdateDate")
            VALUES (1000, 101, 1, '11111111-1111-1111-1111-111111111111', 3, 'abc', false, 'upload', now(), now());
            UPDATE "Node" SET "CurrentVersionId" = 1000 WHERE "Id" = 101;
            INSERT INTO "NodeShare" ("NodeId", "UserId", "Role", "CreateDate", "UpdateDate") VALUES (100, 2, 1, now(), now());
            """);

        await migrator.MigrateAsync();
        await t.Db.Database.MigrateAsync();

        var ada = await t.Db.People.AsNoTracking().SingleAsync(p => p.Id == 1);
        Assert.Equal(("Ada", "ada@example.com", true, true, "de", "grid", 5000L, true, 7000L, false),
            (ada.DisplayName, ada.Email, ada.IsActive, ada.IsAdmin, ada.Language, ada.View, ada.QuotaBytes, ada.FixedQuotaSet, ada.FixedQuotaBytes, ada.MailOnShare));
        var bob = await t.Db.People.AsNoTracking().SingleAsync(p => p.Id == 2);
        Assert.False(bob.IsActive); // a deleted account is a person that does not sign in
        var settings = await t.Db.Settings.AsNoTracking().SingleAsync();
        Assert.Equal((123L, 456L, 7, 8, "KeyWrong"), (settings.DefaultQuotaBytes, settings.MaxUploadBytes, settings.TrashDays, settings.VersionDays, settings.OfficeProblem));
        Assert.Equal("https://drive.example.com", (await t.Accounts.SystemSettings.AsNoTracking().SingleAsync()).PublicUrl);

        var file = await t.Db.Nodes.AsNoTracking().SingleAsync(n => n.Id == 101);
        Assert.Equal(("/100/101/", 1000L), (file.Path, file.CurrentVersionId));
        Assert.Equal(2, (await t.Db.DriveMembers.AsNoTracking().SingleAsync()).UserId);
        Assert.Equal(2, (await t.Db.NodeShares.AsNoTracking().SingleAsync()).UserId);

        // a person goes: their memberships and shares go with them (the keys point to the people now)
        await t.Db.People.Where(p => p.Id == 2).ExecuteDeleteAsync();
        Assert.Empty(await t.Db.DriveMembers.AsNoTracking().ToListAsync());

        // and back: the product's later migrations first, then the shell's
        foreach (var later in LaterProductMigrations().Reverse())
        {
            await t.Db.GetService<IMigrator>().MigrateAsync(PreviousOf(later));
        }

        await migrator.MigrateAsync("20261110200200_IdentityQuota");
        Assert.Equal(["Activity", "AppPassword", "Drive", "DriveMember", "Node", "NodeShare", "NodeStar", "NodeVersion", "NodeVisit", "ShareLink", "StorageLocation",
            "StorageLocationAccess", "SystemSetting", "UploadSession", "User", "UserSession", "__EFMigrationsHistory"],
            await ListAsync(t.Connection, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' ORDER BY 1"));
        Assert.Equal("grid", (await ListAsync(t.Connection, "SELECT \"View\" FROM \"User\" WHERE \"Id\" = 1")).Single());
        Assert.Equal("7", (await ListAsync(t.Connection, "SELECT \"TrashDays\"::text FROM \"SystemSetting\"")).Single());
        Assert.Empty(await ListAsync(t.Connection, "SELECT nspname FROM pg_namespace WHERE nspname = 'matdrive'"));
    }

    [Fact]
    public void The_product_knows_neither_its_shell_nor_MatCloud()
    {
        var references = typeof(MatDriveWeb).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.DoesNotContain("MatDrive", references);
        Assert.DoesNotContain(references, r => r.StartsWith("MatCloud", StringComparison.Ordinal) || r.StartsWith("MatPlatform", StringComparison.Ordinal));

        // nothing of the shell's namespaces either (MatPlatform is a copy inside the shell)
        var types = typeof(MatDriveWeb).Assembly.GetTypes();
        Assert.DoesNotContain(types, t => t.Namespace is { } ns && (ns.StartsWith("MatPlatform", StringComparison.Ordinal) || ns.StartsWith("MatDrive.Shell", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_products_tables_live_in_its_own_schema_with_its_own_history()
    {
        var options = new DbContextOptionsBuilder<MatDriveDb>();
        MatDriveDb.Use(options, "Host=localhost;Database=x");
        using var db = new MatDriveDb(options.Options);
        Assert.All(db.Model.GetEntityTypes(), e => Assert.Equal(MatDriveDb.Schema, e.GetSchema()));
        var history = db.GetService<IHistoryRepository>();
        Assert.Contains("matdrive", history.GetCreateIfNotExistsScript(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_pages_of_the_product_link_below_its_base_path()
    {
        var root = FindRoot();
        var pages = Directory.EnumerateFiles(Path.Combine(root, "src", "MatDrive.Web", "Pages"), "*.cshtml", SearchOption.AllDirectories);
        var fixedAddress = new System.Text.RegularExpressions.Regex("""(href|src|action|formaction)="~?/(drive|drives|files|office|locations|location-files|l/|live|Admin/Locations|Admin/Activity)""");
        Assert.Empty(pages.Where(p => fixedAddress.IsMatch(File.ReadAllText(p))).Select(Path.GetFileName));
    }

    [Fact]
    public void The_product_has_no_file_at_a_path_its_host_uses()
    {
        // a host has Pages/_ViewStart.cshtml and its layouts: of two Razor files at one path only one runs (MatCloud's rule 2 of PRODUCT-MODULES.md)
        var pages = Path.Combine(FindRoot(), "src", "MatDrive.Web", "Pages");
        Assert.False(File.Exists(Path.Combine(pages, "_ViewStart.cshtml")));
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.Combine(pages, "Shared")).Select(Path.GetFileName), f => f!.StartsWith("_Layout", StringComparison.Ordinal));
        Assert.All(Directory.EnumerateFiles(Path.Combine(pages, "Shared")).Select(Path.GetFileName), f => Assert.True(f!.StartsWith("_MatDrive", StringComparison.Ordinal) || f.StartsWith("_Drive", StringComparison.Ordinal), f));
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------

    /// <summary>The product's migrations after Initial (they run on both hosts as they are).</summary>
    private static IEnumerable<string> LaterProductMigrations()
        => typeof(MatDriveDb).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Migration)) && t.GetCustomAttribute<DbContextAttribute>()?.ContextType == typeof(MatDriveDb))
            .Select(t => t.GetCustomAttribute<MigrationAttribute>()!.Id)
            .Where(id => string.CompareOrdinal(id, MoveToMatdrive.ProductInitial) > 0)
            .Order(StringComparer.Ordinal);

    private static string PreviousOf(string migration)
    {
        var all = new[] { MoveToMatdrive.ProductInitial }.Concat(LaterProductMigrations()).ToList();
        return all[all.IndexOf(migration) - 1];
    }

    /// <summary>The schema matdrive as text: tables and columns with types, null and defaults, indexes, constraints, sequences.</summary>
    private static async Task<string> SchemaAsync(string connection)
    {
        var parts = new List<string>();
        parts.AddRange(await ListAsync(connection, """
            SELECT table_name || '.' || column_name || ' ' || data_type || coalesce('(' || character_maximum_length || ')', '') || ' ' || is_nullable || ' '
                || coalesce(column_default, '') || ' ' || is_identity
            FROM information_schema.columns WHERE table_schema = 'matdrive' AND table_name <> '__EFMigrationsHistory' ORDER BY table_name, column_name
            """));
        parts.AddRange(await ListAsync(connection, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'matdrive' ORDER BY indexname"));
        parts.AddRange(await ListAsync(connection, """
            SELECT conrelid::regclass::text || ' ' || conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE connamespace = 'matdrive'::regnamespace ORDER BY conrelid::regclass::text, conname
            """));
        return string.Join('\n', parts);
    }

    private static async Task<List<string>> ListAsync(string connection, string sql)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand(sql, db);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
        }

        return rows;
    }

    private static async Task ExecuteAsync(string connection, string sql)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand(sql, db);
        await command.ExecuteNonQueryAsync();
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatDrive.slnx")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }
}
