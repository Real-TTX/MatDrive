using System.IO.Compression;
using System.Text;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services.Files;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Tests;

/// <summary>
/// What requests left half-made before a node was added in one step: a node with the path "/", the beginning of every path of every drive, and a file without a
/// current version. Nothing that works on a subtree may take the drives of others in, and the housekeeping puts both right (<see cref="NodeRepair"/>).
/// </summary>
public sealed class NodeRepairTests : IAsyncLifetime
{
    private readonly TempFolder _temp = new();
    private TestDatabase _t = null!;
    private BlobStore _store = null!;
    private Actor _ada;
    private Actor _bob;
    private long _adas;
    private long _bobs;

    public async Task InitializeAsync()
    {
        if (TestDatabase.Admin is null)
        {
            return; // every test here is skipped
        }

        _t = await TestDatabase.CreateAsync();
        _store = new BlobStore(new DriveOptions { FilesDirectory = _temp.Root });
        _ada = Actor.Of((await _t.AddUserAsync("Ada")).Id);
        _bob = Actor.Of((await _t.AddUserAsync("Bob")).Id);
        _adas = (await DriveService.MyDriveAsync(_t.Db, _ada.UserId!.Value)).Id;
        _bobs = (await DriveService.MyDriveAsync(_t.Db, _bob.UserId!.Value)).Id;
    }

    public async Task DisposeAsync()
    {
        if (_t is not null)
        {
            await _t.DisposeAsync();
        }

        _temp.Dispose();
    }

    [DbFact]
    public async Task What_is_done_with_a_node_without_a_path_stays_with_that_node()
    {
        var secret = await FileAsync(_bob, _bobs, null, "secret.txt");
        var diary = await FileAsync(_ada, _adas, null, "diary.txt");
        var target = await FolderAsync(_ada, _adas, null, "Target");
        var lost = await FileAsync(_ada, _adas, null, "lost.txt");
        await LoseAsync(lost);
        var others = await OthersAsync(lost);

        // shown: the zip, the activity, and the search of a person it is shared with hold nothing of anybody else
        var zip = await FileService.ZipAsync(_t.Db, _store, _ada, [lost]);
        using (var archive = ZipFile.OpenRead(zip!.Value.Path))
        {
            Assert.Equal(["lost.txt"], archive.Entries.Select(e => e.FullName));
        }

        Assert.All((await ActivityLog.OfNodeAsync(_t.Db, _ada, lost, 100))!, a => Assert.Equal(lost, a.NodeId));
        var carl = await _t.AddUserAsync("Carl");
        _t.Db.NodeShares.Add(new NodeShare { NodeId = lost, UserId = carl.Id, Role = AccessRole.Viewer });
        await _t.Db.SaveChangesAsync();
        Assert.Empty(await NodeService.Visible(_t.Db, carl.Id).Where(n => n.Id != lost).ToListAsync());
        Assert.Equal(new[] { diary, target, lost }.Order(), (await NodeService.Visible(_t.Db, _ada.UserId!.Value).Select(n => n.Id).ToListAsync()).Order());

        // the trash and back
        Assert.Equal(1, await NodeService.TrashAsync(_t.Db, _ada, [lost]));
        Assert.Equal([lost], await _t.Db.Nodes.Where(n => n.InTrash).Select(n => n.Id).ToListAsync());
        Assert.Equal(1, await NodeService.RestoreAsync(_t.Db, _ada, [lost]));
        Assert.Equal(others, await OthersAsync(lost));

        // moved into another drive: only it, and it has its path then
        var team = (await DriveService.CreateSharedAsync(_t.Db, _ada.UserId!.Value, new DriveInput("Team", null, null))).Value!.Id;
        Assert.Equal(1, (await NodeService.MoveAsync(_t.Db, _ada, [lost], team, null)).Value);
        Assert.Equal($"/{lost}/", await PathAsync(lost));
        Assert.Equal(others, await OthersAsync(lost));

        // deleted for good: only it, with its own bytes
        await LoseAsync(lost);
        await NodeService.TrashAsync(_t.Db, _ada, [lost]);
        var blob = await BlobOfAsync(lost);
        Assert.Equal([blob], await NodeService.DeleteForeverAsync(_t.Db, _ada, [lost]));
        Assert.Equal(others, await OthersAsync(lost));
        Assert.False(await _t.Db.Nodes.AnyAsync(n => n.Id == lost));
        Assert.NotNull(await FileService.OpenAsync(_t.Db, _store, _bob, secret));
        Assert.NotNull(await FileService.OpenAsync(_t.Db, _store, _ada, diary));
    }

