using System.Text;
using MatDrive.Hosting;
using MatDrive.Services.Files;

namespace MatDrive.Tests;

/// <summary>The live list (ported from MatCloud's /Drive): every change of a drive changes its state, which the explorer waits for (<c>/live/drive/revision</c>).</summary>
public sealed class LiveListTests
{
    [DbFact]
    public async Task Every_change_of_a_drive_changes_its_state_and_only_its_people_see_it()
    {
        await using var t = await TestDatabase.CreateAsync();
        var ada = await t.AddUserAsync("Ada");
        var bob = await t.AddUserAsync("Bob");
        using var temp = new TempFolder();
        var store = new BlobStore(new DriveOptions { FilesDirectory = temp.Root });
        var drive = await DriveService.MyDriveAsync(t.Db, ada.Id);
        var actor = Actor.Of(ada.Id);

        var states = new List<string?> { await NodeService.StateOfAsync(t.Db, ada.Id, drive.Id) };
        var file = (await FileService.UploadAsync(t.Db, store, actor, drive.Id, null, "a.txt", new MemoryStream(Encoding.UTF8.GetBytes("1")))).Value!;
        states.Add(await NodeService.StateOfAsync(t.Db, ada.Id, drive.Id));
        await FileService.WriteAsync(t.Db, store, actor, file.Id, new MemoryStream(Encoding.UTF8.GetBytes("22")), "app");
        states.Add(await NodeService.StateOfAsync(t.Db, ada.Id, drive.Id));
        await NodeService.RenameAsync(t.Db, actor, file.Id, "b.txt");
        states.Add(await NodeService.StateOfAsync(t.Db, ada.Id, drive.Id));
        await NodeService.TrashAsync(t.Db, actor, [file.Id]);
        states.Add(await NodeService.StateOfAsync(t.Db, ada.Id, drive.Id));
        await NodeService.DeleteForeverAsync(t.Db, actor, [file.Id]);
        states.Add(await NodeService.StateOfAsync(t.Db, ada.Id, drive.Id));

        Assert.All(states, s => Assert.NotNull(s));
        Assert.All(states.Zip(states.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
        Assert.Null(await NodeService.StateOfAsync(t.Db, bob.Id, drive.Id));
    }
}
