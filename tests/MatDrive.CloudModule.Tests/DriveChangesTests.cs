using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using MatCloud.Modules;
using MatDrive.Api;
using Microsoft.AspNetCore.TestHost;

namespace MatDrive.CloudModule.Tests;

/// <summary>
/// The feed of changes of the API for apps in MatCloud (MatCloud's contract 1.33.0, <c>DriveContract.Changes</c> / <c>ChangesWait</c>): behind the device guard, the
/// person's own drive only, with MatCloud's settle time of 5 s (young changes come again until they settled) and a wait that a save wakes at once.
/// </summary>
public sealed class DriveChangesTests
{
    [DbFact]
    public async Task A_device_of_the_drive_follows_the_changes_of_its_account()
    {
        var connection = await TestDb.CreateAsync();
        var data = Directory.CreateTempSubdirectory("matdrive-module-").FullName;
        try
        {
            var cloud = new FakeCloud(connection, data);
            var lena = cloud.Add(21, "Lena");
            var max = cloud.Add(22, "Max");
            await using var app = await cloud.StartAsync(new DriveModule());
            using var client = app.GetTestClient();

            cloud.Current = new Actor(lena.Id, false, 70, "LENA-PC", "drive");
            var folder = await ReadAsync<AppItem>(await client.PostAsJsonAsync(AppApi.Folders, new AppFolderRequest(null, "Fotos"), AppApi.Json), HttpStatusCode.Created);
            var file = await ReadAsync<AppItem>(await client.PostAsync(AppApi.Files + $"?parentId={folder.Id}&name=a.txt", Bytes("a")), HttpStatusCode.Created);

            // from the start: the live tree; the changes are young, so the cursor does not pass them yet
            var start = await ReadAsync<AppChangePage>(await client.GetAsync(AppApi.Changes), HttpStatusCode.OK);
            Assert.Equal(new[] { folder.Id, file.Id }.Order(), start.Changes.Select(c => c.Id).Order());
            Assert.Equal((false, false), (start.HasMore, start.Reset));
            Assert.Equal(folder.Id, start.Changes.Single(c => c.Id == file.Id).Item!.ParentId);

            // the wait does not answer for what was delivered, but at once for a new save
            var quiet = await ReadAsync<AppChangesWait>(await client.GetAsync(AppApi.ChangesWait + "?cursor=" + Uri.EscapeDataString(start.Cursor) + "&timeout=0"), HttpStatusCode.OK);
            Assert.False(quiet.Changed);
            var clock = Stopwatch.StartNew();
            var waiting = client.GetAsync(AppApi.ChangesWait + "?cursor=" + Uri.EscapeDataString(start.Cursor) + "&timeout=60");
            await Task.Delay(300);
            Assert.False(waiting.IsCompleted);
            var renamed = await ReadAsync<AppItem>(await client.PostAsJsonAsync(AppApi.Item(file.Id) + "/rename", new AppRenameRequest("b.txt"), AppApi.Json), HttpStatusCode.OK);
            var woke = await ReadAsync<AppChangesWait>(await waiting, HttpStatusCode.OK);
            Assert.Equal((true, start.Cursor), (woke.Changed, woke.Cursor));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());

            var next = await ReadAsync<AppChangePage>(await client.GetAsync(AppApi.Changes + "?cursor=" + Uri.EscapeDataString(start.Cursor)), HttpStatusCode.OK);
            Assert.Equal(renamed.Name, next.Changes.Single(c => c.Id == file.Id).Item!.Name);

            // into the trash: removed
            await ReadAsync<AppItem>(await client.PostAsync(AppApi.Item(folder.Id) + "/trash", null), HttpStatusCode.OK);
            var trashed = await ReadAsync<AppChangePage>(await client.GetAsync(AppApi.Changes + "?cursor=" + Uri.EscapeDataString(next.Cursor)), HttpStatusCode.OK);
            Assert.True(trashed.Changes.Single(c => c.Id == file.Id).Removed);
            Assert.True(trashed.Changes.Single(c => c.Id == folder.Id).Removed);

            // another account sees its own drive only; another app gets the guard's 403
            cloud.Current = new Actor(max.Id, false, 71, "MAX-PC", "drive");
            Assert.Empty((await ReadAsync<AppChangePage>(await client.GetAsync(AppApi.Changes), HttpStatusCode.OK)).Changes);
            cloud.Current = new Actor(max.Id, false, 72, "MAX-PC", "clip");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(AppApi.Changes)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(AppApi.ChangesWait + "?timeout=0")).StatusCode);
        }
        finally
        {
            await TestDb.DropAsync(connection);
            Directory.Delete(data, recursive: true);
        }
    }

    private static ByteArrayContent Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(expected == response.StatusCode, $"{response.RequestMessage?.RequestUri}: {(int)response.StatusCode} {body}");
            return System.Text.Json.JsonSerializer.Deserialize<T>(body, AppApi.Json)!;
        }
    }
}
