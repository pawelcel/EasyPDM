using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Findings of the review of 2026-12-22: a storage on a share that goes away, people editing the
// same item at once, transfers that break off.
[Collection("EasyPDM database")]
public class StorageAvailabilityTests
{
    private static MultipartFormDataContent Form(string content, string name, string? role = null)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name } };
        if (role is not null)
            form.Add(new StringContent(role), "role");
        return form;
    }

    private static async Task<Guid> IdAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<object?> SqlAsync(string sql, params (string, object)[] parameters)
    {
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync();
    }

    // What unmounting looks like to the server: the folder is there, writable, and empty.
    private static void Unmount(string root) { Directory.Move(root, root + "-share"); Directory.CreateDirectory(root); }
    private static void Mount(string root) { Directory.Delete(root, recursive: true); Directory.Move(root + "-share", root); }

    [Fact]
    public async Task UnmountedStorage_TakesNoFiles_AndGoesOnWhenItIsBack()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Share {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Axle", "part");
        var before = await IdAsync(await client.PostAsync($"/api/items/{item}/attachments", Form("before", "axle.step", "step")));

        Unmount(factory.StorageRoot);
        try
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsync($"/api/items/{item}/attachments", Form("after", "axle.step", "step"))).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsync($"/api/projects/{project}/attachments", Form("offer", "offer.pdf"))).StatusCode);
            using (var problem = new MultipartFormDataContent { { new StringContent("Too short"), "description" }, { new ByteArrayContent([1, 2]), "files", "photo.png" } })
                Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsync($"/api/items/{item}/problems", problem)).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync($"/api/attachments/{before}/file")).StatusCode);
            Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/settings/storage")).GetProperty("available").GetBoolean());
            var backup = await client.GetAsync("/api/settings/backup");
            Assert.False(backup.IsSuccessStatusCode);
            Assert.Contains("not available", await backup.Content.ReadAsStringAsync());
            Assert.Empty(Directory.EnumerateFileSystemEntries(factory.StorageRoot));
        }
        finally { Mount(factory.StorageRoot); }

        Assert.Equal("before", await client.GetStringAsync($"/api/attachments/{before}/file"));
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>($"/api/items/{item}/problems")).EnumerateArray());
        var after = await IdAsync(await client.PostAsync($"/api/items/{item}/attachments", Form("after", "axle.step", "step")));
        Assert.Equal("after", await client.GetStringAsync($"/api/attachments/{after}/file"));
    }

    // The first start after an update, with the share not mounted yet: nothing is marked so far.
    [Fact]
    public async Task ServerStartedWithoutItsShare_DoesNotTakeTheEmptyFolderForItsStorage()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Share {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Axle", "part");
        await IdAsync(await client.PostAsync($"/api/items/{item}/attachments", Form("before", "axle.step", "step")));

        File.Delete(Path.Combine(factory.StorageRoot, ".easypdm-storage"));
        await SqlAsync("UPDATE system_state SET storage_path = NULL;");
        Unmount(factory.StorageRoot);
        await using var restarted = new EasyPDMWebApplicationFactory { ExtraSettings = new() { ["StorageRoot"] = factory.StorageRoot } };
        using var again = restarted.CreateClient();
        await again.LoginAsync("admin", "admin");
        try
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await again.PostAsync($"/api/items/{item}/attachments", Form("after", "axle.step", "step"))).StatusCode);
            Assert.Empty(Directory.EnumerateFileSystemEntries(factory.StorageRoot));
        }
        finally { Mount(factory.StorageRoot); }
        await IdAsync(await again.PostAsync($"/api/items/{item}/attachments", Form("after", "axle.step", "step")));
        Assert.True(File.Exists(Path.Combine(factory.StorageRoot, ".easypdm-storage")));
    }

    [Fact]
    public async Task RemainsOfAnUnfinishedUpload_AreClearedAway_AndOnesUnderWayAreNot()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var incoming = Path.Combine(factory.StorageRoot, ".incoming");
        Directory.CreateDirectory(incoming);
        var (old, recent) = (Path.Combine(incoming, "old"), Path.Combine(incoming, "recent"));
        await File.WriteAllTextAsync(old, "half a fi");
        await File.WriteAllTextAsync(recent, "half a fi");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        for (var i = 0; i < 50 && File.Exists(old); i++)
            await Task.Delay(100);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>("/api/settings/storage")).GetProperty("fileCount").GetInt32());
    }

    [Theory]
    [InlineData("step")]
    [InlineData("mesh")]
    public async Task StorageGoneWhileAFileIsWritten_SaysSo_AndKeepsThePreviousFile(string role)
    {
        // The share is played by a folder taken away while a file in it is being written. Windows does
        // not let a folder go while that is so.
        if (OperatingSystem.IsWindows())
            return;
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Breaks off {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Axle", "part");
        var name = role == "mesh" ? "axle.glb" : "axle.step";
        var before = await IdAsync(await client.PostAsync($"/api/items/{item}/attachments", Form("before", name, role)));

        var incoming = Path.Combine(factory.StorageRoot, ".incoming");
        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(new byte[96 << 20]), "file", name },
            { new StringContent(role), "role" },
        };
        var sending = client.PostAsync($"/api/items/{item}/attachments", form);
        while (!sending.IsCompleted && !(Directory.Exists(incoming) && Directory.EnumerateFiles(incoming).Any()))
            await Task.Yield();
        Unmount(factory.StorageRoot);
        try
        {
            var response = await sending;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains("Nothing was saved", await response.Content.ReadAsStringAsync());
        }
        finally { Mount(factory.StorageRoot); }

        Assert.Equal("before", await client.GetStringAsync($"/api/attachments/{before}/file"));
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM item_attachments WHERE item_id = @id;", ("id", item)));
        await IdAsync(await client.PostAsync($"/api/items/{item}/attachments", Form("after", name, role)));
    }

    [Fact]
    public async Task BrokenOffDownload_GoesOnFromWhereItStopped()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Range {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Axle", "part");
        var file = await IdAsync(await client.PostAsync($"/api/items/{item}/attachments", Form("0123456789", "axle.step", "step")));
        var offer = await IdAsync(await client.PostAsync($"/api/projects/{project}/attachments", Form("0123456789", "offer.pdf")));
        foreach (var url in new[] { $"/api/attachments/{file}/file", $"/api/project-attachments/{offer}/download" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Range = new RangeHeaderValue(6, null) } };
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
            Assert.Equal("6789", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task FileSentAgain_IsNotAddedTwice_ButAnotherOneOfTheSameNameIs()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Again {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Axle", "part");
        var created = await client.PostAsJsonAsync("/api/clients", new { name = $"Client {Guid.NewGuid()}" });
        created.EnsureSuccessStatusCode();
        var clientId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        foreach (var url in new[] { $"/api/items/{item}/attachments", $"/api/projects/{project}/attachments", $"/api/clients/{clientId}/nodes/file" })
        {
            var first = await IdAsync(await client.PostAsync(url, Form("certificate 1", "certificate.pdf")));
            Assert.Equal(first, await IdAsync(await client.PostAsync(url, Form("certificate 1", "certificate.pdf"))));
            Assert.NotEqual(first, await IdAsync(await client.PostAsync(url, Form("certificate 2", "certificate.pdf"))));
            Assert.NotEqual(first, await IdAsync(await client.PostAsync(url, Form("certificate 1", "copy.pdf"))));
        }
    }

    [Fact]
    public async Task TwoPeopleTranslating_KeepBothTranslations_AndAreToldWhenTheyMeet()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Texts {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Płyta", "part");
        Task<HttpResponseMessage> Save(string forName, params object[] changes) =>
            client.PatchAsJsonAsync($"/api/items/{item}/name-texts", new { forName, changes });
        async Task<string> Texts() => (string)(await SqlAsync(
            "SELECT string_agg(t ->> 'name', '|' ORDER BY (t ->> 'languageId')::int) FROM items, jsonb_array_elements(properties -> 'nameTexts') t WHERE id = @id;", ("id", item)))!;

        (await Save("Płyta", new { languageId = 2, name = "Plate", was = "" }, new { languageId = 3, name = "Platte", was = "" })).EnsureSuccessStatusCode();
        // Both windows were opened now; each changes one language.
        (await Save("Płyta", new { languageId = 2, name = "Base plate", was = "Plate" })).EnsureSuccessStatusCode();
        (await Save("Płyta", new { languageId = 3, name = "Grundplatte", was = "Platte" })).EnsureSuccessStatusCode();
        Assert.Equal("Base plate|Grundplatte", await Texts());

        // The same language from the older window: refused as a whole, with what is there now.
        var refused = await Save("Płyta", new { languageId = 2, name = "Board", was = "Plate" }, new { languageId = 3, name = "", was = "Grundplatte" });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var conflict = Assert.Single((await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("conflicts").EnumerateArray());
        Assert.Equal((2, "Base plate"), (conflict.GetProperty("languageId").GetInt32(), conflict.GetProperty("name").GetString()));
        Assert.Equal("Base plate|Grundplatte", await Texts());

        (await Save("Płyta", new { languageId = 3, name = "", was = "Grundplatte" })).EnsureSuccessStatusCode();
        Assert.Equal("Base plate", await Texts());

        // A translation of the old name does not become one of the new.
        (await client.PatchAsJsonAsync($"/api/items/{item}/name", new { name = "Pokrywa" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await Save("Płyta", new { languageId = 3, name = "Platte", was = "" })).StatusCode);
    }

    // Pages loaded before 26.12.23, and scripts, send all translations with the other properties.
    [Fact]
    public async Task WholeListOfTranslations_MayAdd_ButNotUndoAColleaguesChange()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"List {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Wał", "part");
        Task<HttpResponseMessage> SaveList(object? nameTexts) =>
            client.PatchAsJsonAsync($"/api/items/{item}/properties", new { nameTexts, notes = "with the list" });
        async Task<string?> Texts() => await SqlAsync(
            "SELECT string_agg(t ->> 'name', '|' ORDER BY (t ->> 'languageId')::int) FROM items, jsonb_array_elements(properties -> 'nameTexts') t WHERE id = @id;", ("id", item)) as string;

        (await SaveList(new[] { new { languageId = 2, name = "Shaft" } })).EnsureSuccessStatusCode();
        (await client.PatchAsJsonAsync($"/api/items/{item}/name-texts",
            new { forName = "Wał", changes = new[] { new { languageId = 2, name = "New shaft", was = "Shaft" } } })).EnsureSuccessStatusCode();

        foreach (var stale in new object?[]
        {
            new[] { new { languageId = 2, name = "Shaft" }, new { languageId = 3, name = "Neue Welle" } },
            new[] { new { languageId = 3, name = "Neue Welle" } },
            Array.Empty<object>(),
            null,
        })
        {
            Assert.Equal(HttpStatusCode.Conflict, (await SaveList(stale)).StatusCode);
            Assert.Equal("New shaft", await Texts());
        }

        (await SaveList(new[] { new { languageId = 2, name = "New shaft" }, new { languageId = 3, name = "Neue Welle" } })).EnsureSuccessStatusCode();
        Assert.Equal("New shaft|Neue Welle", await Texts());
    }

    [Fact]
    public async Task History_ShowsChangesInTheOrderTheyWereMade()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync($"Order {Guid.NewGuid()}");
        var item = await admin.CreateNodeAsync(project, "Axle", "part");
        await Task.WhenAll(Enumerable.Range(0, 12).Select(async who =>
        {
            for (var i = 0; i < 15; i++)
                (await admin.PatchAsJsonAsync($"/api/items/{item}/properties", new { note = $"{who}_{i}" })).EnsureSuccessStatusCode();
        }));
        var notes = (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{item}/history")).EnumerateArray()
            .Where(e => e.GetProperty("key").GetString() == "note").Reverse().ToList();
        Assert.Equal(180, notes.Count);
        for (var i = 1; i < notes.Count; i++)
            Assert.Equal(notes[i - 1].GetProperty("newValue").GetString(), notes[i].GetProperty("oldValue").GetString());

        // One event is still one time: the graph leaves out the ownership a release gives up.
        foreach (var status in new[] { "sprawdzany", "wydany" })
            (await admin.PatchAsJsonAsync($"/api/items/{item}/status", new { status })).EnsureSuccessStatusCode();
        var history = (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{item}/history")).EnumerateArray().ToList();
        var released = history.Single(e => e.GetProperty("toStatus").GetString() == "wydany").GetProperty("at").GetDateTime();
        foreach (var owner in history.Where(e => e.GetProperty("type").GetString() == "owner_released"))
            Assert.Equal(released, owner.GetProperty("at").GetDateTime());
    }
}