    [DbFact]
    public async Task The_trash_that_runs_out_takes_only_the_node_without_a_path()
    {
        await FileAsync(_bob, _bobs, null, "secret.txt");
        var lost = await FileAsync(_ada, _adas, null, "lost.txt");
        await _t.Db.Nodes.Where(n => n.Id == lost).ExecuteUpdateAsync(s => s.SetProperty(n => n.Path, NodeRepair.NoPath).SetProperty(n => n.InTrash, true)
            .SetProperty(n => n.TrashedDate, DateTime.UtcNow.AddYears(-1)));
        var others = await OthersAsync(lost);

        var cleaned = await DriveHousekeeping.CleanUpAsync(_t.Db, _store);

        Assert.Equal((1, 1), (cleaned.Items, cleaned.Repaired));
        Assert.Equal(others, await OthersAsync(lost));
        Assert.False(await _t.Db.Nodes.AnyAsync(n => n.Id == lost));
    }

    [DbFact]
    public async Task The_paths_are_put_right_with_everything_below()
    {
        // A › lost › inside › deep.txt: what was made in the folder without a path began its path at itself
        var a = await FolderAsync(_ada, _adas, null, "A");
        var lost = await FolderAsync(_ada, _adas, a, "lost");
        await LoseAsync(lost);
        _t.Db.ChangeTracker.Clear();
        var inside = await FolderAsync(_ada, _adas, lost, "inside");
        var deep = await FileAsync(_ada, _adas, inside, "deep.txt");
        Assert.Equal($"/{inside}/{deep}/", await PathAsync(deep));

        // the folder above went into the trash and could not take them along; at the top of Bob's drive lies another one
        await NodeService.TrashAsync(_t.Db, _ada, [a]);
        Assert.False(await _t.Db.Nodes.Where(n => n.Id == deep).Select(n => n.InTrash).SingleAsync());
        var top = await FolderAsync(_bob, _bobs, null, "top");
        await LoseAsync(top);
        var healthy = await FileAsync(_bob, _bobs, null, "healthy.txt");
        var before = await SeqAsync(healthy);

        Assert.Equal(4, await NodeRepair.PathsAsync(_t.Db));

        Assert.Equal([$"/{a}/{lost}/", $"/{a}/{lost}/{inside}/", $"/{a}/{lost}/{inside}/{deep}/", $"/{top}/"],
            [await PathAsync(lost), await PathAsync(inside), await PathAsync(deep), await PathAsync(top)]);
        Assert.Equal(new[] { a, lost, inside, deep }.Order(), (await _t.Db.Nodes.Where(n => n.InTrash).Select(n => n.Id).ToListAsync()).Order());
        Assert.Equal(before, await SeqAsync(healthy)); // nothing else was written, so the feed has nothing to tell of it
        Assert.True(await SeqAsync(top) > before);
        Assert.Equal(0, await NodeRepair.PathsAsync(_t.Db));

        // and the folder comes back whole
        _t.Db.ChangeTracker.Clear();
        await NodeService.RestoreAsync(_t.Db, _ada, [a]);
        Assert.False(await _t.Db.Nodes.AnyAsync(n => n.InTrash));
    }

