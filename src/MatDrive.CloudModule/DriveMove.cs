using System.Globalization;
using MatCloud.Modules;
using MatDrive.Data;
using MatDrive.Services;
using MatDrive.Services.Files;
using MatDrive.Services.Import;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MatDrive.CloudModule;

/// <summary>
/// Moves MatCloud's old Drive (the module <c>MatCloud.Apps.Drive</c>: the tables <c>DriveSpace</c>, <c>DriveNode</c>, <c>DriveNodeVersion</c>, <c>DriveStar</c>,
/// <c>DriveVisit</c> in MatCloud's schema <c>public</c>, the bytes in <c>&lt;data&gt;/drive/blobs/ab/cd/&lt;sha256&gt;</c>) into MatDrive, once per account, at the start of
/// the server (docs/CLOUD-MODULE.md section 5): every item and every version keeps its id (the apps keep their ETags), the bytes become hard links in MatDrive's
/// store under the same folder (<c>&lt;data&gt;/drive/files/…</c>, nothing copied), stars and "recent" come along, the account's quota of the Drive becomes the
/// person's. It reads the old tables (only reads: they stay as they are, MatCloud removes them later) and hands the rows to MatDrive.Web's
/// <see cref="DriveImportService"/>. This is the one place that knows those tables; it goes with them.
/// </summary>
public sealed class DriveMove(IModuleDatabase database, IModuleFiles files, ICloudAccounts accounts, MatDriveDb db, BlobStore store, ILogger<DriveMove> logger)
{
    /// <summary>The source the imports are remembered under (<c>matdrive.Import</c>).</summary>
    public const string Source = "matcloud-drive";

    /// <summary>Moves every account's old Drive that did not move yet; answers how many moved now. A failed account is logged and tried again at the next start.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync(ct);
        if (!await ExistsAsync(connection, ct))
        {
            return 0;
        }

        // nothing MatDrive makes may meet an id of the old Drive (tombstones too: a device may still know them)
        await DriveImportService.ReserveIdsAsync(db, await ScalarAsync(connection, "SELECT COALESCE(MAX(\"Id\"), 0) FROM public.\"DriveNode\"", ct),
            await ScalarAsync(connection, "SELECT COALESCE(MAX(\"Id\"), 0) FROM public.\"DriveNodeVersion\"", ct), ct);

