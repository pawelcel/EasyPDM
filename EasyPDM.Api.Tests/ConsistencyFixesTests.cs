using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Findings of the December 2026 review: operations that lost data or changed released data when
// something else happened at the same time, failed halfway, or concerned an item in no project.
[Collection("EasyPDM database")]
public class ConsistencyFixesTests
{
    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        return client;
    }

    private static async Task<NpgsqlConnection> OpenAsync()
    {
        var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static async Task ExecuteAsync(NpgsqlConnection conn, string sql, NpgsqlTransaction? tx = null)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid itemId, string name, string content, string? role)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name } };
        if (role is not null)
            form.Add(new StringContent(role), "role");
        return await client.PostAsync($"/api/items/{itemId}/attachments", form);
    }

    private static async Task<List<JsonElement>> AttachmentsAsync(HttpClient client, Guid itemId) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/items/{itemId}/attachments")).EnumerateArray().ToList();

    private static async Task<List<Guid>> ChildrenAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/items/{id}/children")).EnumerateArray()
            .Select(c => c.GetProperty("item").GetProperty("id").GetGuid()).ToList();

    private static async Task AddChildAsync(HttpClient client, Guid parent, Guid child, int quantity = 1) =>
        (await client.PostAsJsonAsync($"/api/items/{parent}/children", new { childId = child, quantity })).EnsureSuccessStatusCode();

    private static async Task<Guid> NodeInNoProjectAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/nodes", new { name, itemType = "part", properties = new { rodzaj = "Wykonywana" } });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Emptying_the_bin_leaves_an_item_that_is_being_restored()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var item = await admin.CreateNodeAsync(await admin.CreateProjectAsync($"Bin {Guid.NewGuid()}"), "Restored", "part");
        (await admin.DeleteAsync($"/api/items/{item}")).EnsureSuccessStatusCode();
        var batch = (await admin.RecycleBinEntryAsync(item))!.Value;

        // The restore as RecycleBin.RestoreAsync does it, held open while the bin is emptied.
        await using var conn = await OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ExecuteAsync(conn, $"SELECT 1 FROM recycle_bin_batches WHERE id = '{batch}' FOR UPDATE;", tx);
        await ExecuteAsync(conn, $"UPDATE items_all SET deleted_at = NULL, deleted_by = NULL, deleted_batch = NULL WHERE deleted_batch = '{batch}';", tx);
        await ExecuteAsync(conn, $"DELETE FROM recycle_bin_batches WHERE id = '{batch}';", tx);
        var emptying = admin.DeleteAsync("/api/recycle-bin");
        await Task.Delay(700);
        await tx.CommitAsync();
        (await emptying).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/items/{item}")).StatusCode);
    }

    [Fact]
    public async Task Restoring_never_closes_a_loop_in_the_structure()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var projectId = await admin.CreateProjectAsync($"Loop {Guid.NewGuid()}");
        var a = await admin.CreateNodeAsync(projectId, "A", "assembly");
        var b = await admin.CreateNodeAsync(projectId, "B", "assembly");
        var c = await admin.CreateNodeAsync(projectId, "C", "assembly");
        await AddChildAsync(admin, a, b);
        await AddChildAsync(admin, b, c);

        (await admin.DeleteAsync($"/api/items/{b}")).EnsureSuccessStatusCode();
        await AddChildAsync(admin, c, a);   // allowed: B is not there
        var restored = await admin.PostAsync($"/api/recycle-bin/{await admin.RecycleBinEntryAsync(b)}/restore", null);
        restored.EnsureSuccessStatusCode();

        // B is back, with one of its two links; the other would have made A contain itself.
        var links = (await ChildrenAsync(admin, a)).Count(x => x == b) + (await ChildrenAsync(admin, b)).Count(x => x == c);
        Assert.Equal([a], await ChildrenAsync(admin, c));
        Assert.Equal(1, links);
        Assert.Equal(1, (await restored.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("linksLeftOut").GetInt32());
    }

    // releasedWhen: the assembly is released before the part is deleted, after it, or not at all.
    [Theory]
    [InlineData("before", true)]
    [InlineData("after", false)]
    [InlineData("never", true)]
    [InlineData("after, then a new revision", true)]
    public async Task A_restored_part_does_not_enter_a_BOM_released_without_it(string releasedWhen, bool comesBackInto)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var projectId = await admin.CreateProjectAsync($"Approved {Guid.NewGuid()}");
        var assembly = await admin.CreateNodeAsync(projectId, "Korpus", "assembly");
        var kept = await admin.CreateNodeAsync(projectId, "Kept", "part");
        var part = await admin.CreateNodeAsync(projectId, "Os", "part");
        await AddChildAsync(admin, assembly, kept);
        await AddChildAsync(admin, assembly, part);
        async Task StatusAsync(Guid id, params string[] statuses)
        {
            foreach (var status in statuses)
                (await admin.PatchAsJsonAsync($"/api/items/{id}/status", new { status, promoteChildren = true })).EnsureSuccessStatusCode();
        }

        if (releasedWhen == "before")
            await StatusAsync(assembly, "sprawdzany", "wydany");
        (await admin.DeleteAsync($"/api/items/{part}")).EnsureSuccessStatusCode();
        if (releasedWhen.StartsWith("after"))
            await StatusAsync(assembly, "sprawdzany", "wydany");
        if (releasedWhen.EndsWith("revision"))
            await StatusAsync(assembly, "w_pracy");

        var restored = await admin.PostAsync($"/api/recycle-bin/{await admin.RecycleBinEntryAsync(part)}/restore", null);
        restored.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/items/{part}")).StatusCode);
        Assert.Equal(comesBackInto, (await ChildrenAsync(admin, assembly)).Contains(part));
        Assert.Equal(comesBackInto ? 0 : 1, (await restored.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("releasedLinksLeftOut").GetInt32());
    }

    [Fact]
    public async Task A_failed_replacement_keeps_the_file_that_was_there()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var item = await admin.CreateNodeAsync(await admin.CreateProjectAsync($"Replace {Guid.NewGuid()}"), "Plate", "part");
        (await UploadAsync(admin, item, "good.pdf", "the approved drawing", "pdf")).EnsureSuccessStatusCode();

        // The database refuses the new attachment after the old one has been taken out.
        await using var conn = await OpenAsync();
        await ExecuteAsync(conn, """
            CREATE OR REPLACE FUNCTION refuse_boom() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'refused for the test'; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER refuse_boom BEFORE INSERT ON item_attachments FOR EACH ROW WHEN (NEW.file_name = 'boom.pdf') EXECUTE FUNCTION refuse_boom();
            """);
        try
        {
            try { Assert.False((await UploadAsync(admin, item, "boom.pdf", "new", "pdf")).IsSuccessStatusCode); }
            catch (PostgresException) { /* the test server passes the exception through */ }
        }
        finally { await ExecuteAsync(conn, "DROP TRIGGER refuse_boom ON item_attachments; DROP FUNCTION refuse_boom();"); }

        var left = Assert.Single(await AttachmentsAsync(admin, item));
        Assert.Equal("good.pdf", left.GetProperty("fileName").GetString());
        Assert.Equal("the approved drawing", await admin.GetStringAsync($"/api/attachments/{left.GetProperty("id").GetGuid()}/file"));

        // And one that succeeds still takes its place, leaving no file behind.
        (await UploadAsync(admin, item, "better.pdf", "revised", "pdf")).EnsureSuccessStatusCode();
        Assert.Equal("better.pdf", Assert.Single(await AttachmentsAsync(admin, item)).GetProperty("fileName").GetString());
        Assert.Single(Directory.EnumerateFiles(factory.StorageRoot, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_part_is_not_duplicated_into_a_released_assembly()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var projectId = await admin.CreateProjectAsync($"Released {Guid.NewGuid()}");
        var body = await admin.CreateNodeAsync(projectId, "Korpus", "assembly");
        var shaft = await admin.CreateNodeAsync(projectId, "Os", "part");
        await AddChildAsync(admin, body, shaft, 2);
        Task<HttpResponseMessage> DuplicateAsync() =>
            admin.PostAsJsonAsync($"/api/items/{shaft}/duplicate", new { parentId = body, insertAfterOriginal = true });
        (await DuplicateAsync()).EnsureSuccessStatusCode();   // in progress: allowed, as before
        Assert.Equal(2, (await ChildrenAsync(admin, body)).Count);

        await using (var conn = await OpenAsync())
            await ExecuteAsync(conn, $"UPDATE items_all SET status = 'wydany' WHERE id = '{body}';");
        Assert.Equal(HttpStatusCode.BadRequest, (await DuplicateAsync()).StatusCode);
        Assert.Equal(2, (await ChildrenAsync(admin, body)).Count);
        // Outside the assembly a copy can still be made.
        (await admin.PostAsJsonAsync($"/api/items/{shaft}/duplicate", new { })).EnsureSuccessStatusCode();
    }

    // Every change of an item or its BOM, started while the item is being released: the release is
    // held open with the row changed, as the server does it, and committed once the change waits.
    [Theory]
    [InlineData("add")]
    [InlineData("create")]
    [InlineData("duplicate")]
    [InlineData("remove")]
    [InlineData("position")]
    [InlineData("reorder")]
    [InlineData("upload")]
    [InlineData("delete attachment")]
    [InlineData("name")]
    [InlineData("property")]
    [InlineData("delete property")]
    [InlineData("tag")]
    [InlineData("price")]
    public async Task Nothing_gets_into_an_item_while_it_is_being_released(string change)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var projectId = await admin.CreateProjectAsync($"Race {Guid.NewGuid()}");
        var item = await admin.CreateNodeAsync(projectId, "Korpus", "assembly");
        var first = await admin.CreateNodeAsync(projectId, "Os", "part");
        var second = await admin.CreateNodeAsync(projectId, "Plyta", "part");
        var outside = await admin.CreateNodeAsync(projectId, "Nowa", "part");
        await AddChildAsync(admin, item, first);
        await AddChildAsync(admin, item, second);
        (await UploadAsync(admin, item, "note.txt", "note", null)).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/items/{item}/properties", new { note = "a" })).EnsureSuccessStatusCode();
        var attachment = Assert.Single(await AttachmentsAsync(admin, item)).GetProperty("id").GetGuid();
        async Task<string> StateAsync()
        {
            var read = await admin.GetFromJsonAsync<JsonElement>($"/api/items/{item}");
            var bom = await admin.GetFromJsonAsync<JsonElement>($"/api/items/{item}/children");
            return string.Join("|", read.GetProperty("fileName"), read.GetProperty("properties"), read.GetProperty("tags"),
                string.Join(",", bom.EnumerateArray().Select(c => $"{c.GetProperty("item").GetProperty("id")}@{c.GetProperty("position")}")),
                string.Join(",", (await AttachmentsAsync(admin, item)).Select(x => x.GetProperty("fileName"))));
        }
        var before = await StateAsync();

        await using var conn = await OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ExecuteAsync(conn, $"UPDATE items_all SET status = 'wydany', owner_id = NULL, owner_locked = false WHERE id = '{item}';", tx);
        var asked = change switch
        {
            "add" => admin.PostAsJsonAsync($"/api/items/{item}/children", new { childId = outside, quantity = 1 }),
            "create" => admin.PostAsJsonAsync($"/api/projects/{projectId}/nodes", new { name = "New", itemType = "part", properties = new { rodzaj = "Wykonywana" }, parentId = item }),
            "duplicate" => admin.PostAsJsonAsync($"/api/items/{first}/duplicate", new { parentId = item, insertAfterOriginal = true }),
            "remove" => admin.DeleteAsync($"/api/items/{item}/children/{first}"),
            "position" => admin.PatchAsJsonAsync($"/api/items/{item}/children/{first}/position", new { position = 9 }),
            "reorder" => admin.PatchAsJsonAsync($"/api/items/{item}/children/reorder", new { childIds = new[] { second, first } }),
            "upload" => UploadAsync(admin, item, "late.step", "late", "step"),
            "delete attachment" => admin.DeleteAsync($"/api/attachments/{attachment}"),
            "name" => admin.PatchAsJsonAsync($"/api/items/{item}/name", new { name = "Renamed" }),
            "property" => admin.PatchAsJsonAsync($"/api/items/{item}/properties", new { note = "b" }),
            "delete property" => admin.DeleteAsync($"/api/items/{item}/properties/note"),
            "tag" => admin.PostAsJsonAsync($"/api/items/{item}/tags", new { name = "late" }),
            _ => admin.PatchAsJsonAsync($"/api/items/{item}/properties", new { price = 5 }),
        };
        await Task.Delay(500);
        await tx.CommitAsync();
        var answer = await asked;

        // The price may change in any status; it has waited, and goes in.
        Assert.Equal(change == "price" ? HttpStatusCode.OK : HttpStatusCode.BadRequest, answer.StatusCode);
        if (change != "price")
            Assert.Equal(before, await StateAsync());
        Assert.Single(Directory.EnumerateFiles(factory.StorageRoot, "*", SearchOption.AllDirectories));
    }

    // The other way round: the component is being added when the assembly is sent to review.
    [Fact]
    public async Task An_assembly_is_not_approved_with_a_component_added_meanwhile()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var projectId = await admin.CreateProjectAsync($"Race two {Guid.NewGuid()}");
        var assembly = await admin.CreateNodeAsync(projectId, "Korpus", "assembly");
        var part = await admin.CreateNodeAsync(projectId, "Os", "part");

        await using var conn = await OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ExecuteAsync(conn, $"SELECT 1 FROM items_all WHERE id = '{assembly}' FOR NO KEY UPDATE;", tx);
        await ExecuteAsync(conn, $"INSERT INTO item_relations (parent_id, child_id, quantity, position) VALUES ('{assembly}', '{part}', 1, 1);", tx);
        var review = admin.PatchAsJsonAsync($"/api/items/{assembly}/status", new { status = "sprawdzany" });
        await Task.Delay(500);
        await tx.CommitAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await review).StatusCode);
        Assert.Equal("w_pracy", (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{assembly}")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_archive_that_lacks_files_says_which()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var item = await admin.CreateNodeAsync(await admin.CreateProjectAsync($"Zip {Guid.NewGuid()}"), "Plate", "part");
        (await UploadAsync(admin, item, "here.txt", "here", null)).EnsureSuccessStatusCode();
        (await UploadAsync(admin, item, "gone.txt", "gone", null)).EnsureSuccessStatusCode();
        async Task<Dictionary<string, string>> ZipAsync()
        {
            using var zip = new ZipArchive(new MemoryStream(await admin.GetByteArrayAsync($"/api/items/{item}/documentation")));
            return zip.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open()).ReadToEnd());
        }
        Assert.Equal(["gone.txt", "here.txt"], (await ZipAsync()).Keys.Order());

        foreach (var file in Directory.EnumerateFiles(factory.StorageRoot, "*", SearchOption.AllDirectories))
            if (await File.ReadAllTextAsync(file) == "gone")
                File.Delete(file);
        var archive = await ZipAsync();
        Assert.Equal(["here.txt", "MISSING FILES.txt"], archive.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Contains("- gone.txt", archive["MISSING FILES.txt"]);
        Assert.DoesNotContain("here.txt", archive["MISSING FILES.txt"]);
    }

    [Fact]
    public async Task A_deleted_CAD_file_is_no_longer_the_current_one()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var item = await admin.CreateNodeAsync(await admin.CreateProjectAsync($"Cad {Guid.NewGuid()}"), "Plate", "part");
        async Task<(string Local, string? Current)> CheckAsync(string content)
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(content)));
            var response = await admin.PostAsJsonAsync("/api/items/cad-versions", new { components = new[] { new { itemId = item, fileHash = hash } } });
            var entry = (await response.Content.ReadFromJsonAsync<JsonElement>())[0];
            var current = entry.GetProperty("current");
            return (entry.GetProperty("local").GetString()!, current.ValueKind == JsonValueKind.Null ? null : current.GetProperty("fileName").GetString());
        }
        (await UploadAsync(admin, item, "1(Plate).A.FCStd", "a", "cad")).EnsureSuccessStatusCode();
        (await UploadAsync(admin, item, "1(Plate).B.FCStd", "b", "cad")).EnsureSuccessStatusCode();
        Assert.Equal(("older", "1(Plate).B.FCStd"), await CheckAsync("a"));

        async Task DeleteAsync(string name) => (await admin.DeleteAsync("/api/attachments/"
            + (await AttachmentsAsync(admin, item)).Single(x => x.GetProperty("fileName").GetString() == name).GetProperty("id").GetGuid())).EnsureSuccessStatusCode();
        await DeleteAsync("1(Plate).B.FCStd");
        Assert.Equal(("current", "1(Plate).A.FCStd"), await CheckAsync("a"));
        Assert.Equal(("unknown", "1(Plate).A.FCStd"), await CheckAsync("b"));
        await DeleteAsync("1(Plate).A.FCStd");
        Assert.Equal(("none", null), await CheckAsync("a"));
    }

    [Fact]
    public async Task A_CAD_request_goes_to_one_tab()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var ticket = Guid.NewGuid().ToString();
        (await admin.PutAsJsonAsync("/api/cad-requests", new { runId = "run", ticket, mode = "create", name = "x" })).EnsureSuccessStatusCode();
        async Task<bool> TakeAsync(string tab) =>
            (await (await admin.PostAsJsonAsync("/api/cad-requests/take", new { ticket, tab })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("matched").GetBoolean();

        Assert.True(await TakeAsync("first"));
        Assert.False(await TakeAsync("second"));
        Assert.True(await TakeAsync("first"));   // asking again: its first answer was lost on the way
        (await admin.DeleteAsync("/api/cad-requests")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task An_item_in_no_project_can_be_duplicated_and_lose_an_attachment()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var item = await NodeInNoProjectAsync(admin, "Loose part");
        (await UploadAsync(admin, item, "note.txt", "note", null)).EnsureSuccessStatusCode();
        var attachment = Assert.Single(await AttachmentsAsync(admin, item)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync($"/api/attachments/{attachment}")).StatusCode);
        Assert.Empty(await AttachmentsAsync(admin, item));
        Assert.Equal(HttpStatusCode.Created,
            (await admin.PostAsJsonAsync($"/api/items/{item}/duplicate", new { insertAfterOriginal = true })).StatusCode);
    }

    [Fact]
    public async Task An_item_is_found_by_its_number_with_and_without_the_zeros()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var item = await admin.CreateNodeAsync(await admin.CreateProjectAsync($"Zeros {Guid.NewGuid()}"), $"Pin {Guid.NewGuid()}", "part");
        int number;
        await using (var conn = await OpenAsync())
        await using (var cmd = new NpgsqlCommand($"UPDATE items_all SET item_number_prefix = 'QZ', item_number_digits = 6 WHERE id = '{item}' RETURNING item_number;", conn))
            number = (int)(await cmd.ExecuteScalarAsync())!;
        async Task<bool> FoundAsync(string search) => (await admin.GetFromJsonAsync<JsonElement>($"/api/items?search={search}"))
            .EnumerateArray().Any(i => i.GetProperty("id").GetGuid() == item);

        Assert.True(await FoundAsync($"QZ{number:D6}"));
        Assert.True(await FoundAsync($"QZ{number}"));
        Assert.False(await FoundAsync($"QZ{number:D9}"));
    }

    [Fact]
    public async Task One_language_saved_many_times_at_once_is_added_once()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var name = "Język " + Guid.NewGuid().ToString("N")[..6];
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => admin.PostAsJsonAsync("/api/project-languages",
            new { name = i % 2 == 0 ? name : name.ToUpperInvariant(), code = "X" + (char)('A' + i) + "Q" })));
        var created = answers.Where(r => r.StatusCode == HttpStatusCode.Created).ToList();
        foreach (var r in created)
            await admin.DeleteAsync($"/api/project-languages/{(await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32()}");
        Assert.Single(created);
        Assert.Equal(7, answers.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }
}
