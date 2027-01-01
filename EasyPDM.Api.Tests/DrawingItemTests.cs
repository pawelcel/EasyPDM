using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Drawings as items of their own (migration 109): number, revision and status of their own, links to
// what they show, and the "to be checked" mark when that gets a new revision.
[Collection("EasyPDM database")]
public class DrawingItemTests
{
    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> task)
    {
        var response = await task;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage!.RequestUri}: {(int)response.StatusCode} {text}");
        return text == "" ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }

    private static Task<JsonElement> StatusAsync(HttpClient client, Guid item, string status) =>
        Ok(client.PatchAsJsonAsync($"/api/items/{item}/status", new { status }));

    private static async Task ReleaseAsync(HttpClient client, Guid item)
    {
        await StatusAsync(client, item, "sprawdzany");
        await StatusAsync(client, item, "wydany");
    }

    private static async Task<List<JsonElement>> LinksAsync(HttpClient client, Guid item) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/items/{item}/drawing-links")).EnumerateArray()];

    private static async Task<JsonElement> ListedAsync(HttpClient client, Guid project, Guid item) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/items?projectId={project}")).EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == item);

    private static Task<JsonElement> LinkAsync(HttpClient client, Guid drawing, Guid item) =>
        Ok(client.PostAsJsonAsync($"/api/items/{drawing}/shown-items", new { itemId = item }));

    private static Task<JsonElement> UploadAsync(HttpClient client, Guid item, string content, string name, string role) =>
        Ok(client.PostAsync($"/api/items/{item}/attachments", new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name }, { new StringContent(role), "role" },
        }));

    private static async Task<List<string>> HistoryAsync(HttpClient client, Guid item) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/items/{item}/history")).EnumerateArray().Select(h => h.GetProperty("type").GetString()!)];

    [Fact]
    public async Task A_drawing_has_a_number_with_its_prefix_a_status_and_a_document_number_the_search_finds()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync("Drawings " + Guid.NewGuid());
        await Ok(admin.PatchAsJsonAsync("/api/settings/item-number-prefixes/Rysunek", new { prefix = "R" }));
        try
        {
            var number = "GAS-" + Guid.NewGuid().ToString("N")[..8];
            var made = await Ok(admin.PostAsJsonAsync($"/api/projects/{project}/nodes",
                new { name = "Diagram", itemType = "drawing", properties = new { documentNumber = number } }));
            var id = made.GetProperty("id").GetGuid();
            Assert.Equal("R", made.GetProperty("itemNumberPrefix").GetString());

            var found = (await admin.GetFromJsonAsync<JsonElement>($"/api/items?search={number.ToLowerInvariant()}")).EnumerateArray().Single();
            Assert.Equal(id, found.GetProperty("id").GetGuid());
            Assert.Equal("drawing", found.GetProperty("itemType").GetString());
            Assert.Equal("w_pracy", found.GetProperty("status").GetString());
            Assert.Equal("A", found.GetProperty("revisionLabel").GetString());

            await ReleaseAsync(admin, id);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"/api/items/{id}/name", new { name = "Other" })).StatusCode);
            await StatusAsync(admin, id, "w_pracy");
            Assert.Equal("B", (await ListedAsync(admin, project, id)).GetProperty("revisionLabel").GetString());
        }
        finally
        {
            await admin.PatchAsJsonAsync("/api/settings/item-number-prefixes/Rysunek", new { prefix = (string?)null });
        }
    }

    [Fact]
    public async Task A_new_revision_of_an_item_marks_its_drawings_until_somebody_checks_them()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync("Drawings " + Guid.NewGuid());
        var part = await admin.CreateNodeAsync(project, "Shaft", "part");
        var other = await admin.CreateNodeAsync(project, "Hub", "part");
        var drawing = await admin.CreateNodeAsync(project, "Shaft and hub", "drawing");
        await LinkAsync(admin, drawing, part);
        await LinkAsync(admin, drawing, part); // once more changes nothing
        await LinkAsync(admin, drawing, other);
        await ReleaseAsync(admin, part);
        await ReleaseAsync(admin, drawing);
        Assert.False((await ListedAsync(admin, project, drawing)).GetProperty("toCheck").GetBoolean());

        await StatusAsync(admin, part, "w_pracy");
        Assert.True((await ListedAsync(admin, project, drawing)).GetProperty("toCheck").GetBoolean());
        var shown = (await LinksAsync(admin, drawing)).Single(l => l.GetProperty("toCheck").GetBoolean());
        Assert.Equal(part, shown.GetProperty("id").GetGuid());
        Assert.Equal(("A", "B"), (shown.GetProperty("checkedRevisionLabel").GetString(), shown.GetProperty("shownRevisionLabel").GetString()));
        var ofPart = Assert.Single(await LinksAsync(admin, part));
        Assert.Equal(drawing, ofPart.GetProperty("id").GetGuid());
        Assert.True(ofPart.GetProperty("toCheck").GetBoolean());
        // The mark says so and blocks nothing; the drawing stays released.
        Assert.Equal("wydany", (await ListedAsync(admin, project, drawing)).GetProperty("status").GetString());

        // Not a revision the item does not have yet, and the one before it does not clear the mark.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/items/{drawing}/shown-items/{part}/checked", new { revision = 3 })).StatusCode);
        await Ok(admin.PostAsJsonAsync($"/api/items/{drawing}/shown-items/{part}/checked", new { revision = 1 }));
        Assert.True((await ListedAsync(admin, project, drawing)).GetProperty("toCheck").GetBoolean());
        await Ok(admin.PostAsJsonAsync($"/api/items/{drawing}/shown-items/{part}/checked", new { revision = 2 }));
        Assert.False((await ListedAsync(admin, project, drawing)).GetProperty("toCheck").GetBoolean());

        var history = await HistoryAsync(admin, drawing);
        Assert.Equal(2, history.Count(h => h == "drawing_linked"));
        Assert.Single(history, "drawing_checked");
    }

    [Fact]
    public async Task What_a_drawing_shows_changes_only_while_it_is_in_progress_and_it_never_enters_a_BOM()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync("Drawings " + Guid.NewGuid());
        var assembly = await admin.CreateNodeAsync(project, "Gearbox", "assembly");
        var part = await admin.CreateNodeAsync(project, "Shaft", "part");
        var drawing = await admin.CreateNodeAsync(project, "Sheet", "drawing");
        var folder = await admin.CreateNodeAsync(project, "Papers", "folder");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/items/{assembly}/children", new { childId = drawing })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/items/{drawing}/shown-items", new { itemId = folder })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/items/{drawing}/shown-items", new { itemId = drawing })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/items/{part}/shown-items", new { itemId = assembly })).StatusCode);
        await Ok(admin.PostAsJsonAsync($"/api/items/{folder}/children", new { childId = drawing }));
        await LinkAsync(admin, drawing, assembly);

        await ReleaseAsync(admin, drawing);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/items/{drawing}/shown-items", new { itemId = part })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/items/{drawing}/shown-items/{assembly}")).StatusCode);
        await StatusAsync(admin, drawing, "w_pracy");
        await Ok(admin.DeleteAsync($"/api/items/{drawing}/shown-items/{assembly}"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/items/{drawing}/shown-items/{assembly}")).StatusCode);
        Assert.Empty(await LinksAsync(admin, assembly));
        Assert.Contains("drawing_unlinked", await HistoryAsync(admin, drawing));
    }

    [Fact]
    public async Task The_documentation_of_an_assembly_holds_the_drawings_of_its_parts_and_names_the_unreleased_ones()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync("Drawings " + Guid.NewGuid());
        var assembly = await admin.CreateNodeAsync(project, "Gearbox", "assembly");
        var part = await admin.CreateNodeAsync(project, "Shaft", "part", assembly);
        var drawing = await admin.CreateNodeAsync(project, "Sheet", "drawing");
        var unrelated = await admin.CreateNodeAsync(project, "Diagram", "drawing");
        await LinkAsync(admin, drawing, part);
        await UploadAsync(admin, drawing, "first", "GAS-0106.dwg", "drawing");
        await UploadAsync(admin, unrelated, "x", "GAS-0200.dwg", "drawing");

        // The second revision under the same name leaves the file of the first where it is.
        await ReleaseAsync(admin, drawing);
        await StatusAsync(admin, drawing, "w_pracy");
        await UploadAsync(admin, drawing, "second", "GAS-0106.dwg", "drawing");

        var unreleased = (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{assembly}/documentation/unreleased")).EnumerateArray();
        Assert.Equal(drawing, Assert.Single(unreleased).GetProperty("id").GetGuid());

        async Task<Dictionary<string, string>> ZipAsync(string url)
        {
            using var zip = new ZipArchive(new MemoryStream(await admin.GetByteArrayAsync(url)));
            return zip.Entries.ToDictionary(e => e.Name, e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); });
        }
        var files = await ZipAsync($"/api/items/{assembly}/documentation");
        Assert.Equal(("second", "first"), (files["GAS-0106.dwg"], files["GAS-0106.A.dwg"]));
        Assert.DoesNotContain("GAS-0200.dwg", files.Keys);
        Assert.Contains("GAS-0200.dwg", (await ZipAsync($"/api/items/{unrelated}/documentation")).Keys);

        // In the recycle bin it is gone from the part, and restoring brings the link back.
        await Ok(admin.DeleteAsync($"/api/items/{drawing}"));
        Assert.Empty(await LinksAsync(admin, part));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/items/{assembly}/documentation")).StatusCode);
        await Ok(admin.PostAsync($"/api/recycle-bin/{await admin.RecycleBinEntryAsync(drawing)}/restore", null));
        Assert.Single(await LinksAsync(admin, part));
    }

    // What a CAD add-on relies on when it sends a document that is only a drawing.
    [Fact]
    public async Task A_cad_program_can_send_a_drawing_to_a_new_drawing_item_and_to_an_existing_item()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/config")).GetProperty("drawingItems").GetBoolean());
        var project = await admin.CreateProjectAsync("CAD drawings " + Guid.NewGuid());

        var ticket = Guid.NewGuid();
        var drawing = (await Ok(admin.PostAsJsonAsync($"/api/projects/{project}/nodes", new { name = "Layout", itemType = "drawing", ticket }))).GetProperty("id").GetGuid();
        var answer = await admin.GetFromJsonAsync<JsonElement>($"/api/create-tickets/{ticket}");
        Assert.Equal("drawing", answer.GetProperty("itemType").GetString());
        Assert.False(answer.GetProperty("revisionInFileName").GetBoolean());

        var again = Guid.NewGuid();
        await Ok(admin.PostAsJsonAsync($"/api/create-tickets/{again}/attach-existing", new { itemId = drawing }));
        answer = await admin.GetFromJsonAsync<JsonElement>($"/api/create-tickets/{again}");
        Assert.True(answer.GetProperty("existing").GetBoolean());
        Assert.Equal("drawing", answer.GetProperty("itemType").GetString());

        Assert.Equal("Layout", (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{drawing}/title-block")).GetProperty("name").GetString());

        // The server tells an older copy of the drawing from the current one, as it does for a model.
        async Task SendAsync(string version) => await Ok(admin.PostAsync($"/api/items/{drawing}/attachments", new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(version)), "file", "Layout.FCStd" }, { new StringContent("drawing"), "role" }, { new StringContent(version), "contentVersion" },
        }));
        async Task<string?> LocalAsync(string version) =>
            (await Ok(admin.PostAsJsonAsync("/api/items/cad-versions", new { components = new[] { new { itemId = drawing, contentVersion = version } } })))[0].GetProperty("local").GetString();
        await SendAsync("first");
        await SendAsync("second");
        Assert.Equal("older", await LocalAsync("first"));
        Assert.Equal("current", await LocalAsync("second"));
    }
}
