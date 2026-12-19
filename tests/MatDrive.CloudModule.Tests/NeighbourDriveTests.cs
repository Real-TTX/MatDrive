using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using MatCloud.Modules;
using MatDrive.Api;
using MatDrive.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDrive.CloudModule.Tests;

/// <summary>My Drive for the module of another app (MatCloud.Modules 1.7, <see cref="ICloudDrive"/>): MatNote keeps the notes of a person as files there.</summary>
public sealed class NeighbourDriveTests
{
    [DbFact]
    public async Task A_neighbour_keeps_files_in_the_persons_own_drive_without_them()
    {
        await RunAsync(async (cloud, module, app) =>
        {
            var nele = cloud.Add(51, "Nele");
            var olaf = cloud.Add(52, "Olaf");
            cloud.Current = null; // nobody is in the browser, and Nele never opened the Drive

            // folders and files; a taken name names the item that has it, whatever its case
            var root = (await Do(d => d.CreateFolderAsync(null, "Notizen"))).Item!;
            Assert.Equal((true, null, "/Drive/drive/folder/" + root.Id), (root.IsFolder, root.ParentId, root.Url));
            var taken = await Do(d => d.CreateFolderAsync(null, "notizen"));
            Assert.Equal((CloudDriveFailure.NameTaken, root.Id), (taken.Failure, taken.Current!.Id));
            var file = (await Do(d => d.CreateFileAsync(root.Id, "Tone.md", Bytes("eins"), 4))).Item!;
            Assert.Equal((root.Id, 4L, "/Drive/drive/view/" + file.Id), (file.ParentId!.Value, file.Size, file.Url));
            Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("eins"u8)), file.Sha256);
            Assert.Equal(CloudDriveFailure.NameTaken, (await Do(d => d.CreateFileAsync(root.Id, "TONE.md", Bytes("x"), 1))).Failure);
            Assert.Equal(CloudDriveFailure.Refused, (await Do(d => d.CreateFileAsync(root.Id, "a/b.md", Bytes("x"), 1))).Failure);
            Assert.Equal(CloudDriveFailure.NotFound, (await Do(d => d.CreateFileAsync(4711, "x.md", Bytes("x"), 1))).Failure);

            // a write names the version it is based on
            var second = (await Do(d => d.WriteAsync(file.Id, file.ETag!, Bytes("zwei!"), 5))).Item!;
            Assert.NotEqual(file.ETag, second.ETag);
            var late = await Do(d => d.WriteAsync(file.Id, file.ETag!, Bytes("drei"), 4));
            Assert.Equal((CloudDriveFailure.Changed, second.ETag), (late.Failure, late.Current!.ETag));
            Assert.Equal("zwei!", await TextAsync(file.Id));

            // the versions name the app and the person; nothing of it is in "Recent"
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<MatDriveDb>();
                var versions = await db.NodeVersions.AsNoTracking().Where(v => v.NodeId == file.Id).ToListAsync();
                Assert.All(versions, v => Assert.Equal(("MatNote", "note", nele.Id), (v.Device, v.App, v.CreateUserId)));
                Assert.Equal(2, versions.Count);
                Assert.Empty(await db.NodeVisits.AsNoTracking().ToListAsync());
            }

            // rename, move, trash, back, for good
            var sub = (await Do(d => d.CreateFolderAsync(root.Id, "Bausteine"))).Item!;
            Assert.Equal("Ton.md", (await Do(d => d.RenameAsync(file.Id, "Ton.md"))).Item!.Name);
            Assert.Equal(sub.Id, (await Do(d => d.MoveAsync(file.Id, sub.Id))).Item!.ParentId);
            Assert.Equal(CloudDriveFailure.Refused, (await Do(d => d.MoveAsync(root.Id, sub.Id))).Failure);
            Assert.Equal(["Bausteine"], (await Do(d => d.ListAsync(root.Id)))!.Select(i => i.Name));
            Assert.Equal(CloudDriveFailure.Refused, await Do(d => d.DeleteAsync(file.Id)));
            Assert.True((await Do(d => d.TrashAsync(file.Id))).Item!.IsTrashed);
            Assert.Null(await Do(d => d.OpenReadAsync(file.Id)));
            Assert.Equal(CloudDriveFailure.NotFound, (await Do(d => d.WriteAsync(file.Id, second.ETag!, Bytes("x"), 1))).Failure);
            Assert.True((await Do(d => d.FindAsync(file.Id)))!.IsTrashed);
            Assert.False((await Do(d => d.RestoreAsync(file.Id))).Item!.IsTrashed);
            Assert.Equal("zwei!", await TextAsync(file.Id));
            await Do(d => d.TrashAsync(file.Id));
            Assert.Equal(CloudDriveFailure.None, await Do(d => d.DeleteAsync(file.Id)));
            Assert.Null(await Do(d => d.FindAsync(file.Id)));
            Assert.Equal(CloudDriveFailure.NotFound, await Do(d => d.DeleteAsync(file.Id)));
            Assert.Null(await Do(d => d.ListAsync(4711)));

