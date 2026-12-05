using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// The recycle bin (migration 089, RecycleBin.cs): deleting puts the item -- and a folder's
// contents with it -- in the bin, from which an administrator can restore it exactly, until the
// set number of days have passed.
[Collection("EasyPDM database")]
public class RecycleBinTests
{
    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        return client;
    }

    private static async Task<HttpStatusCode> ItemStatusAsync(HttpClient client, Guid id) =>
        (await client.GetAsync($"/api/items/{id}")).StatusCode;

    private static async Task<List<(Guid Id, decimal Quantity)>> ChildrenAsync(HttpClient client, Guid id)
    {
        var body = await client.GetFromJsonAsync<JsonElement>($"/api/items/{id}/children");
        return body.EnumerateArray()
            .Select(c => (c.GetProperty("item").GetProperty("id").GetGuid(), c.GetProperty("quantity").GetDecimal()))
            .ToList();
    }

    private static async Task<JsonElement> EntryAsync(HttpClient client, Guid itemId)
    {
        var body = await client.GetFromJsonAsync<JsonElement>("/api/recycle-bin");
        return body.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("itemId").GetGuid() == itemId);
    }

    private static async Task SetDaysAsync(HttpClient client, int days) =>
        (await client.PatchAsJsonAsync("/api/settings/recycle-bin", new { days })).EnsureSuccessStatusCode();

    // A folder owns its contents, so they go into the bin with it as one deletion; an assembly
    // only uses its components, which stay. Restoring brings back the items and every link --
    // including the quantity of the component that never left.
    [Fact]
    public async Task Deleting_a_folder_bins_its_contents_and_restoring_brings_everything_back()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"Kosz {Guid.NewGuid()}");
        var folder = await client.CreateNodeAsync(projectId, "Szafka przy biurku", "folder");
        var assembly = await client.CreateNodeAsync(projectId, "Szafka", "assembly", folder);
        var part = await client.CreateNodeAsync(projectId, "Uchwyt", "part");
        (await client.PostAsJsonAsync($"/api/items/{assembly}/children", new { childId = part, quantity = 16 })).EnsureSuccessStatusCode();

        var deleted = await client.DeleteAsync($"/api/items/{folder}");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var body = await deleted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("recycleBin").GetBoolean());

        Assert.Equal(HttpStatusCode.NotFound, await ItemStatusAsync(client, folder));
        Assert.Equal(HttpStatusCode.NotFound, await ItemStatusAsync(client, assembly));
        Assert.Equal(HttpStatusCode.OK, await ItemStatusAsync(client, part));

        var entry = await EntryAsync(client, folder);
        Assert.Equal(2, entry.GetProperty("itemCount").GetInt32());
        Assert.Equal("folder", entry.GetProperty("itemType").GetString());
        Assert.True(entry.GetProperty("expiresAt").ValueKind == JsonValueKind.String);

        (await client.PostAsync($"/api/recycle-bin/{entry.GetProperty("id").GetGuid()}/restore", null)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.OK, await ItemStatusAsync(client, folder));
        Assert.Equal(HttpStatusCode.OK, await ItemStatusAsync(client, assembly));
        Assert.Equal([(assembly, 1m)], await ChildrenAsync(client, folder));
        Assert.Equal([(part, 16m)], await ChildrenAsync(client, assembly));
        Assert.Null(await client.RecycleBinEntryAsync(folder));
    }

    // Delete a part, then the folder it was in, restore the part, then the folder: the part ends
    // up in the folder again. While the folder is still in the bin, the part is a root.
    [Fact]
    public async Task A_link_to_an_item_still_in_the_bin_comes_back_with_that_item()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"Kosz dwa {Guid.NewGuid()}");
        var folder = await client.CreateNodeAsync(projectId, "Folder", "folder");
        var part = await client.CreateNodeAsync(projectId, "Plyta", "part", folder);

        (await client.DeleteAsync($"/api/items/{part}")).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/items/{folder}")).EnsureSuccessStatusCode();

        var partEntry = (await client.RecycleBinEntryAsync(part))!.Value;
        (await client.PostAsync($"/api/recycle-bin/{partEntry}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, await ItemStatusAsync(client, part));

        var folderEntry = (await client.RecycleBinEntryAsync(folder))!.Value;
        (await client.PostAsync($"/api/recycle-bin/{folderEntry}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal([(part, 1m)], await ChildrenAsync(client, folder));
    }

    // Files stay in the storage while the item is in the bin, and go when it is deleted for good.
    [Fact]
    public async Task Files_stay_while_in_the_bin_and_go_when_deleted_for_good()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"Kosz pliki {Guid.NewGuid()}");
        var part = await client.CreateNodeAsync(projectId, "Czesc", "part");
        using (var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("cad")), "file", "czesc.step" } })
            (await client.PostAsync($"/api/items/{part}/attachments", form)).EnsureSuccessStatusCode();
        var files = Directory.GetFiles(factory.StorageRoot, "*", SearchOption.AllDirectories);
        Assert.Single(files);

        (await client.DeleteAsync($"/api/items/{part}")).EnsureSuccessStatusCode();
        Assert.True(File.Exists(files[0]));

        var entry = (await client.RecycleBinEntryAsync(part))!.Value;
        (await client.DeleteAsync($"/api/recycle-bin/{entry}")).EnsureSuccessStatusCode();
        Assert.False(File.Exists(files[0]));
        Assert.Null(await client.RecycleBinEntryAsync(part));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/recycle-bin/{entry}/restore", null)).StatusCode);
    }

    // 0 days switches the bin off: deleting removes at once, as before the bin existed.
    [Fact]
    public async Task With_the_bin_off_deleting_removes_at_once()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"Kosz wylaczony {Guid.NewGuid()}");
        var part = await client.CreateNodeAsync(projectId, "Czesc", "part");
        await SetDaysAsync(client, 0);
        try
        {
            var deleted = await client.DeleteAsync($"/api/items/{part}");
            var body = await deleted.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(body.GetProperty("recycleBin").GetBoolean());
            Assert.Null(await client.RecycleBinEntryAsync(part));
        }
        finally { await SetDaysAsync(client, 30); }
    }

    // A binned item still owns its number: rewinding the numbering below it would hand the number
    // out again and leave a duplicate once the item is restored (the bug of the earlier attempt).
    [Fact]
    public async Task The_numbering_cannot_be_rewound_below_an_item_in_the_bin()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"Kosz numery {Guid.NewGuid()}");
        var part = await client.CreateNodeAsync(projectId, "Czesc", "part");
        var number = (await client.GetFromJsonAsync<JsonElement>($"/api/items/{part}")).GetProperty("itemNumber").GetInt32();

        (await client.DeleteAsync($"/api/items/{part}")).EnsureSuccessStatusCode();

        var sequence = await client.GetFromJsonAsync<JsonElement>("/api/settings/item-number-sequence");
        Assert.True(sequence.GetProperty("maxAssignedNumber").GetInt32() >= number);
        var rewind = await client.PostAsJsonAsync("/api/settings/item-number-sequence/reset", new { nextNumber = number });
        Assert.Equal(HttpStatusCode.BadRequest, rewind.StatusCode);
    }

    // What has outstayed the bin's days is deleted for good -- checked when the server starts and
    // every hour after.
    [Fact]
    public async Task Expired_deletions_are_removed_for_good()
    {
        Guid part;
        await using (var factory = new EasyPDMWebApplicationFactory())
        {
            using var client = await AdminAsync(factory);
            var projectId = await client.CreateProjectAsync($"Kosz wygasa {Guid.NewGuid()}");
            part = await client.CreateNodeAsync(projectId, "Czesc", "part");
            (await client.DeleteAsync($"/api/items/{part}")).EnsureSuccessStatusCode();
            Assert.NotNull(await client.RecycleBinEntryAsync(part));
        }

        await using (var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "UPDATE recycle_bin_batches SET deleted_at = now() - interval '31 days' WHERE root_item_id = @id;", conn);
            cmd.Parameters.AddWithValue("id", part);
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        }

        await using (var factory = new EasyPDMWebApplicationFactory())
        {
            using var client = await AdminAsync(factory);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (await client.RecycleBinEntryAsync(part) is not null && DateTime.UtcNow < deadline)
                await Task.Delay(200);
            Assert.Null(await client.RecycleBinEntryAsync(part));
        }
    }

    // Moving the file storage relocates the files of binned items too (the other bug of the
    // earlier attempt): it works on items_all, not on the view of items outside the bin.
    [Fact]
    public void Moving_the_storage_covers_items_in_the_bin()
    {
        Assert.Contains("items_all", StoragePaths.FileTables);
        Assert.DoesNotContain("items", StoragePaths.FileTables);
    }

    [Fact]
    public async Task Only_an_administrator_sees_the_bin()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var name = $"kosz{Guid.NewGuid():N}"[..20];
        await admin.CreateUserAsync(name, "haslo123");
        using var user = factory.CreateClient();
        await user.LoginAsync(name, "haslo123");
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/recycle-bin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync("/api/recycle-bin")).StatusCode);

        // Restoring and changing the days are the administrator's too.
        var projectId = await admin.CreateProjectAsync($"Kosz uprawnienia {Guid.NewGuid()}");
        var part = await admin.CreateNodeAsync(projectId, "Czesc", "part");
        (await admin.DeleteAsync($"/api/items/{part}")).EnsureSuccessStatusCode();
        var entry = (await admin.RecycleBinEntryAsync(part))!.Value;
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync($"/api/recycle-bin/{entry}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync($"/api/recycle-bin/{entry}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PatchAsJsonAsync("/api/settings/recycle-bin", new { days = 1 })).StatusCode);
        Assert.Equal(30, (await admin.GetFromJsonAsync<JsonElement>("/api/recycle-bin")).GetProperty("days").GetInt32());
        Assert.NotNull(await admin.RecycleBinEntryAsync(part));
    }
}