    [DbFact]
    public async Task A_file_without_a_current_version_gets_its_newest_one_and_one_without_any_stays()
    {
        var half = await FileAsync(_ada, _adas, null, "half.txt");
        await FileService.WriteAsync(_t.Db, _store, _ada, half, Bytes("the second version"), "app");
        var empty = await FileAsync(_ada, _adas, null, "empty.txt");
        await _t.Db.Nodes.Where(n => n.Id == half || n.Id == empty).ExecuteUpdateAsync(s => s.SetProperty(n => n.CurrentVersionId, (long?)null).SetProperty(n => n.Size, 0)
            .SetProperty(n => n.TextContent, (string?)null));
        await _t.Db.NodeVersions.Where(v => v.NodeId == empty).ExecuteDeleteAsync();
        await _t.Db.Drives.Where(d => d.Id == _adas).ExecuteUpdateAsync(s => s.SetProperty(d => d.UsedBytes, 0));
        _t.Db.ChangeTracker.Clear();
        Assert.Null(await FileService.OpenAsync(_t.Db, _store, _ada, half));

        var cleaned = await DriveHousekeeping.CleanUpAsync(_t.Db, _store);

        Assert.Equal((0, 1, 1), (cleaned.Items, cleaned.Repaired, cleaned.WithoutContent));
        var content = await FileService.OpenAsync(_t.Db, _store, _ada, half);
        Assert.Equal("the second version", await File.ReadAllTextAsync(content!.PhysicalPath));
        Assert.Equal((2, 18L, "the second version"), (content.Version.Number, content.Node.Size, content.Node.TextContent));
        Assert.Equal(await _t.Db.NodeVersions.SumAsync(v => v.Size), await _t.Db.Drives.Where(d => d.Id == _adas).Select(d => d.UsedBytes).SingleAsync());

        // the one without a content is still there, and the next upload of its name fills it
        Assert.Equal(empty, (await FileService.UploadAsync(_t.Db, _store, _ada, _adas, null, "empty.txt", Bytes("now it is here"))).Value!.Id);
        Assert.NotNull(await FileService.OpenAsync(_t.Db, _store, _ada, empty));
        Assert.Equal((0, 0), await NodeRepair.ContentsAsync(_t.Db, _store));
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private async Task<long> FileAsync(Actor actor, long drive, long? folder, string name)
        => (await FileService.UploadAsync(_t.Db, _store, actor, drive, folder, name, Bytes(name))).Value!.Id;

    private async Task<long> FolderAsync(Actor actor, long drive, long? parent, string name) => (await NodeService.CreateFolderAsync(_t.Db, actor, drive, parent, name)).Value!.Id;

    /// <summary>As a request left it that broke off between the two writes of a new node.</summary>
    private async Task LoseAsync(long id)
    {
        await _t.Db.Nodes.Where(n => n.Id == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.Path, NodeRepair.NoPath));
        _t.Db.ChangeTracker.Clear();
    }

    private Task<string> PathAsync(long id) => _t.Db.Nodes.Where(n => n.Id == id).Select(n => n.Path).SingleAsync();

    private Task<long> SeqAsync(long id) => _t.Db.Nodes.Where(n => n.Id == id).Select(n => n.ChangeSeq).SingleAsync();

    private Task<Guid> BlobOfAsync(long id) => _t.Db.NodeVersions.Where(v => v.NodeId == id).Select(v => v.BlobId).SingleAsync();

    /// <summary>Every other node as it is: where it lies, whether it is in the trash, its number of the feed.</summary>
    private async Task<IReadOnlyList<(long Id, long Drive, string Path, bool InTrash, long Seq)>> OthersAsync(long except)
        => (await _t.Db.Nodes.AsNoTracking().Where(n => n.Id != except).OrderBy(n => n.Id).ToListAsync()).Select(n => (n.Id, n.DriveId, n.Path, n.InTrash, n.ChangeSeq)).ToList();
}
