using System.Net;
using System.Net.Http.Json;
using System.Text;
using MatCloud.Modules;
using MatDrive.Api;
using MatDrive.Data;
using Actor = MatCloud.Modules.Actor;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDrive.CloudModule.Tests;

/// <summary>
/// The Drive as a file source of MatCloud (MatCloud.Modules 1.3, MatCloud docs/OFFICE-IN-MATCLOUD.md): the files of the person's drive for other modules' handlers,
/// saves with If-Match recorded as the handler's app, and the list that opens a file in the app MatCloud names.
/// </summary>
public sealed class DriveFilesTests
{
    [DbFact]
    public async Task The_Drive_offers_its_files_to_the_other_modules_and_opens_them_where_MatCloud_says()
    {
        var connection = await TestDb.CreateAsync();
        var data = Directory.CreateTempSubdirectory("matdrive-module-").FullName;
        try
        {
            var cloud = new FakeCloud(connection, data);
            var anna = cloud.Add(7, "Anna");
            var ben = cloud.Add(8, "Ben");
            var module = new DriveModule();
            await using var app = await cloud.StartAsync(module);
            using var client = app.GetTestClient();

            // Anna's Word file and a note, through the API for apps
            cloud.Current = new Actor(anna.Id, false, 60, "ANNA-PC", "drive");
            using var created = await client.PostAsync(AppApi.Files + "?name=Bericht.docx", new ByteArrayContent(Encoding.UTF8.GetBytes("eins")));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var report = (await created.Content.ReadFromJsonAsync<AppItem>(AppApi.Json))!;
            using var note = await client.PostAsync(AppApi.Files + "?name=Notiz.txt", new ByteArrayContent(Encoding.UTF8.GetBytes("text")));
            Assert.Equal(HttpStatusCode.Created, note.StatusCode);

            using var scope = app.Services.CreateScope();
            var source = ((ICloudModule)module).FileSource(scope.ServiceProvider)!;
            var browser = new Actor(anna.Id, false);
            var id = report.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

            // what MatCloud reads: name, size, the ETag of the version, where it is
            var info = (await source.InfoAsync(browser, id, CancellationToken.None))!;
            Assert.Equal(("Bericht.docx", 4L, report.ETag), (info.Name, info.Size, info.ETag));
            Assert.Equal(new CloudFileRef("drive", id), info.Ref);
            Assert.Equal("/Drive/drive", info.PlaceUrl);
            await using (var read = (await source.OpenReadAsync(browser, id, CancellationToken.None))!)
            {
                Assert.Equal("eins", await new StreamReader(read).ReadToEndAsync());
            }

            // another person, a device or nonsense: nothing
            Assert.Null(await source.InfoAsync(new Actor(ben.Id, false), id, CancellationToken.None));
            Assert.Null(await source.InfoAsync(browser with { DeviceId = 60, App = "write" }, id, CancellationToken.None));
            Assert.Null(await source.InfoAsync(browser, "abc", CancellationToken.None));

            // a save names its version: a new version recorded as the handler's app, then a stale one is a conflict with the file as it is now
            var saved = await source.SaveAsync(browser, id, new MemoryStream(Encoding.UTF8.GetBytes("zwei")), info.ETag, "office", CancellationToken.None);
            Assert.True(saved.Ok, saved.Error);
            Assert.NotEqual(info.ETag, saved.Saved!.ETag);
            var db = scope.ServiceProvider.GetRequiredService<MatDriveDb>();
            Assert.Equal("office", (await db.NodeVersions.AsNoTracking().OrderByDescending(v => v.Id).FirstAsync(v => v.NodeId == report.Id)).App);
            var stale = await source.SaveAsync(browser, id, new MemoryStream(Encoding.UTF8.GetBytes("drei")), info.ETag, "office", CancellationToken.None);
            Assert.True(stale.IsConflict);
            Assert.Equal(saved.Saved.ETag, stale.Current!.ETag);

            // a copy next to it takes a free name
            var copy = await source.CreateAsync(browser, id, "Bericht.docx", new MemoryStream(Encoding.UTF8.GetBytes("drei")), "office", CancellationToken.None);
            Assert.True(copy.Ok, copy.Error);
            Assert.NotEqual("Bericht.docx", copy.Saved!.Name);

            // the list: a Word file names MatCloud's app and opens there on a click; a note keeps MatDrive's preview
            cloud.Current = browser;
            using (var asked = app.Services.CreateScope())
            {
                var openers = asked.ServiceProvider.GetRequiredService<MatDrive.Hosting.IFileOpeners>();
                Assert.Equal([new MatDrive.Hosting.FileOpener("office.text", "Texte", "file-doc", 10)], await openers.ForAsync("Bericht.DOCX"));
                Assert.Empty(await openers.ForAsync("Notiz.txt"));
            }

            using var open = await client.GetAsync($"/Drive/drive/open/{report.Id}");
            Assert.Equal(HttpStatusCode.Redirect, open.StatusCode);
            Assert.Equal($"/Office/Open?file=drive-{report.Id}-{anna.Id}", open.Headers.Location!.OriginalString);

            // Ben may not open Anna's file; a file no module opens goes to its page
            cloud.Current = new Actor(ben.Id, false);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Drive/drive/open/{report.Id}")).StatusCode);
            cloud.Current = browser;
            cloud.Handlers.Clear();
            using var none = await client.GetAsync($"/Drive/drive/open/{report.Id}");
            Assert.Equal($"/Drive/drive/item/{report.Id}", none.Headers.Location!.OriginalString);
        }
        finally
        {
            await TestDb.DropAsync(connection);
            Directory.Delete(data, recursive: true);
        }
    }
}
