using System.Net;
using System.Net.Http.Json;
using System.Text;
using MatCloud.Modules;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Services.Files;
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
            Assert.Equal(("Bericht.docx", 4L, true), (info.Name, info.Size, info.CanWrite));
            Assert.Matches("^\"[0-9a-f]{64}\"$", info.ETag);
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

                // "New" › "Neues Dokument": an empty file with a free name in the folder, opened in the app that writes it
                Assert.Equal([new MatDrive.Hosting.FileCreator("office.text", "Neues Dokument", "docx", "file-doc")], await openers.CreatorsAsync());
                var askedDb = asked.ServiceProvider.GetRequiredService<MatDriveDb>();
                var drive = await DriveService.MyDriveAsync(askedDb, anna.Id);
                var first = await FileService.CreateEmptyAsync(askedDb, asked.ServiceProvider.GetRequiredService<BlobStore>(), MatDrive.Services.Files.Actor.Of(anna.Id), drive.Id, null, "Neues Dokument.docx");
                var second = await FileService.CreateEmptyAsync(askedDb, asked.ServiceProvider.GetRequiredService<BlobStore>(), MatDrive.Services.Files.Actor.Of(anna.Id), drive.Id, null, "Neues Dokument.docx");
                Assert.Equal(("Neues Dokument.docx", "Neues Dokument (2).docx", 0L), (first.Value!.Name, second.Value!.Name, first.Value.Size));
                Assert.Equal($"/Office/Open?file=drive-{first.Value.Id}-{anna.Id}", await openers.OpenUrlAsync(first.Value.Id, first.Value.Name, "office.text"));
                Assert.True((await FileService.CreateEmptyAsync(askedDb, asked.ServiceProvider.GetRequiredService<BlobStore>(), MatDrive.Services.Files.Actor.Of(ben.Id), drive.Id, null, "X.docx")).NotAllowed);
            }

            // a shared drive: its members open its files with their role – a viewer reads, an editor saves
            var store = scope.ServiceProvider.GetRequiredService<BlobStore>();
            await MatDrive.Services.PeopleService.EnsureAsync(db, new MatDrive.Hosting.DrivePerson(ben.Id, "Ben", "ben@example.com", true));
            var team = (await DriveService.CreateSharedAsync(db, anna.Id, new DriveInput("Team", null, null))).Value!;
            var membership = new DriveMember { DriveId = team.Id, UserId = ben.Id, Role = AccessRole.Viewer };
            db.DriveMembers.Add(membership);
            await db.SaveChangesAsync();
            var (_, plan, _) = await FileService.CreateAsync(db, store, MatDrive.Services.Files.Actor.Of(anna.Id), team.Id, null, "Plan.xlsx",
                new MemoryStream(Encoding.UTF8.GetBytes("plan")), "upload");
            var planId = plan!.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var asBen = new Actor(ben.Id, false);
            var benSees = (await source.InfoAsync(asBen, planId, CancellationToken.None))!;
            Assert.Equal(("Team", $"/Drive/drive/shared-drive/{team.Id}", false), (benSees.Place, benSees.PlaceUrl, benSees.CanWrite));
            var refused = await source.SaveAsync(asBen, planId, new MemoryStream(Encoding.UTF8.GetBytes("ben")), benSees.ETag, "office", CancellationToken.None);
            Assert.False(refused.Ok || refused.IsConflict || refused.NotFound);
            membership.Role = AccessRole.Editor;
            await db.SaveChangesAsync();
            var byBen = await source.SaveAsync(asBen, planId, new MemoryStream(Encoding.UTF8.GetBytes("ben")), benSees.ETag, "office", CancellationToken.None);
            Assert.True(byBen.Ok, byBen.Error);
            Assert.True((await source.InfoAsync(asBen, planId, CancellationToken.None))!.CanWrite);

            // a file shared with Ben alone: found under "shared with me", to read
            db.NodeShares.Add(new NodeShare { NodeId = report.Id, UserId = ben.Id, Role = AccessRole.Viewer });
            await db.SaveChangesAsync();
            var shared = (await source.InfoAsync(asBen, id, CancellationToken.None))!;
            Assert.Equal(("/Drive/drive/shared", false), (shared.PlaceUrl, shared.CanWrite));

            // the start page of an editor (MatCloud.Modules 1.6): the person's files of its kinds, opened or changed last first, with where they are
            var annaFiles = await source.FilesAsync(browser, new CloudFileQuery(["docx", "xlsx"]), CancellationToken.None);
            Assert.All(annaFiles, f => Assert.Matches(@"\.(docx|xlsx)$", f.Name));
            Assert.Contains(annaFiles, f => f.Name == "Plan.xlsx" && f.Place == "Team");
            Assert.Contains(annaFiles, f => f.Ref == new CloudFileRef("drive", id) && f.Place == MatDrive.Localization.Text.T("Drive.My"));
            Assert.DoesNotContain(annaFiles, f => f.Name == "Notiz.txt");
            Assert.Equal(annaFiles.OrderByDescending(f => f.LastUsed).Select(f => f.Ref), annaFiles.Select(f => f.Ref));
            Assert.Equal(["Plan.xlsx"], (await source.FilesAsync(browser, new CloudFileQuery(["docx", "xlsx"], " pla "), CancellationToken.None)).Select(f => f.Name));
            Assert.Single(await source.FilesAsync(browser, new CloudFileQuery(["docx", "xlsx"], Limit: 1), CancellationToken.None));
            Assert.Empty(await source.FilesAsync(browser, new CloudFileQuery(["docx"], "100%_"), CancellationToken.None));
            Assert.Empty(await source.FilesAsync(browser, new CloudFileQuery([]), CancellationToken.None));
            Assert.Empty(await source.FilesAsync(browser with { DeviceId = 60, App = "write" }, new CloudFileQuery(["docx"]), CancellationToken.None));

            // Ben sees what was shared with him and the team's plan, never Anna's other files
            var benFiles = await source.FilesAsync(asBen, new CloudFileQuery(["docx", "xlsx", "txt"]), CancellationToken.None);
            Assert.Contains(benFiles, f => f.Ref == new CloudFileRef("drive", id) && f.Place!.StartsWith(MatDrive.Localization.Text.T("Drive.SharedWithMe"), StringComparison.Ordinal));
            Assert.Contains(benFiles, f => f.Name == "Plan.xlsx");
            Assert.DoesNotContain(benFiles, f => f.Name == "Notiz.txt");

            // a file opened just now comes first
            await NodeService.VisitAsync(db, anna.Id, plan.Id);
            Assert.Equal("Plan.xlsx", (await source.FilesAsync(browser, new CloudFileQuery(["docx", "xlsx"]), CancellationToken.None))[0].Name);

            // the place of a new file: the top of My Drive; a new document lands there with a free name
            var home = (await source.HomeAsync(browser, CancellationToken.None))!;
            Assert.Equal((new CloudFileRef("drive", "my"), MatDrive.Localization.Text.T("Drive.My"), "/Drive/drive"), (home.Ref, home.Name, home.Url));
            Assert.Null(await source.HomeAsync(browser with { DeviceId = 60, App = "write" }, CancellationToken.None));
            var made = await source.CreateAsync(browser, home.Ref.Id, "Bericht.docx", new MemoryStream(Encoding.UTF8.GetBytes("neu")), "office", CancellationToken.None);
            Assert.True(made.Ok, made.Error);
            Assert.Equal((MatDrive.Localization.Text.T("Drive.My"), "/Drive/drive"), (made.Saved!.Place, made.Saved.PlaceUrl));
            Assert.Matches(@"^Bericht \(\d\)\.docx$", made.Saved.Name);

            // a person who never came to the Drive: no files, but a new document makes their drive
            var cleo = cloud.Add(9, "Cleo");
            var asCleo = new Actor(cleo.Id, false);
            Assert.Empty(await source.FilesAsync(asCleo, new CloudFileQuery(["docx"]), CancellationToken.None));
            cloud.Current = asCleo;
            using (var cleoScope = app.Services.CreateScope())
            {
                var cleoSource = ((ICloudModule)module).FileSource(cleoScope.ServiceProvider)!;
                var first = await cleoSource.CreateAsync(asCleo, DriveFileSource.HomeId, "Neues Dokument.docx", new MemoryStream(), "office", CancellationToken.None);
                Assert.True(first.Ok, first.Error);
                Assert.Equal(["Neues Dokument.docx"], (await cleoSource.FilesAsync(asCleo, new CloudFileQuery(["docx"]), CancellationToken.None)).Select(f => f.Name));

                // never as someone else: the host's person in the browser must be the actor
                Assert.True((await cleoSource.CreateAsync(new Actor(77, false), DriveFileSource.HomeId, "X.docx", new MemoryStream(), "office", CancellationToken.None)).NotFound);
            }

            cloud.Current = browser;
            using var open = await client.GetAsync($"/Drive/drive/open/{report.Id}");
            Assert.Equal(HttpStatusCode.Redirect, open.StatusCode);
            Assert.Equal($"/Office/Open?file=drive-{report.Id}-{anna.Id}", open.Headers.Location!.OriginalString);

            // Ben opens what was shared with him, not what was not (Anna's note); a file no module opens goes to its page
            cloud.Current = new Actor(ben.Id, false);
            Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync($"/Drive/drive/open/{report.Id}")).StatusCode);
            var noteId = (await note.Content.ReadFromJsonAsync<AppItem>(AppApi.Json))!.Id;
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Drive/drive/open/{noteId}")).StatusCode);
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
