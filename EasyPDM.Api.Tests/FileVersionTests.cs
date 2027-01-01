using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Earlier versions of CAD files (FileVersions.cs): kept only when an administrator asked for it.
[Collection("EasyPDM database")]
public class FileVersionTests : IAsyncLifetime
{
    // The settings and what was kept belong to the whole database, which the other tests use too: a
    // recycle bin left off made every later test that restores an item fail.
    public Task InitializeAsync() => ResetAsync();
    public Task DisposeAsync() => ResetAsync();

    private static async Task ResetAsync()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        factory.CreateClient().Dispose();
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM item_file_versions; UPDATE system_state SET keep_file_versions = DEFAULT, file_versions_limit = DEFAULT, recycle_bin_days = DEFAULT;", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private const string Name = "10(Shaft).A.SLDPRT";

    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory, bool enabled, int limit = 0)
    {
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        (await client.PatchAsJsonAsync("/api/settings/file-versions", new { enabled, limit })).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<Guid> PartAsync(HttpClient client) =>
        await client.CreateNodeAsync(await client.CreateProjectAsync($"Versions {Guid.NewGuid()}"), "Shaft", "part");

    private static async Task UploadAsync(HttpClient client, Guid item, string content, string name = Name, string role = "cad", string? stamp = null)
    {
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name },
            { new StringContent(role), "role" },
        };
        if (stamp is not null)
            form.Add(new StringContent(stamp), "contentVersion");
        (await client.PostAsync($"/api/items/{item}/attachments", form)).EnsureSuccessStatusCode();
    }

    private static async Task<List<JsonElement>> ListAsync(HttpClient client, Guid item, string what) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/items/{item}/{what}")).EnumerateArray().ToList();

    private static async Task<List<string>> ContentsAsync(HttpClient client, Guid item)
    {
        var contents = new List<string>();
        foreach (var v in await ListAsync(client, item, "file-versions"))
            contents.Add(await client.GetStringAsync($"/api/file-versions/{v.GetProperty("id").GetGuid()}/file"));
        return contents;
    }

    private static async Task<string> CurrentAsync(HttpClient client, Guid item, string name = Name)
    {
        var current = Assert.Single(await ListAsync(client, item, "attachments"), a => a.GetProperty("fileName").GetString() == name);
        return await client.GetStringAsync($"/api/attachments/{current.GetProperty("id").GetGuid()}/file");
    }

    private static Task<HttpResponseMessage> StatusAsync(HttpClient client, Guid item, string status) =>
        client.PatchAsJsonAsync($"/api/items/{item}/status", new { status });

    [Fact]
    public async Task Off_unless_turned_on_and_turning_it_off_deletes_nothing()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        Assert.NotEqual("", (await client.GetFromJsonAsync<JsonElement>("/api/config")).GetProperty("storageRoot").GetString());
        var item = await PartAsync(client);
        await UploadAsync(client, item, "one");
        await UploadAsync(client, item, "two");
        Assert.Empty(await ListAsync(client, item, "file-versions"));

        using var on = await AdminAsync(factory, true);
        // A macro that shares the disk would write over the file that is to be kept.
        Assert.Equal("", (await client.GetFromJsonAsync<JsonElement>("/api/config")).GetProperty("storageRoot").GetString());
        await UploadAsync(client, item, "three");
        await UploadAsync(client, item, "three");   // the same content again is no version
        await UploadAsync(client, item, "four");
        Assert.Equal(["three", "two"], await ContentsAsync(client, item));
        Assert.Equal("four", await CurrentAsync(client, item));

        using var off = await AdminAsync(factory, false);
        await UploadAsync(client, item, "five");
        Assert.Equal(["three", "two"], await ContentsAsync(client, item));
    }

    [Fact]
    public async Task Only_cad_files_are_kept_also_when_removed_and_up_to_the_limit()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, true, limit: 2);
        var item = await PartAsync(client);
        foreach (var content in new[] { "1", "2", "3", "4" })
        {
            await UploadAsync(client, item, content);
            await UploadAsync(client, item, "step " + content, "10(Shaft).A.step", "step");
        }
        await UploadAsync(client, item, "drawing 1", "10(Shaft).A.SLDDRW", "drawing");
        await UploadAsync(client, item, "drawing 2", "10(shaft).A.slddrw", "drawing");
        Assert.Equal(["drawing 1", "3", "2"], await ContentsAsync(client, item));

        var before = factory.FilesInStorage().Count();
        var cad = (await ListAsync(client, item, "attachments")).Single(a => a.GetProperty("role").GetString() == "cad");
        (await client.DeleteAsync($"/api/attachments/{cad.GetProperty("id").GetGuid()}")).EnsureSuccessStatusCode();
        Assert.Equal(["4", "drawing 1", "3"], await ContentsAsync(client, item));
        // "2" went over the limit, and its file with it.
        Assert.Equal(before - 1, factory.FilesInStorage().Count());

        var cleared = await client.DeleteAsync("/api/settings/file-versions");
        Assert.Equal(3, (await cleared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted").GetInt32());
        Assert.Equal(before - 4, factory.FilesInStorage().Count());
    }

    private const string Offer = "offer.docx";

    [Fact]
    public async Task An_attachment_sent_again_becomes_a_version_only_while_they_are_kept()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, false);
        var item = await PartAsync(client);
        await UploadAsync(client, item, "one", Offer, "");
        await UploadAsync(client, item, "two", Offer, "");
        Assert.Equal(2, (await ListAsync(client, item, "attachments")).Count);
        Assert.Empty(await ListAsync(client, item, "file-versions"));

        // Of the two side by side only the newer is replaced: they may be different documents.
        using var on = await AdminAsync(factory, true, limit: 2);
        await UploadAsync(client, item, "three", "Offer.DOCX", "");
        await UploadAsync(client, item, "three", "Offer.DOCX", "");   // the same again is no version
        await UploadAsync(client, item, "other", "other.docx", "");
        Assert.Equal(["two"], await ContentsAsync(client, item));
        Assert.Equal("one", await CurrentAsync(client, item, Offer));
        Assert.Equal("three", await CurrentAsync(client, item, "Offer.DOCX"));

        await UploadAsync(client, item, "four", "Offer.DOCX", "");
        await UploadAsync(client, item, "five", "Offer.DOCX", "");
        Assert.Equal(["four", "three"], await ContentsAsync(client, item));

        var version = (await ListAsync(client, item, "file-versions"))[1];
        Assert.Equal(JsonValueKind.Null, version.GetProperty("role").ValueKind);
        (await client.PostAsync($"/api/file-versions/{version.GetProperty("id").GetGuid()}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal("three", await CurrentAsync(client, item, "Offer.DOCX"));
        Assert.Equal("one", await CurrentAsync(client, item, Offer));
        Assert.Equal(["five", "four"], await ContentsAsync(client, item));
    }

    [Fact]
    public async Task An_attachment_of_a_released_revision_stays_beside_the_next_one()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, true);
        var item = await PartAsync(client);
        await UploadAsync(client, item, "A", Offer, "");
        foreach (var status in new[] { "sprawdzany", "wydany", "w_pracy" })
            (await StatusAsync(client, item, status)).EnsureSuccessStatusCode();
        await UploadAsync(client, item, "B", Offer, "");
        Assert.Equal(2, (await ListAsync(client, item, "attachments")).Count);
        Assert.Empty(await ListAsync(client, item, "file-versions"));
    }

    [Fact]
    public async Task A_restored_version_changes_places_with_the_current_file()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, true);
        var item = await PartAsync(client);
        await UploadAsync(client, item, "one", stamp: "stamp-1");
        await UploadAsync(client, item, "two", stamp: "stamp-2");
        using var off = await AdminAsync(factory, false);   // restoring loses nothing even then

        var version = (await ListAsync(client, item, "file-versions")).Single().GetProperty("id").GetGuid();
        (await client.PostAsync($"/api/file-versions/{version}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal("one", await CurrentAsync(client, item));
        Assert.Equal(["two"], await ContentsAsync(client, item));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/file-versions/{version}/restore", null)).StatusCode);

        // The add-ons learn that the restored file is the current one.
        var check = await client.PostAsJsonAsync("/api/items/cad-versions", new
        {
            components = new[] { new { itemId = item, contentVersion = "stamp-1" }, new { itemId = item, contentVersion = "stamp-2" } },
        });
        Assert.Equal(["current", "older"], (await check.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Select(c => c.GetProperty("local").GetString()));
        Assert.Contains((await client.GetFromJsonAsync<JsonElement>($"/api/items/{item}/history")).EnumerateArray(),
            e => e.GetProperty("type").GetString() == "attachment_restored");
    }

    [Fact]
    public async Task A_released_revision_keeps_the_file_it_was_released_with()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, true);
        var item = await PartAsync(client);
        await UploadAsync(client, item, "one");
        await UploadAsync(client, item, "two");
        var version = (await ListAsync(client, item, "file-versions")).Single().GetProperty("id").GetGuid();

        (await StatusAsync(client, item, "sprawdzany")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/file-versions/{version}/restore", null)).StatusCode);
        (await StatusAsync(client, item, "wydany")).EnsureSuccessStatusCode();
        (await StatusAsync(client, item, "w_pracy")).EnsureSuccessStatusCode();   // revision B
        var refused = await client.PostAsync($"/api/file-versions/{version}/restore", null);
        Assert.Contains("current revision", await refused.Content.ReadAsStringAsync());
        Assert.Equal("two", await CurrentAsync(client, item));
    }

    [Fact]
    public async Task Only_who_may_edit_the_item_restores_and_only_an_administrator_deletes()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory, true);
        var item = await PartAsync(admin);
        await UploadAsync(admin, item, "one");
        await UploadAsync(admin, item, "two");
        var version = (await ListAsync(admin, item, "file-versions")).Single().GetProperty("id").GetGuid();

        var name = $"u{Guid.NewGuid():N}"[..14];
        await admin.CreateUserAsync(name, "strong-password-42");
        using var user = factory.CreateClient();
        await user.LoginAsync(name, "strong-password-42");
        Assert.Equal(["one"], await ContentsAsync(user, item));
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync($"/api/file-versions/{version}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync($"/api/file-versions/{version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync("/api/settings/file-versions")).StatusCode);
        (await admin.DeleteAsync($"/api/file-versions/{version}")).EnsureSuccessStatusCode();
        Assert.Empty(await ListAsync(admin, item, "file-versions"));
    }

    [Fact]
    public async Task A_deleted_item_takes_its_versions_along()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, true);
        (await client.PatchAsJsonAsync("/api/settings/recycle-bin", new { days = 0 })).EnsureSuccessStatusCode();
        var before = factory.FilesInStorage().Count();
        var item = await PartAsync(client);
        await UploadAsync(client, item, "one");
        await UploadAsync(client, item, "two");
        Assert.Equal(before + 2, factory.FilesInStorage().Count());
        (await client.DeleteAsync($"/api/items/{item}")).EnsureSuccessStatusCode();
        Assert.Equal(before, factory.FilesInStorage().Count());
    }

    [Fact]
    public async Task A_file_registered_over_a_kept_one_does_not_leave_a_false_version()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory, true);
        var item = await PartAsync(client);
        var shared = Path.Combine(factory.StorageRoot, "components", Name);
        Directory.CreateDirectory(Path.GetDirectoryName(shared)!);
        async Task RegisterAsync(string content)
        {
            await File.WriteAllTextAsync(shared, content);
            (await client.PostAsJsonAsync($"/api/items/{item}/attachments/register", new { filePath = shared, role = "cad" })).EnsureSuccessStatusCode();
        }
        await RegisterAsync("shared 1");
        await UploadAsync(client, item, "sent");
        Assert.Equal(["shared 1"], await ContentsAsync(client, item));
        await RegisterAsync("shared 2");
        Assert.Equal("shared 2", await CurrentAsync(client, item));
        Assert.Equal(["sent"], await ContentsAsync(client, item));
    }
}
