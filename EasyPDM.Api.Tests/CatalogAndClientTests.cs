using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Clients with their folders and files, manufacturers with their products, and what each user
// keeps for themselves.
[Collection("EasyPDM database")]
public class CatalogAndClientTests
{
    private static async Task<JsonElement> SendAsync(HttpClient client, string method, string url, object? body = null, HttpStatusCode? expected = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null) request.Content = body as HttpContent ?? JsonContent.Create(body);
        var answer = await client.SendAsync(request);
        var text = await answer.Content.ReadAsStringAsync();
        Assert.True(expected is null ? answer.IsSuccessStatusCode : answer.StatusCode == expected, $"{method} {url}: {(int)answer.StatusCode} {text}");
        return answer.IsSuccessStatusCode && text != "" ? JsonDocument.Parse(text).RootElement : default;
    }

    private static MultipartFormDataContent FileForm(string name, string content, string? parentId = null)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name } };
        if (parentId is not null) form.Add(new StringContent(parentId), "parentId");
        return form;
    }

    private static string Id(JsonElement e) => e.GetProperty("id").ToString();

    // A client's own tree, and the one of a branch of it ("Name 2").
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Folders_and_files_of_a_client(bool ofBranch)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var client = "/api/clients/" + Id(await SendAsync(admin, "POST", "/api/clients", new { name = "Klient " + Guid.NewGuid() }));
        var branch = client + "/name2/" + Id(await SendAsync(admin, "POST", client + "/name2", new { name2 = "Zakład Łódź" }));
        var (here, there) = ofBranch ? (branch, client) : (client, branch);

        var folder = Id(await SendAsync(admin, "POST", here + "/nodes/folder", new { name = "Umowy" }));
        var inner = Id(await SendAsync(admin, "POST", here + "/nodes/folder", new { name = "2026", parentId = folder }));
        var file = Id(await SendAsync(admin, "POST", here + "/nodes/file", FileForm("Świadectwo.pdf", "treść", inner)));
        Assert.Equal("treść", await admin.GetStringAsync($"{here}/nodes/{file}/file"));

        var found = await SendAsync(admin, "GET", here + "/nodes/search?query=" + Uri.EscapeDataString("ŚWIADECTWO"));
        Assert.Equal("Umowy/2026/Świadectwo.pdf", Assert.Single(found.EnumerateArray()).GetProperty("path").GetString());
        Assert.Equal(3, (await SendAsync(admin, "GET", here + "/nodes")).GetArrayLength());
        // Each keeps its own: what is in one is not listed in the other.
        Assert.Equal(0, (await SendAsync(admin, "GET", there + "/nodes")).GetArrayLength());

        await SendAsync(admin, "PATCH", $"{here}/nodes/{file}", new { name = "Atest.pdf" });
        var download = await admin.GetAsync($"{here}/nodes/{file}/file");
        Assert.Contains("Atest.pdf", download.Content.Headers.ContentDisposition!.ToString());
        await SendAsync(admin, "PATCH", $"{here}/nodes/{file}", new { name = " " }, HttpStatusCode.BadRequest);
        // Not into somebody else's folder, nor into a file.
        var other = "/api/clients/" + Id(await SendAsync(admin, "POST", "/api/clients", new { name = "Inny " + Guid.NewGuid() }));
        await SendAsync(admin, "POST", other + "/nodes/folder", new { name = "x", parentId = folder }, HttpStatusCode.NotFound);
        await SendAsync(admin, "POST", other + "/nodes/file", FileForm("x.pdf", "x", folder), HttpStatusCode.NotFound);
        await SendAsync(admin, "POST", here + "/nodes/folder", new { name = "x", parentId = file }, HttpStatusCode.NotFound);
        await SendAsync(admin, "GET", $"{other}/nodes/{file}/file", expected: HttpStatusCode.NotFound);

        // A folder goes with everything in it, on the disk too.
        Assert.Single(factory.FilesInStorage());
        await SendAsync(admin, "DELETE", $"{here}/nodes/{folder}");
        Assert.Equal(0, (await SendAsync(admin, "GET", here + "/nodes")).GetArrayLength());
        Assert.Empty(factory.FilesInStorage());
        await SendAsync(admin, "DELETE", $"{here}/nodes/{folder}", expected: HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_client_goes_with_its_people_and_files_and_leaves_the_projects()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var name = "Klient " + Guid.NewGuid();
        var id = (await SendAsync(admin, "POST", "/api/clients", new { name, location = "Łódź" })).GetProperty("id").GetInt32();
        var client = "/api/clients/" + id;
        await SendAsync(admin, "POST", "/api/clients", new { name }, HttpStatusCode.Conflict);
        var branchId = (await SendAsync(admin, "POST", client + "/name2", new { name2 = "Oddział" })).GetProperty("id").GetInt32();
        var branch = client + "/name2/" + branchId;

        foreach (var place in new[] { client, branch })
        {
            var contact = place + "/contacts/" + Id(await SendAsync(admin, "POST", place + "/contacts", new { firstName = "Ewa", lastName = "Lis" }));
            await SendAsync(admin, "PATCH", contact, new { firstName = "Ewa", lastName = "Wilk", phone = "123" });
            var people = (await SendAsync(admin, "GET", place)).GetProperty("contacts");
            Assert.Equal("Wilk", Assert.Single(people.EnumerateArray()).GetProperty("lastName").GetString());
            await SendAsync(admin, "DELETE", contact);
            Assert.Equal(0, (await SendAsync(admin, "GET", place)).GetProperty("contacts").GetArrayLength());
            await SendAsync(admin, "PATCH", contact, new { lastName = "x" }, HttpStatusCode.NotFound);
            await SendAsync(admin, "POST", place + "/contacts", new { lastName = "Zostaje" });
            await SendAsync(admin, "POST", place + "/nodes/file", FileForm("a.pdf", place));
        }
        await SendAsync(admin, "PATCH", client, new { name = name + " SA", location = (string?)null });

        var project = Id(await SendAsync(admin, "POST", "/api/projects", new { name = "Dla klienta " + Guid.NewGuid(), clientId = id, clientName2Id = branchId }));
        // Only the projects the asking person may see.
        var username = "k" + Guid.NewGuid().ToString("N")[..10];
        await admin.CreateUserAsync(username, "haslo1234");
        using var user = factory.CreateClient();
        await user.LoginAsync(username, "haslo1234");
        foreach (var place in new[] { client, branch })
        {
            Assert.Equal(project, Id(Assert.Single((await SendAsync(admin, "GET", place)).GetProperty("projects").EnumerateArray())));
            Assert.Equal(0, (await SendAsync(user, "GET", place)).GetProperty("projects").GetArrayLength());
        }

        Assert.Equal(2, factory.FilesInStorage().Count());
        await SendAsync(admin, "DELETE", client);
        Assert.Empty(factory.FilesInStorage());
        await SendAsync(admin, "GET", client, expected: HttpStatusCode.NotFound);
        await SendAsync(admin, "GET", branch, expected: HttpStatusCode.NotFound);
        var left = (await SendAsync(admin, "GET", "/api/projects")).EnumerateArray().Single(p => Id(p) == project);
        Assert.Equal(JsonValueKind.Null, left.GetProperty("clientId").ValueKind);
    }

    [Fact]
    public async Task A_manufacturer_with_its_people_types_and_subtypes()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var name = "Producent " + Guid.NewGuid();
        var maker = "/api/manufacturers/" + Id(await SendAsync(admin, "POST", "/api/manufacturers", new { name }));
        var other = "/api/manufacturers/" + Id(await SendAsync(admin, "POST", "/api/manufacturers", new { name = name + " 2" }));
        await SendAsync(admin, "PATCH", other, new { name }, HttpStatusCode.Conflict);
        await SendAsync(admin, "PATCH", maker, new { name = name + " GmbH" });

        var contact = maker + "/contacts/" + Id(await SendAsync(admin, "POST", maker + "/contacts", new { lastName = "Lis" }));
        await SendAsync(admin, "PATCH", contact, new { lastName = "Wilk", email = "wilk@example.com" });
        var typeId = Id(await SendAsync(admin, "POST", maker + "/product-types", new { name = "Siłowniki" }));
        var type = maker + "/product-types/" + typeId;
        await SendAsync(admin, "POST", maker + "/product-types", new { name = "Siłowniki" }, HttpStatusCode.Conflict);
        await SendAsync(admin, "PATCH", type, new { name = "Siłowniki DSBC" });
        var subtype = type + "/subtypes/" + Id(await SendAsync(admin, "POST", type + "/subtypes", new { name = "DSBC-32" }));
        await SendAsync(admin, "POST", type + "/subtypes", new { name = "DSBC-32" }, HttpStatusCode.Conflict);
        await SendAsync(admin, "PATCH", subtype, new { name = "DSBC-40" });
        // Only through the manufacturer it belongs to.
        await SendAsync(admin, "PATCH", $"{other}/product-types/{typeId}", new { name = "x" }, HttpStatusCode.NotFound);
        await SendAsync(admin, "POST", $"{other}/product-types/{typeId}/subtypes", new { name = "x" }, HttpStatusCode.NotFound);
        await SendAsync(admin, "DELETE", $"{other}/product-types/{typeId}");

        var shown = await SendAsync(admin, "GET", maker);
        Assert.Equal(name + " GmbH", shown.GetProperty("name").GetString());
        Assert.Equal("Wilk", Assert.Single(shown.GetProperty("contacts").EnumerateArray()).GetProperty("lastName").GetString());
        var shownType = Assert.Single(shown.GetProperty("productTypes").EnumerateArray());
        Assert.Equal("Siłowniki DSBC", shownType.GetProperty("name").GetString());
        Assert.Equal("DSBC-40", Assert.Single(shownType.GetProperty("subtypes").EnumerateArray()).GetProperty("name").GetString());

        await SendAsync(admin, "DELETE", subtype);
        await SendAsync(admin, "DELETE", contact);
        await SendAsync(admin, "DELETE", type);
        shown = await SendAsync(admin, "GET", maker);
        Assert.Equal((0, 0), (shown.GetProperty("contacts").GetArrayLength(), shown.GetProperty("productTypes").GetArrayLength()));
        await SendAsync(admin, "DELETE", maker);
        await SendAsync(admin, "GET", maker, expected: HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Filters_and_notifications_are_each_persons_own()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var mark = Guid.NewGuid().ToString("N")[..8];
        var ewaId = await admin.CreateUserAsync("ewa" + mark, "haslo1234");
        await admin.CreateUserAsync("jan" + mark, "haslo1234");
        using var ewa = factory.CreateClient();
        using var jan = factory.CreateClient();
        await ewa.LoginAsync("ewa" + mark, "haslo1234");
        await jan.LoginAsync("jan" + mark, "haslo1234");

        var filter = Id(await SendAsync(ewa, "POST", "/api/saved-filters", new { name = "Stal", filters = new { material = "S235" } }));
        // The same name replaces it.
        Assert.Equal(filter, Id(await SendAsync(ewa, "POST", "/api/saved-filters", new { name = "Stal", filters = new { material = "S355" } })));
        var saved = Assert.Single((await SendAsync(ewa, "GET", "/api/saved-filters")).EnumerateArray());
        Assert.Equal("S355", saved.GetProperty("filters").GetProperty("material").GetString());
        Assert.Equal(0, (await SendAsync(jan, "GET", "/api/saved-filters")).GetArrayLength());
        await SendAsync(jan, "DELETE", "/api/saved-filters/" + filter, expected: HttpStatusCode.NotFound);
        await SendAsync(ewa, "DELETE", "/api/saved-filters/" + filter);
        Assert.Equal(0, (await SendAsync(ewa, "GET", "/api/saved-filters")).GetArrayLength());

        async Task<(long Unread, List<string> Ids)> NotificationsAsync(HttpClient who)
        {
            var list = await SendAsync(who, "GET", "/api/notifications");
            return (list.GetProperty("unreadCount").GetInt64(), list.GetProperty("items").EnumerateArray().Select(Id).ToList());
        }
        await admin.GrantProjectAccessAsync(await admin.CreateProjectAsync("A " + mark), ewaId);
        await admin.GrantProjectAccessAsync(await admin.CreateProjectAsync("B " + mark), ewaId);
        var (unread, ids) = await NotificationsAsync(ewa);
        Assert.Equal((2L, 2), (unread, ids.Count));
        // Somebody else's are left alone.
        await SendAsync(jan, "POST", $"/api/notifications/{ids[0]}/read");
        await SendAsync(jan, "DELETE", $"/api/notifications/{ids[0]}");
        await SendAsync(jan, "POST", "/api/notifications/read-all");
        Assert.Equal((2L, 2), ((await NotificationsAsync(ewa)).Unread, (await NotificationsAsync(ewa)).Ids.Count));
        await SendAsync(ewa, "POST", $"/api/notifications/{ids[0]}/read");
        Assert.Equal(1, (await NotificationsAsync(ewa)).Unread);
        await SendAsync(ewa, "DELETE", $"/api/notifications/{ids[0]}");
        Assert.Equal([ids[1]], (await NotificationsAsync(ewa)).Ids);
        await SendAsync(ewa, "POST", "/api/notifications/read-all");
        Assert.Equal(0, (await NotificationsAsync(ewa)).Unread);

        await SendAsync(ewa, "PATCH", "/api/notification-preferences", new { type = "project_assigned", enabled = false });
        var preferences = (await SendAsync(ewa, "GET", "/api/notification-preferences")).EnumerateArray().ToList();
        Assert.False(preferences.Single(p => p.GetProperty("type").GetString() == "project_assigned").GetProperty("enabled").GetBoolean());
        await admin.GrantProjectAccessAsync(await admin.CreateProjectAsync("C " + mark), ewaId);
        Assert.Equal([ids[1]], (await NotificationsAsync(ewa)).Ids);
        await SendAsync(ewa, "PATCH", "/api/notification-preferences", new { type = "nieznany", enabled = false }, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Where_an_item_is_used_its_number_the_order_of_a_project_and_the_logs()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync("Struktura " + Guid.NewGuid());
        var top = await admin.CreateNodeAsync(project, "Maszyna", "assembly");
        var middle = await admin.CreateNodeAsync(project, "Zespół", "assembly", top);
        var part = await admin.CreateNodeAsync(project, "Wałek", "part", middle);

        // At every level, not only straight above.
        var usedIn = (await SendAsync(admin, "GET", $"/api/items/{part}/used-in")).EnumerateArray().Select(i => i.GetProperty("fileName").GetString());
        Assert.Equal(["Maszyna", "Zespół"], usedIn);
        var number = (await SendAsync(admin, "GET", $"/api/items/{part}")).GetProperty("itemNumber").GetInt32();
        Assert.Equal(part.ToString(), Id(await SendAsync(admin, "GET", $"/api/items/by-number/{number}")));
        await SendAsync(admin, "GET", "/api/items/by-number/999999999", expected: HttpStatusCode.NotFound);

        var second = await admin.CreateNodeAsync(project, "Druga", "part");
        await SendAsync(admin, "PATCH", $"/api/projects/{project}/roots/reorder", new { itemIds = new[] { second } }, HttpStatusCode.BadRequest);
        await SendAsync(admin, "PATCH", $"/api/projects/{project}/roots/reorder", new { itemIds = new[] { second, top } });
        await SendAsync(admin, "PATCH", $"/api/items/{part}/visibility", new { showInTree = true });
        Assert.True((await SendAsync(admin, "GET", $"/api/items/{part}")).GetProperty("showInTree").GetBoolean());

        var ticket = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Accepted, (await admin.GetAsync($"/api/drawing-tickets/{ticket}")).StatusCode);
        await SendAsync(admin, "POST", $"/api/drawing-tickets/{ticket}/resolve", new { itemId = part, exportPdf = true });
        Assert.Contains(part.ToString(), await admin.GetStringAsync($"/api/drawing-tickets/{ticket}"));

        var days = (await SendAsync(admin, "GET", "/api/settings/logs")).EnumerateArray().Select(d => d.GetProperty("date").GetString()).ToList();
        Assert.NotEmpty(days);
        var log = await SendAsync(admin, "GET", $"/api/settings/logs/{days[0]}?lines=1");
        Assert.Equal(1, log.GetProperty("lines").GetArrayLength());
        Assert.NotEqual("", await admin.GetStringAsync($"/api/settings/logs/{days[0]}/download"));
        await SendAsync(admin, "GET", "/api/settings/logs/..%2Fsecret", expected: HttpStatusCode.BadRequest);
        await SendAsync(admin, "GET", "/api/settings/logs/1999-01-01", expected: HttpStatusCode.NotFound);
    }
}
