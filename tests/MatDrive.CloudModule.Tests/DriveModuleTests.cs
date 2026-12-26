using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using MatCloud.Modules;
using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Services.Files;
using Actor = MatCloud.Modules.Actor;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDrive.CloudModule.Tests;

/// <summary>
/// The adapter of MatDrive for MatCloud against a fake of MatCloud's host services and a throwaway PostgreSQL: MatCloud's old Drive moves in with its ids, its
/// ETags and its bytes as hard links; the API for apps answers behind the device guard, for the app and its guests; usage and erasure are MatDrive's; the adapter
/// references nothing of MatCloud but the contract.
/// </summary>
public sealed class DriveModuleTests
{
    [Fact]
    public void The_adapter_references_nothing_of_MatCloud_but_the_contract()
    {
        var references = typeof(DriveModule).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.Contains("MatCloud.Modules", references);
        Assert.Contains("MatDrive.Web", references);
        Assert.DoesNotContain(references, r => r.StartsWith("MatCloud", StringComparison.Ordinal) && r != "MatCloud.Modules");
        Assert.Equal(ModuleSdk.Major, typeof(DriveModule).Assembly.GetReferencedAssemblies().Single(a => a.Name == "MatCloud.Modules").Version!.Major);

        var module = new DriveModule();
        Assert.Equal(("drive", "/Drive", "folder"), (module.AppId, module.Home, module.Icon));
        Assert.Equal(["write", "calc", "show", "sync", "pdf", "matnote", "shred", "data", "pixel"], module.GuestApps);
        Assert.Empty(((ICloudModule)module).ReadingGuestApps);
        Assert.All(module.Stylesheets, s => Assert.StartsWith("/_content/MatDrive.Web/", s, StringComparison.Ordinal));
    }

    [DbFact]
    public async Task The_old_Drive_moves_in_with_its_ids_its_ETags_and_its_bytes_linked_and_only_once()
    {
        var connection = await TestDb.CreateAsync();
        var data = Directory.CreateTempSubdirectory("matdrive-module-").FullName;
        try
        {
            var cloud = new FakeCloud(connection, data);
            var anna = cloud.Add(7, "Anna");
            cloud.Add(8, "Bert");
            var (sha1, sha2) = await OldDriveAsync(cloud);

            await using (var app = await cloud.StartAsync(new DriveModule()))
            {
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<MatDriveDb>();
                var nodes = await db.Nodes.AsNoTracking().OrderBy(n => n.Id).ToListAsync();
                Assert.Equal([100L, 101L, 102L], nodes.Select(n => n.Id));
                Assert.All(nodes, n => Assert.Equal(anna.Id, n.OwnerId));
                var file = nodes.Single(n => n.Id == 101);
                Assert.Equal(("/100/101/", 1001L, 100L), (file.Path, file.CurrentVersionId!.Value, file.ParentId!.Value));
                Assert.True(nodes.Single(n => n.Id == 102).InTrash);
                Assert.Equal("Hallo zusammen", file.TextContent);

                var versions = await db.NodeVersions.AsNoTracking().OrderBy(v => v.Id).ToListAsync();
                Assert.Equal([1000L, 1001L], versions.Select(v => v.Id));
                Assert.Equal(((string?)null, (string?)null, "upload"), (versions[0].Device, versions[0].App, versions[0].Source));
                Assert.Equal(("ANNA-PC", "write", "app"), (versions[1].Device, versions[1].App, versions[1].Source));

                // the bytes: in MatDrive's store, the same content as the old blob, no copy (a hard link where the file system can)
                var store = scope.ServiceProvider.GetRequiredService<BlobStore>();
                Assert.StartsWith(Path.Combine(data, "drive", "files"), store.PathOf(versions[1].BlobId), StringComparison.Ordinal);
                Assert.Equal("Hallo zusammen", await File.ReadAllTextAsync(store.PathOf(versions[1].BlobId)));
                var import = await db.Imports.AsNoTracking().SingleAsync();
                Assert.Equal((3, 2, 0, 0), (import.Nodes, import.Versions, import.Copied, import.Missing));

                Assert.Equal(5000L, (await db.People.AsNoTracking().SingleAsync(p => p.Id == anna.Id)).QuotaBytes);
                Assert.Single(await db.NodeStars.AsNoTracking().Where(s => s.UserId == anna.Id && s.NodeId == 101).ToListAsync());
                Assert.Equal("write", (await db.NodeVisits.AsNoTracking().SingleAsync()).App);
                Assert.Equal(0, (await db.Settings.AsNoTracking().SingleAsync()).VersionDays);

                // a device of ThixWrite opens the document: the same id, the same ETag as before the move
                cloud.Current = new Actor(anna.Id, false, 55, "ANNA-PC", "write") { GuestOf = ["drive"] };
                using var client = app.GetTestClient();
                using var open = await client.GetAsync(AppApi.Content(101));
                Assert.Equal(HttpStatusCode.OK, open.StatusCode);
                Assert.Equal("\"1001\"", open.Headers.ETag!.Tag);
                Assert.Equal("Hallo zusammen", await open.Content.ReadAsStringAsync());

                // and saves on it: a new version with a new id past the old ones
                using var save = new HttpRequestMessage(HttpMethod.Put, AppApi.Content(101)) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("neu")) };
                save.Headers.TryAddWithoutValidation("If-Match", "\"1001\"");
                using var saved = await client.SendAsync(save);
                Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
                var item = (await saved.Content.ReadFromJsonAsync<AppItem>(AppApi.Json))!;
                Assert.Equal((3, "ANNA-PC"), (item.Version, item.ModifiedBy));
                Assert.True(long.Parse(item.ETag!.Trim('"'), System.Globalization.CultureInfo.InvariantCulture) > 1001);

                // a new folder of another person gets an id past the old ones too
                cloud.Current = new Actor(8, false, 56, "BERT-PC", "drive");
                var folder = (await (await client.PostAsJsonAsync(AppApi.Folders, new AppFolderRequest(null, "Neu"), AppApi.Json)).Content.ReadFromJsonAsync<AppItem>(AppApi.Json))!;
                Assert.True(folder.Id > 102);
            }

