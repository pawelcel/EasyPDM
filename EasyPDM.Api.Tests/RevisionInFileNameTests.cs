using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// CAD files without the revision in their name (migration 106): "C0005.SLDPRT" for the life of the
// part. The name no longer tells the revisions apart, so nothing may go by the name alone.
[Collection("EasyPDM database")]
public class RevisionInFileNameTests : IAsyncLifetime
{
    public Task InitializeAsync() => ResetAsync();
    public Task DisposeAsync() => ResetAsync();

    // Both settings belong to the whole database, and an item left with a stable name keeps the
    // storage root hidden from every later test.
    private static async Task ResetAsync()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        factory.CreateClient().Dispose();
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            DELETE FROM item_file_versions;
            UPDATE items_all SET revision_in_file_name = NULL WHERE revision_in_file_name = false;
            UPDATE system_state SET revision_in_file_name = DEFAULT, keep_file_versions = DEFAULT, file_versions_limit = DEFAULT;
            """, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private const string Name = "C0005.SLDPRT";

    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory, bool revisionInFileName)
    {
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        (await client.PatchAsJsonAsync("/api/settings/item-number-format", new { revisionInFileName })).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task UploadAsync(HttpClient client, Guid item, string content, string name = Name, string role = "cad")
    {
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name },
            { new StringContent(role), "role" },
        };
        (await client.PostAsync($"/api/items/{item}/attachments", form)).EnsureSuccessStatusCode();
    }

    private static async Task<List<string>> CadFilesAsync(HttpClient client, Guid item)
    {
        var files = new List<string>();
        foreach (var a in (await client.GetFromJsonAsync<JsonElement>($"/api/items/{item}/attachments")).EnumerateArray())
            if (a.GetProperty("role").GetString() == "cad")
                files.Add($"{a.GetProperty("revisionLabel").GetString()}={await client.GetStringAsync($"/api/attachments/{a.GetProperty("id").GetGuid()}/file")}");
        return [.. files.Order()];
    }

    private static async Task ReviseAsync(HttpClient client, Guid item)
    {
        foreach (var status in new[] { "sprawdzany", "wydany", "w_pracy" })
        {
            var response = await client.PatchAsJsonAsync($"/api/items/{item}/status", new { status });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }
    }

    private static async Task<bool> OfItemAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<JsonElement>(url)).GetProperty("revisionInFileName").GetBoolean();

    [Fact]
    public async Task The_setting_counts_for_items_created_afterwards_and_stays_on_them()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var format = await client.GetFromJsonAsync<JsonElement>("/api/settings/item-number-format");
        Assert.True(format.GetProperty("revisionInFileName").GetBoolean());
        var project = await client.CreateProjectAsync($"Names {Guid.NewGuid()}");
        var before = await client.CreateNodeAsync(project, "Before", "part");

        using var off = await AdminAsync(factory, false);
        var assembly = await client.CreateNodeAsync(project, "Frame", "assembly");
        var part = await client.CreateNodeAsync(project, "Shaft", "part");
        (await client.PostAsJsonAsync($"/api/items/{assembly}/children", new { childId = part, quantity = 1 })).EnsureSuccessStatusCode();
        // Saving another part of the format leaves it alone.
        (await client.PatchAsJsonAsync("/api/settings/item-number-format", new { digits = 0 })).EnsureSuccessStatusCode();
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/settings/item-number-format")).GetProperty("revisionInFileName").GetBoolean());

        using var on = await AdminAsync(factory, true);
        Assert.True(await OfItemAsync(client, $"/api/items/{before}"));
        Assert.False(await OfItemAsync(client, $"/api/items/{part}"));
        var child = Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/api/items/{assembly}/children")).EnumerateArray());
        Assert.False(child.GetProperty("item").GetProperty("revisionInFileName").GetBoolean());
    }

    [Fact]
    public async Task A_new_revision_keeps_the_file_of_the_released_one()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, false);
        var part = await client.CreateNodeAsync(await client.CreateProjectAsync($"Names {Guid.NewGuid()}"), "Shaft", "part");
        await UploadAsync(client, part, "a1");
        await UploadAsync(client, part, "a2");
        Assert.Equal(["A=a2"], await CadFilesAsync(client, part));

        await ReviseAsync(client, part);
        await UploadAsync(client, part, "b1");
        await UploadAsync(client, part, "b2", Name.ToLowerInvariant());
        Assert.Equal(["A=a2", "B=b2"], await CadFilesAsync(client, part));

        // The ZIP: the current file under the name the assemblies look for, the old one told apart.
        using var zip = new ZipArchive(new MemoryStream(await client.GetByteArrayAsync($"/api/items/{part}/documentation")));
        var entries = zip.Entries.ToDictionary(e => e.Name, e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); });
        Assert.Equal("a2", entries["C0005.A.SLDPRT"]);
        Assert.Equal("b2", entries["c0005.sldprt"]);
    }

    [Fact]
    public async Task The_limit_of_earlier_versions_counts_each_revision_on_its_own()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, false);
        (await client.PatchAsJsonAsync("/api/settings/file-versions", new { enabled = true, limit = 1 })).EnsureSuccessStatusCode();
        var part = await client.CreateNodeAsync(await client.CreateProjectAsync($"Names {Guid.NewGuid()}"), "Shaft", "part");
        foreach (var content in new[] { "a1", "a2", "a3" })
            await UploadAsync(client, part, content);
        await ReviseAsync(client, part);
        foreach (var content in new[] { "b1", "b2", "b3" })
            await UploadAsync(client, part, content);

        var kept = (await client.GetFromJsonAsync<JsonElement>($"/api/items/{part}/file-versions")).EnumerateArray()
            .Select(v => v.GetProperty("revisionLabel").GetString()).Order();
        Assert.Equal(["A", "B"], kept);
        Assert.Equal(["A=a3", "B=b3"], await CadFilesAsync(client, part));
    }

    // A client that shares the disk would copy revision B over the released file before the server
    // hears of it -- also when the setting was turned on again but such items exist.
    [Fact]
    public async Task Clients_get_no_storage_root_while_such_items_can_exist()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, true);
        async Task<string?> RootAsync() => (await client.GetFromJsonAsync<JsonElement>("/api/config")).GetProperty("storageRoot").GetString();
        Assert.NotEqual("", await RootAsync());
        using var off = await AdminAsync(factory, false);
        Assert.Equal("", await RootAsync());
        await client.CreateNodeAsync(await client.CreateProjectAsync($"Names {Guid.NewGuid()}"), "Shaft", "part");
        using var on = await AdminAsync(factory, true);
        Assert.Equal("", await RootAsync());
    }
}
