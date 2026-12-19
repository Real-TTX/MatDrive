using System.Collections.Concurrent;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MatDrive.Tests;

/// <summary>
/// A file is made, and gets a new version, in one step for everybody else (<see cref="MatDriveDb.AsOneStepAsync"/>): who lists a folder or follows the feed while files
/// are made can open each one that appears, and a step that breaks off leaves nothing behind.
/// </summary>
public sealed class OneStepTests
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    [DbFact]
    public async Task A_file_that_appears_while_files_are_made_can_be_opened()
    {
        await using var t = await TestDatabase.CreateAsync();
        using var temp = new TempFolder();
        var store = Store(temp);
        var actor = Actor.Of((await t.AddUserAsync("Ada")).Id);
        var drive = await DriveService.MyDriveAsync(t.Db, actor.UserId!.Value);
        var folder = (await NodeService.CreateFolderAsync(t.Db, actor, drive.Id, null, "Inbox")).Value!.Id;
        var original = (await FileService.UploadAsync(t.Db, store, actor, drive.Id, null, "original.bin", Bytes(new string('o', 300_000)))).Value!.Id;

        // every way a file comes into being, each request with its own DbContext
        const int each = 12;
        var makers = new Func<MatDriveDb, int, Task<bool>>[]
        {
            async (db, i) => (await FileService.UploadAsync(db, store, actor, drive.Id, folder, $"upload {i}.txt", Bytes("upload " + i))).Ok,
            async (db, i) => (await FileService.CreateAsync(db, store, actor, drive.Id, folder, $"create {i}.txt", Bytes("create " + i), "webdav")).Status == WriteStatus.Created,
            async (db, i) => (await FileService.CreateEmptyAsync(db, store, actor, drive.Id, folder, $"empty {i}.txt")).Ok,
            async (db, i) => (await AppItems.CopyAsync(db, store, actor, original, folder, $"copy {i}.bin")).Ok,
        };
        var problems = new ConcurrentDictionary<string, string>();
        var making = Task.WhenAll(makers.Select(async make =>
        {
            for (var i = 0; i < each; i++)
            {
                await using var db = Open(t);
                Assert.True(await make(db, i));
            }
        }));

        // two people look meanwhile: one lists the folder, one follows the feed; both open what they have not seen yet
        var watchers = new[] { ListedAsync, FedAsync }.Select(look => WatchAsync(look, making)).ToList();
        await making;
        var opened = await Task.WhenAll(watchers);

        Assert.True(problems.IsEmpty, string.Join('\n', problems.Select(p => p.Key + ": " + p.Value)));
        Assert.All(opened, n => Assert.Equal(makers.Length * each, n));
        Assert.Equal(await t.Db.NodeVersions.SumAsync(v => v.Size), (await t.Db.Drives.AsNoTracking().SingleAsync()).UsedBytes);

        async Task<int> WatchAsync(Func<MatDriveDb, Task<IReadOnlyList<AppItem>>> look, Task until)
        {
            var seen = new HashSet<long>();
            for (var last = false; !last;)
            {
                last = until.IsCompleted;
                await using var db = Open(t);
                foreach (var item in (await look(db)).Where(i => seen.Add(i.Id)))
                {
                    var content = await AppItems.OpenAsync(db, store, actor, item.Id, null);
                    var problem = !content.Ok ? "listed, but it has no content"
                        : item.ETag is null || item.Sha256 != Hash(content.Value!.PhysicalPath) ? "its checksum is not the one of its content"
                        : item.Size != new FileInfo(content.Value.PhysicalPath).Length ? "its size is not the one of its content"
                        : item.Location != "/Inbox" ? "it is not in its folder: " + item.Location
                        : null;
                    if (problem is not null)
                    {
                        problems.TryAdd(item.Name, problem);
                    }
                }
            }

            return seen.Count;
        }

        async Task<IReadOnlyList<AppItem>> ListedAsync(MatDriveDb db) => (await AppItems.ListAsync(db, actor, folder, AppSort.Name, false, 0, 500)).Value!.Items;

        async Task<IReadOnlyList<AppItem>> FedAsync(MatDriveDb db)
            => (await AppChanges.ChangesAsync(db, actor, null, 500, TimeSpan.FromSeconds(5))).Changes.Where(c => c.Item is { Kind: AppItemKind.File } i && i.Id != original).Select(c => c.Item!).ToList();
    }

    [DbFact]
    public async Task A_step_that_breaks_off_leaves_nothing_behind()
    {
        await using var t = await TestDatabase.CreateAsync();
        using var temp = new TempFolder();
        var store = Store(temp);
        var actor = Actor.Of((await t.AddUserAsync("Ada")).Id);
        var drive = await DriveService.MyDriveAsync(t.Db, actor.UserId!.Value);
        var file = (await FileService.UploadAsync(t.Db, store, actor, drive.Id, null, "there.txt", Bytes("there"))).Value!.Id;
        var before = await StateAsync();

        // the database goes away at the last write of a step
        var breaks = new BreakAt("INSERT INTO matdrive.\"Activity\"");
        await using var db = Open(t, breaks);
        await Assert.ThrowsAnyAsync<Exception>(() => FileService.UploadAsync(db, store, actor, drive.Id, null, "upload.txt", Bytes("upload")));
        await Assert.ThrowsAnyAsync<Exception>(() => FileService.CreateAsync(db, store, actor, drive.Id, null, "create.txt", Bytes("create"), "webdav"));
        await Assert.ThrowsAnyAsync<Exception>(() => NodeService.CopyAsync(db, store, actor, [file], drive.Id, null));
        await Assert.ThrowsAnyAsync<Exception>(() => FileService.WriteAsync(db, store, actor, file, Bytes("a new version"), "webdav"));
        Assert.Equal(4, breaks.Count);
        Assert.Equal(before, await StateAsync());

        // the same request goes on as if nothing had been: the name is free, and nothing of the broken steps is written with the next one
        breaks.On = false;
        Assert.Equal("upload.txt", (await FileService.UploadAsync(db, store, actor, drive.Id, null, "upload.txt", Bytes("upload"), UploadMode.KeepBoth)).Value!.Name);
        Assert.Equal(2, await t.Db.Nodes.CountAsync());
        Assert.Equal(2, await t.Db.Activities.CountAsync(a => a.Action == "upload"));

        // a new node takes two writes (its path holds its id): one that broke off between them kept the path "/", the beginning of every other path
        breaks.Text = "UPDATE matdrive.\"Node\" SET";
        breaks.On = true;
        await Assert.ThrowsAnyAsync<Exception>(() => NodeService.CreateFolderAsync(db, actor, drive.Id, null, "Folder"));
        Assert.Equal(2, await t.Db.Nodes.CountAsync());

        async Task<(int Nodes, int Versions, long Used, int Activities, int Blobs)> StateAsync()
            => (await t.Db.Nodes.CountAsync(), await t.Db.NodeVersions.CountAsync(), (await t.Db.Drives.AsNoTracking().SingleAsync()).UsedBytes, await t.Db.Activities.CountAsync(),
                Directory.GetFiles(Path.Combine(temp.Root, "files"), "*", SearchOption.AllDirectories).Length);
    }

    [DbFact]
    public async Task The_feed_is_woken_when_the_file_can_be_seen()
    {
        await using var t = await TestDatabase.CreateAsync();
        using var temp = new TempFolder();
        var store = Store(temp);

        // the signals are the process's and go by the id of the drive: one no other test's database has
        await t.Db.Database.ExecuteSqlRawAsync("ALTER TABLE matdrive.\"Drive\" ALTER COLUMN \"Id\" RESTART WITH 7300001");
        var actor = Actor.Of((await t.AddUserAsync("Ada")).Id);
        var drive = await DriveService.MyDriveAsync(t.Db, actor.UserId!.Value);
        for (var i = 0; i < 10; i++)
        {
            var name = $"{i}.txt";
            var signal = DriveSignals.Next(drive.Id);
            var upload = Task.Run(async () =>
            {
                await using var db = Open(t);
                return await FileService.UploadAsync(db, store, actor, drive.Id, null, name, Bytes(name));
            });
            await signal.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull((await t.Db.Nodes.AsNoTracking().SingleAsync(n => n.Name == name)).CurrentVersionId);
            Assert.True((await upload).Ok);
        }
    }

    [DbFact]
    public async Task Saves_of_one_file_at_the_same_moment_are_versions_one_after_the_other()
    {
        await using var t = await TestDatabase.CreateAsync();
        using var temp = new TempFolder();
        var store = Store(temp);
        var actor = Actor.Of((await t.AddUserAsync("Ada")).Id);
        var drive = await DriveService.MyDriveAsync(t.Db, actor.UserId!.Value);
        var file = (await FileService.UploadAsync(t.Db, store, actor, drive.Id, null, "plan.txt", Bytes("0"))).Value!.Id;

        var saved = await Task.WhenAll(Enumerable.Range(1, 8).Select(async i =>
        {
            await using var db = Open(t);
            return (await FileService.WriteAsync(db, store, actor, file, Bytes(new string('x', i)), "app")).Status;
        }));

        Assert.All(saved, s => Assert.Equal(WriteStatus.Written, s));
        var versions = await t.Db.NodeVersions.AsNoTracking().Where(v => v.NodeId == file).OrderBy(v => v.Number).ToListAsync();
        Assert.Equal(Enumerable.Range(1, 9), versions.Select(v => v.Number));
        var node = await t.Db.Nodes.AsNoTracking().SingleAsync(n => n.Id == file);
        Assert.Equal((versions[^1].Id, versions[^1].Size), (node.CurrentVersionId!.Value, node.Size));
        Assert.Equal(versions.Sum(v => v.Size), (await t.Db.Drives.AsNoTracking().SingleAsync()).UsedBytes);
    }

    [DbFact]
    public async Task A_file_can_be_opened_while_an_editor_saves_it_again_and_again()
    {
        await using var t = await TestDatabase.CreateAsync();
        using var temp = new TempFolder();
        var store = Store(temp);
        var actor = Actor.Of((await t.AddUserAsync("Ada")).Id);
        var drive = await DriveService.MyDriveAsync(t.Db, actor.UserId!.Value);
        var file = (await FileService.UploadAsync(t.Db, store, actor, drive.Id, null, "notes.txt", Bytes("0"), source: "editor")).Value!.Id;

        // the saves of one editor are one version: its bytes are replaced and the old ones go
        var saving = Task.WhenAll(Enumerable.Range(1, 2).Select(async editor =>
        {
            for (var i = 1; i <= 40; i++)
            {
                await using var db = Open(t);
                Assert.Equal(WriteStatus.Written, (await FileService.WriteAsync(db, store, actor, file, Bytes(new string('x', (editor * 100) + i)), "editor", null, Window)).Status);
            }
        }));
        var missing = 0;
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            while (!saving.IsCompleted)
            {
                await using var db = Open(t);
                if (await FileService.OpenAsync(db, store, actor, file) is null)
                {
                    Interlocked.Increment(ref missing);
                }
            }
        }));
        await saving;

        Assert.Equal(0, missing);
        var version = await t.Db.NodeVersions.AsNoTracking().SingleAsync(v => v.NodeId == file);
        var node = await t.Db.Nodes.AsNoTracking().SingleAsync(n => n.Id == file);
        Assert.Equal((version.Id, version.Size), (node.CurrentVersionId!.Value, node.Size));
        Assert.Equal(version.Size, (await t.Db.Drives.AsNoTracking().SingleAsync()).UsedBytes);
        Assert.Equal(version.Sha256, Hash(store.PathOf(version.BlobId)));
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------

    private static BlobStore Store(TempFolder temp) => new(new DriveOptions { FilesDirectory = temp.Root });

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>A request of its own: its own DbContext on the test's database.</summary>
    private static MatDriveDb Open(TestDatabase t, IInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<MatDriveDb>();
        MatDriveDb.Use(options, t.Connection);
        return new MatDriveDb((interceptor is null ? options : options.AddInterceptors(interceptor)).Options);
    }

    /// <summary>Breaks every command that holds a text.</summary>
    private sealed class BreakAt(string text) : DbCommandInterceptor
    {
        public string Text { get; set; } = text;

        public bool On { get; set; } = true;

        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (On && command.CommandText.Contains(Text, StringComparison.Ordinal))
            {
                Count++;
                throw new IOException("The database went away.");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