        var spaces = new List<(long Id, long Owner, long? Quota)>();
        await using (var command = new NpgsqlCommand("SELECT \"Id\", \"OwnerUserId\", \"QuotaBytes\" FROM public.\"DriveSpace\" WHERE \"Kind\" = 1 AND \"UpdateState\" <> 0 AND \"OwnerUserId\" IS NOT NULL ORDER BY \"Id\"", connection))
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                spaces.Add((reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2)));
            }
        }

        var moved = 0;
        foreach (var (space, owner, quota) in spaces)
        {
            if (await DriveImportService.DoneAsync(db, Source, owner, ct) || await accounts.FindAsync(owner, ct) is not { } account)
            {
                continue;
            }

            try
            {
                var drive = await ReadAsync(connection, space, CloudDriveHost.Person(account), quota, ct);
                var counts = await DriveImportService.ImportAsync(db, store, Source, drive, ct);
                if (counts is not null)
                {
                    moved++;
                    logger.LogInformation("MatDrive: the Drive of account {Account} moved in: {Nodes} items, {Versions} versions ({Linked} linked, {Copied} copied, {Missing} without bytes)",
                        owner, counts.Nodes, counts.Versions, counts.Linked, counts.Copied, counts.Missing);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "MatDrive: moving the Drive of account {Account} failed; it is tried again at the next start", owner);
            }
        }

        return moved;
    }

    /// <summary>The old Drive of one account as rows for the import: everything but what was deleted for good (tombstones).</summary>
    internal async Task<ImportDrive> ReadAsync(NpgsqlConnection connection, long space, MatDrive.Hosting.DrivePerson person, long? quota, CancellationToken ct)
    {
        var blobs = Path.Combine(files.DirectoryOf(DriveModule.Id), "blobs");
        var nodes = new List<ImportNode>();
        await using (var command = new NpgsqlCommand("""
            SELECT "Id", "ParentId", "Kind", "Name", "Path", "Size", "ContentType", "CurrentVersionId", "CreateDate", "ModifiedDate", "TrashedDate", "InTrash"
            FROM public."DriveNode" WHERE "DriveId" = @space AND "UpdateState" <> 0
            """, connection))
        {
            command.Parameters.AddWithValue("space", space);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                nodes.Add(new ImportNode(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetInt64(1), reader.GetInt32(2) == 1 ? NodeKind.Folder : NodeKind.File,
                    reader.GetString(3), reader.GetString(4), reader.GetInt64(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetInt64(7), reader.GetDateTime(8), reader.GetDateTime(9), reader.IsDBNull(10) ? null : reader.GetDateTime(10),
                    reader.GetBoolean(11)));
            }
        }

        var versions = new List<ImportVersion>();
        await using (var command = new NpgsqlCommand("""
            SELECT v."Id", v."NodeId", v."Number", v."Sha256", v."Size", v."ContentType", v."Source", v."App", v."CreateDate"
            FROM public."DriveNodeVersion" v JOIN public."DriveNode" n ON n."Id" = v."NodeId" WHERE n."DriveId" = @space AND n."UpdateState" <> 0
            """, connection))
        {
            command.Parameters.AddWithValue("space", space);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var sha = reader.GetString(3);
                versions.Add(new ImportVersion(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2), sha, reader.GetInt64(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetDateTime(8), BlobPathOf(blobs, sha)));
            }
        }

        var stars = new List<ImportStar>();
        var visits = new List<ImportVisit>();
        await using (var command = new NpgsqlCommand("""
            SELECT s."NodeId" FROM public."DriveStar" s JOIN public."DriveNode" n ON n."Id" = s."NodeId" WHERE n."DriveId" = @space AND s."UserId" = @owner
            """, connection))
        {
            command.Parameters.AddWithValue("space", space);
            command.Parameters.AddWithValue("owner", person.Id);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                stars.Add(new ImportStar(reader.GetInt64(0)));
            }
        }

        await using (var command = new NpgsqlCommand("""
            SELECT v."NodeId", v."VisitDate", v."App" FROM public."DriveVisit" v JOIN public."DriveNode" n ON n."Id" = v."NodeId" WHERE n."DriveId" = @space AND v."UserId" = @owner
            """, connection))
        {
            command.Parameters.AddWithValue("space", space);
            command.Parameters.AddWithValue("owner", person.Id);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                visits.Add(new ImportVisit(reader.GetInt64(0), reader.GetDateTime(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        return new ImportDrive(person, quota, nodes, versions, stars, visits);
    }

    /// <summary>Where MatCloud's old Drive keeps the bytes of a content: <c>blobs/ab/cd/&lt;sha256&gt;</c>.</summary>
    internal static string BlobPathOf(string blobs, string sha256)
        => sha256.Length == 64 ? Path.Combine(blobs, sha256[..2], sha256[2..4], sha256) : Path.Combine(blobs, "missing");

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, CancellationToken ct)
        => await ScalarAsync(connection, "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ('DriveSpace', 'DriveNode', 'DriveNodeVersion', 'DriveStar', 'DriveVisit')", ct) == 5;

    private static async Task<long> ScalarAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// At the start of the server, after the host's migrations: MatCloud's limits of the Drive (<c>MATCLOUD_DRIVE_QUOTA_GB</c>, default 10, 0 = none;
/// <c>MATCLOUD_DRIVE_MAX_FILE_MB</c>, default 2048) become MatDrive's settings with every version kept and the trash for 30 days, as the old Drive did; nodes
/// without a path get theirs (<see cref="NodeRepair.PathsAsync"/>); then the old Drive moves in (<see cref="DriveMove"/>). The start waits for it, so no request meets a half-moved drive.
/// </summary>
public sealed class DriveStart(IServiceScopeFactory scopes, ILogger<DriveStart> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MatDriveDb>();
            await ApplyLimitsAsync(db, cancellationToken);
            await NodeRepair.PathsAsync(db, cancellationToken);
            await scope.ServiceProvider.GetRequiredService<DriveMove>().RunAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "MatDrive: the start of the Drive module failed (the limits or the move of the old Drive); the module serves anyway");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>The limits of MatCloud's variables as MatDrive's settings.</summary>
    internal static async Task ApplyLimitsAsync(MatDriveDb db, CancellationToken ct)
    {
        const long Megabyte = 1024L * 1024;
        var quotaGb = Number("MATCLOUD_DRIVE_QUOTA_GB", 10);
        var maxFileMb = Number("MATCLOUD_DRIVE_MAX_FILE_MB", 2048);
        var settings = await DriveSettings.LoadAsync(db, ct);
        settings.DefaultQuotaBytes = quotaGb <= 0 ? 0 : quotaGb * 1024 * Megabyte;
        settings.MaxUploadBytes = Math.Max(1, maxFileMb) * Megabyte;
        settings.VersionDays = 0;
        settings.TrashDays = 30;
        await db.SaveChangesAsync(ct);
    }

    private static long Number(string name, long fallback)
        => long.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