            // the drive of another account is another one, and no id leads into it
            Assert.Empty((await As(olaf, d => d.ListAsync(null)))!);
            Assert.Null(await As(olaf, d => d.FindAsync(root.Id)));
            Assert.Null(await As(olaf, d => d.ListAsync(root.Id)));
            Assert.Equal(CloudDriveFailure.NotFound, (await As(olaf, d => d.TrashAsync(root.Id))).Failure);

            // only MatNote's module: a guest by its devices is none here
            using (var scope = app.Services.CreateScope())
            {
                Assert.Equal(["note"], module.DriveApps);
                Assert.All(DriveModule.Guests, guest => Assert.Null(module.DriveOf(scope.ServiceProvider, nele, guest)));
            }

            Task<T> Do<T>(Func<ICloudDrive, Task<T>> work) => As(nele, work);

            async Task<T> As<T>(CloudAccount account, Func<ICloudDrive, Task<T>> work)
            {
                using var scope = app.Services.CreateScope();
                return await work(module.DriveOf(scope.ServiceProvider, account, "note")!);
            }

            async Task<string> TextAsync(long id)
            {
                using var reader = new StreamReader((await Do(d => d.OpenReadAsync(id)))!);
                return await reader.ReadToEndAsync();
            }
        });
    }

    [DbFact]
    public async Task A_neighbour_hears_at_once_what_a_device_changes()
    {
        await RunAsync(async (cloud, module, app) =>
        {
            var pia = cloud.Add(61, "Pia");
            using var client = app.GetTestClient();
            using var scope = app.Services.CreateScope();
            var drive = module.DriveOf(scope.ServiceProvider, pia, "note")!;
            var folder = (await drive.CreateFolderAsync(null, "Notizen")).Item!;
            var start = await drive.ChangesAsync(string.Empty);
            Assert.Equal((folder.Id, false, false), (Assert.Single(start.Changes).Id, start.HasMore, start.IsReset));
            Assert.False(await drive.WaitAsync(start.Cursor, TimeSpan.Zero));

            var clock = Stopwatch.StartNew();
            var waiting = drive.WaitAsync(start.Cursor, TimeSpan.FromSeconds(45));
            cloud.Current = new Actor(pia.Id, false, 70, "PIA-PC", "drive");
            var made = (await (await client.PostAsync(AppApi.Files + $"?parentId={folder.Id}&name=Neu.md", new ByteArrayContent("# Neu"u8.ToArray()))).Content.ReadFromJsonAsync<AppItem>(AppApi.Json))!;
            Assert.True(await waiting);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
            Assert.Equal("Neu.md", (await drive.ChangesAsync(start.Cursor)).Changes.Single(c => c.Id == made.Id).Item!.Name);

            (await client.PostAsync(AppApi.Item(made.Id) + "/trash", null)).EnsureSuccessStatusCode();
            Assert.Null((await drive.ChangesAsync(start.Cursor)).Changes.Single(c => c.Id == made.Id).Item);
            Assert.True((await drive.ChangesAsync("99999999")).IsReset);
        });
    }

    private static async Task RunAsync(Func<FakeCloud, DriveModule, WebApplication, Task> test)
    {
        var connection = await TestDb.CreateAsync();
        var data = Directory.CreateTempSubdirectory("matdrive-module-").FullName;
        try
        {
            var cloud = new FakeCloud(connection, data);
            var module = new DriveModule();
            await using var app = await cloud.StartAsync(module);
            await test(cloud, module, app);
        }
        finally
        {
            await TestDb.DropAsync(connection);
            Directory.Delete(data, recursive: true);
        }
    }

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));
}