            // a second start moves nothing again
            await using (var again = await cloud.StartAsync(new DriveModule()))
            {
                using var scope = again.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<MatDriveDb>();
                Assert.Single(await db.Imports.AsNoTracking().ToListAsync());
                Assert.Equal(3, await db.NodeVersions.AsNoTracking().CountAsync(v => v.NodeId == 101));
            }

            Assert.True(File.Exists(Path.Combine(data, "drive", "blobs", sha1[..2], sha1[2..4], sha1)), "the old blobs stay where they are");
            Assert.NotNull(sha2);
        }
        finally
        {
            await TestDb.DropAsync(connection);
            Directory.Delete(data, recursive: true);
        }
    }

    [DbFact]
    public async Task The_API_answers_the_app_and_its_guests_only_and_usage_and_erasure_are_MatDrives()
    {
        var connection = await TestDb.CreateAsync();
        var data = Directory.CreateTempSubdirectory("matdrive-module-").FullName;
        try
        {
            var cloud = new FakeCloud(connection, data);
            var cleo = cloud.Add(9, "Cleo");
            var module = new DriveModule();
            await using var app = await cloud.StartAsync(module);
            using var client = app.GetTestClient();

            foreach (var (app2, expected) in new[] { ("drive", HttpStatusCode.Created), ("pdf", HttpStatusCode.Created), ("matnote", HttpStatusCode.Created), ("shred", HttpStatusCode.Created), ("data", HttpStatusCode.Created), ("pixel", HttpStatusCode.Created), ("clip", HttpStatusCode.Forbidden) })
            {
                cloud.Current = new Actor(cleo.Id, false, 60, "CLEO-PC", app2);
                using var response = await client.PostAsync(AppApi.Files + "?name=" + app2 + ".txt", new ByteArrayContent(Encoding.UTF8.GetBytes("12345")));
                Assert.Equal(expected, response.StatusCode);
            }

            // switched off: the guard says 403 to the devices, the endpoints of the pages 404
            cloud.Enabled = false;
            cloud.Current = new Actor(cleo.Id, false, 60, "CLEO-PC", "drive");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(AppApi.Items)).StatusCode);
            cloud.Current = new Actor(cleo.Id, false);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Drive/live/drive/drives")).StatusCode);
            cloud.Enabled = true;

            // the old addresses lead to MatDrive's pages
            using var redirect = await client.GetAsync("/Drive/Item?id=5");
            Assert.Equal("/Drive/drive/item/5", redirect.Headers.Location!.OriginalString);

            using var scope = app.Services.CreateScope();
            var usage = await module.UsageAsync(scope.ServiceProvider, cleo.Id, CancellationToken.None);
            Assert.Equal((6L, 30L), (usage.Items, usage.Bytes)); // one file of five bytes for each app that may
            Assert.Equal(6L, (await module.TotalUsageAsync(scope.ServiceProvider, CancellationToken.None)).Items);

            await module.DeleteDataAsync(scope.ServiceProvider, cleo.Id, CancellationToken.None);
            var db = scope.ServiceProvider.GetRequiredService<MatDriveDb>();
            Assert.Empty(await db.Nodes.AsNoTracking().ToListAsync());
            Assert.False(await db.People.AsNoTracking().AnyAsync(p => p.Id == cleo.Id));
            Assert.True(await module.MaintainAsync(scope.ServiceProvider, CancellationToken.None) >= 0);
        }
        finally
        {
            await TestDb.DropAsync(connection);
            Directory.Delete(data, recursive: true);
        }
    }

    [DbFact]
    public async Task The_links_of_a_Markdown_file_lead_to_MatClouds_addresses()
    {
        var connection = await TestDb.CreateAsync();
        var data = Directory.CreateTempSubdirectory("matdrive-module-").FullName;
        try
        {
            var cloud = new FakeCloud(connection, data);
            var fay = cloud.Add(31, "Fay");
            await using var app = await cloud.StartAsync(new DriveModule());
            using var client = app.GetTestClient();
            cloud.Current = new Actor(fay.Id, false, 70, "FAY-PC", "matnote");
            async Task<AppItem> AddAsync(string name, string text)
                => (await (await client.PostAsync(AppApi.Files + "?name=" + name, new ByteArrayContent(Encoding.UTF8.GetBytes(text)))).Content.ReadFromJsonAsync<AppItem>(AppApi.Json))!;
            var tone = await AddAsync("Tone.md", "x");
            var main = await AddAsync("Main.md", "# Main\n\n[tone](Tone.md) <b>x</b>");

            cloud.Current = new Actor(fay.Id, false);
            var answer = await client.GetStringAsync($"/Drive/live/drive/view/{main.Id}");
            Assert.Contains($"/Drive/drive/view/{tone.Id}", answer);
            Assert.DoesNotContain("<b>", System.Text.Json.JsonDocument.Parse(answer).RootElement.GetProperty("html").GetString());
        }
        finally
        {
            await TestDb.DropAsync(connection);
            Directory.Delete(data, recursive: true);
        }
    }

    [DbFact]
    public async Task Sharing_is_for_MatDrives_own_devices_finds_people_by_their_sign_in_name_and_names_MatClouds_addresses()
    {
        var connection = await TestDb.CreateAsync();
        var data = Directory.CreateTempSubdirectory("matdrive-module-").FullName;
        try
        {
            var cloud = new FakeCloud(connection, data);
            var dora = cloud.Add(21, "Dora");
            var emil = cloud.Add(22, "Emil");
            var module = new DriveModule();
            await using var app = await cloud.StartAsync(module);
            using var client = app.GetTestClient();

            cloud.Current = new Actor(dora.Id, false, 70, "DORA-PC", "drive");
            using var created = await client.PostAsync(AppApi.Folders, JsonContent.Create(new AppFolderRequest(null, "Urlaub"), options: AppApi.Json));
            var folder = (await created.Content.ReadFromJsonAsync<AppItem>(AppApi.Json))!;

            // the addresses are MatCloud's: its public address and /Drive
            var item = (await client.GetFromJsonAsync<AppItem>(AppApi.Item(folder.Id), AppApi.Json))!;
            Assert.Equal($"https://cloud.example.com/Drive/drive/folder/{folder.Id}", item.WebUrl);
            using (var link = await client.PostAsync(AppApi.Links(folder.Id), JsonContent.Create(new AppLinkRequest("geheim1"), options: AppApi.Json)))
            {
                Assert.Equal(HttpStatusCode.Created, link.StatusCode);
                Assert.Matches("^https://cloud\\.example\\.com/Drive/l/[0-9a-f]{32}$", (await link.Content.ReadFromJsonAsync<AppLink>(AppApi.Json))!.Url);
            }

            // a person by the sign-in name; nobody of that name: 404
            using (var person = await client.PostAsync(AppApi.People(folder.Id), JsonContent.Create(new AppShareRequest(emil.SignInName, AppShareRole.Editor), options: AppApi.Json)))
            {
                Assert.Equal(HttpStatusCode.Created, person.StatusCode);
                Assert.Equal(("Emil", AppShareRole.Editor), (await person.Content.ReadFromJsonAsync<AppSharePerson>(AppApi.Json)) is { } p ? (p.Name, p.Role) : default);
            }

            using (var nobody = await client.PostAsync(AppApi.People(folder.Id), JsonContent.Create(new AppShareRequest("niemand@example.com"), options: AppApi.Json)))
            {
                Assert.Equal(HttpStatusCode.NotFound, nobody.StatusCode);
            }

            var shares = (await client.GetFromJsonAsync<AppShares>(AppApi.Shares(folder.Id), AppApi.Json))!;
            Assert.Equal((1, 1, item.WebUrl), (shares.Links.Count, shares.People.Count, shares.WebUrl));

            // an office app (a guest of the Drive) opens and saves, it does not share; another app does not get in at all
            foreach (var guest in new[] { "write", "clip" })
            {
                cloud.Current = new Actor(dora.Id, false, 71, "DORA-PC", guest);
                Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(AppApi.Shares(folder.Id))).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(AppApi.Links(folder.Id), JsonContent.Create(new AppLinkRequest(), options: AppApi.Json))).StatusCode);
            }

            cloud.Current = new Actor(dora.Id, false, 71, "DORA-PC", "write");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(AppApi.Item(folder.Id))).StatusCode);

            // Emil's device: Dora's folder is not in his drive
            cloud.Current = new Actor(emil.Id, false, 72, "EMIL-PC", "drive");
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(AppApi.Shares(folder.Id))).StatusCode);

            // the pages of a link find the passwords of links in MatCloud too
            Assert.NotNull(app.Services.GetService<MatDrive.Services.PasswordService>());

            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MatDriveDb>();
            Assert.Contains(await db.Activities.AsNoTracking().Where(a => a.UserId == dora.Id && a.Action == "share").Select(a => a.Detail).ToListAsync(),
                d => d == "Emil · Editor · DORA-PC");
        }
        finally
        {
            await TestDb.DropAsync(connection);
            Directory.Delete(data, recursive: true);
        }
    }

    /// <summary>MatCloud's old Drive as its migration made it (the columns the move reads), with Anna's drive: a folder, a document with two versions, an item in the trash.</summary>
    private static async Task<(string Sha1, string Sha2)> OldDriveAsync(FakeCloud cloud)
    {
        var v1 = Encoding.UTF8.GetBytes("Hallo");
        var v2 = Encoding.UTF8.GetBytes("Hallo zusammen");
        var sha1 = Convert.ToHexStringLower(SHA256.HashData(v1));
        var sha2 = Convert.ToHexStringLower(SHA256.HashData(v2));
        foreach (var (sha, bytes) in new[] { (sha1, v1), (sha2, v2) })
        {
            var path = Path.Combine(cloud.DirectoryOf("drive"), "blobs", sha[..2], sha[2..4], sha);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes);
        }

        await TestDb.ExecuteAsync(cloud.ConnectionString, $"""
            CREATE TABLE "DriveSpace" ("Id" bigint PRIMARY KEY, "Kind" integer NOT NULL, "OwnerUserId" bigint, "QuotaBytes" bigint, "UpdateState" smallint NOT NULL);
            CREATE TABLE "DriveNode" ("Id" bigint PRIMARY KEY, "DriveId" bigint NOT NULL, "ParentId" bigint, "Kind" integer NOT NULL, "Name" varchar(255) NOT NULL,
                "Path" varchar(2000) NOT NULL, "Size" bigint NOT NULL, "ContentType" varchar(200), "CurrentVersionId" bigint, "ModifiedDate" timestamptz NOT NULL,
                "TrashedDate" timestamptz, "InTrash" boolean NOT NULL, "CreateDate" timestamptz NOT NULL, "UpdateState" smallint NOT NULL);
            CREATE TABLE "DriveNodeVersion" ("Id" bigint PRIMARY KEY, "NodeId" bigint NOT NULL, "Number" integer NOT NULL, "Sha256" varchar(64) NOT NULL, "Size" bigint NOT NULL,
                "ContentType" varchar(200), "Source" varchar(100), "App" varchar(32), "CreateDate" timestamptz NOT NULL);
            CREATE TABLE "DriveStar" ("Id" bigint PRIMARY KEY, "UserId" bigint NOT NULL, "NodeId" bigint NOT NULL);
            CREATE TABLE "DriveVisit" ("Id" bigint PRIMARY KEY, "UserId" bigint NOT NULL, "NodeId" bigint NOT NULL, "VisitDate" timestamptz NOT NULL, "App" varchar(32));
            INSERT INTO "DriveSpace" VALUES (1, 1, 7, 5000, 1), (2, 1, 99, NULL, 1);
            INSERT INTO "DriveNode" VALUES
                (100, 1, NULL, 1, 'Projekte', '/100/', 0, NULL, NULL, now(), NULL, false, now(), 1),
                (101, 1, 100, 2, 'Brief.txt', '/100/101/', 14, 'text/plain', 1001, now(), NULL, false, now(), 1),
                (102, 1, NULL, 2, 'Alt.txt', '/102/', 0, 'text/plain', NULL, now(), now(), true, now(), 1),
                (103, 1, NULL, 2, 'Weg.txt', '/103/', 0, 'text/plain', NULL, now(), NULL, false, now(), 0);
            INSERT INTO "DriveNodeVersion" VALUES (1000, 101, 1, '{sha1}', 5, 'text/plain', 'Web', NULL, now()), (1001, 101, 2, '{sha2}', 14, 'text/plain', 'ANNA-PC', 'write', now());
            INSERT INTO "DriveStar" VALUES (1, 7, 101);
            INSERT INTO "DriveVisit" VALUES (1, 7, 101, now(), 'write');
            """);
        return (sha1, sha2);
    }
}
