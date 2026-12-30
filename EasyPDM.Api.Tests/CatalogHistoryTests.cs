using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Who changed a project, client, manufacturer, process or material (CatalogHistory.cs): every way of
// changing one leaves an entry, a save that changes nothing leaves none, and the phone, e-mail and
// address of a contact are never copied into the history.
[Collection("EasyPDM database")]
public class CatalogHistoryTests
{
    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        return admin;
    }

    private static async Task<JsonElement> JsonAsync(Task<HttpResponseMessage> sent)
    {
        var response = await sent;
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage!.Method} {response.RequestMessage.RequestUri}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var text = await response.Content.ReadAsStringAsync();
        return text == "" ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task<int> IdAsync(Task<HttpResponseMessage> sent) => (await JsonAsync(sent)).GetProperty("id").GetInt32();

    // Oldest first: "change|part|label|field|old|new", without the empty ones at the end.
    private static async Task<List<string>> HistoryAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/{path}/history")).EnumerateArray().Reverse()
            .Select(e => string.Join("|", new[] { "change", "part", "label", "field", "oldValue", "newValue" }.Select(n => e.GetProperty(n).GetString() ?? "")).TrimEnd('|'))
            .ToList();

    private static MultipartFormDataContent Form(string name) =>
        new() { { new ByteArrayContent(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString())), "file", name } };

    [Fact]
    public async Task Everything_done_to_a_client_is_in_its_history()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        var name = $"Client {Guid.NewGuid():N}";
        var id = await IdAsync(admin.PostAsJsonAsync("/api/clients", new { name, location = "Gdynia" }));
        var url = $"/api/clients/{id}";
        await JsonAsync(admin.PatchAsJsonAsync(url, new { name, location = "Gdynia" }));
        await JsonAsync(admin.PatchAsJsonAsync(url, new { name = name + "x", location = "Sopot" }));
        var contact = await IdAsync(admin.PostAsJsonAsync($"{url}/contacts", new { firstName = "Anna", lastName = "Nowak", phone = "111222333" }));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/contacts/{contact}", new { firstName = "Anna", lastName = "Nowak", phone = "444555666", email = "anna@example.com", address = "Long Street 1" }));
        await JsonAsync(admin.DeleteAsync($"{url}/contacts/{contact}"));
        var branch = await IdAsync(admin.PostAsJsonAsync($"{url}/name2", new { name2 = "North" }));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/name2/{branch}", new { name2 = "South", location = "Hel" }));
        var other = await IdAsync(admin.PostAsJsonAsync($"{url}/name2/{branch}/contacts", new { firstName = "Jan" }));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/name2/{branch}/contacts/{other}", new { firstName = "Jan", position = "Buyer" }));
        await JsonAsync(admin.DeleteAsync($"{url}/name2/{branch}/contacts/{other}"));
        var folder = (await JsonAsync(admin.PostAsJsonAsync($"{url}/nodes/folder", new { name = "Offers" }))).GetProperty("id").GetGuid();
        var inside = Form("a.txt");
        inside.Add(new StringContent(folder.ToString()), "parentId");
        await JsonAsync(admin.PostAsync($"{url}/nodes/file", inside));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/nodes/{folder}", new { name = "Old offers" }));
        await JsonAsync(admin.DeleteAsync($"{url}/nodes/{folder}"));
        var own = (await JsonAsync(admin.PostAsJsonAsync($"{url}/name2/{branch}/nodes/folder", new { name = "Drawings" }))).GetProperty("id").GetGuid();
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/name2/{branch}/nodes/{own}", new { name = "Plans" }));
        await JsonAsync(admin.DeleteAsync($"{url}/name2/{branch}/nodes/{own}"));
        await JsonAsync(admin.PostAsync($"{url}/name2/{branch}/nodes/file", Form("b.txt")));
        await JsonAsync(admin.DeleteAsync($"{url}/name2/{branch}"));
        await JsonAsync(admin.DeleteAsync(url));

        var history = await HistoryAsync(admin, $"clients/{id}");
        Assert.Equal(
        [
            "created", $"changed|||name|{name}|{name}x", "changed|||location|Gdynia|Sopot",
            "added|contact|Anna Nowak", "changed|contact|Anna Nowak|email", "changed|contact|Anna Nowak|phone", "changed|contact|Anna Nowak|address", "removed|contact|Anna Nowak",
            "added|name2|North", "changed|name2|North|name|North|South", "changed|name2|North|location||Hel",
            "added|contact|Jan", "changed|contact|Jan|position", "removed|contact|Jan",
            "added|folder|Offers", "added|file|a.txt", "changed|folder|Offers|name|Offers|Old offers", "removed|folder|Old offers",
            "added|folder|Drawings", "changed|folder|Drawings|name|Drawings|Plans", "removed|folder|Plans",
            "added|file|b.txt", "removed|name2|South", "deleted",
        ], Sorted(history));
    }

    // The fields changed by one save come in no particular order.
    private static List<string> Sorted(List<string> history)
    {
        var order = new[] { "name", "location", "email", "phone", "address" };
        int Rank(string e) => Array.IndexOf(order, e.Split('|').ElementAtOrDefault(3) ?? "");
        string Group(string e) => string.Join("|", e.Split('|').Take(3));
        var result = new List<string>();
        for (var i = 0; i < history.Count;)
        {
            var run = history.Skip(i).TakeWhile(e => e.StartsWith("changed") && Group(e) == Group(history[i])).ToList();
            if (run.Count == 0) run = [history[i]];
            result.AddRange(run.OrderBy(Rank));
            i += run.Count;
        }
        return result;
    }

    [Fact]
    public async Task Everything_done_to_a_manufacturer_is_in_its_history_and_in_that_of_the_catalog()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        var name = $"Maker {Guid.NewGuid():N}";
        var id = await IdAsync(admin.PostAsJsonAsync("/api/manufacturers", new { name }));
        var url = $"/api/manufacturers/{id}";
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/manufacturers", new { name })).StatusCode);
        await JsonAsync(admin.PatchAsJsonAsync(url, new { name = name + "x" }));
        var contact = await IdAsync(admin.PostAsJsonAsync($"{url}/contacts", new { lastName = "Kowalska" }));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/contacts/{contact}", new { lastName = "Kowalska", phone = "1" }));
        await JsonAsync(admin.DeleteAsync($"{url}/contacts/{contact}"));
        var type = await IdAsync(admin.PostAsJsonAsync($"{url}/product-types", new { name = "NU" }));
        var second = await IdAsync(admin.PostAsJsonAsync($"{url}/product-types", new { name = "NJ" }));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PatchAsJsonAsync($"{url}/product-types/{second}", new { name = "NU" })).StatusCode);
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/product-types/{type}", new { name = "NUP" }));
        var sub = await IdAsync(admin.PostAsJsonAsync($"{url}/product-types/{type}/subtypes", new { name = "204" }));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/product-types/{type}/subtypes/{sub}", new { name = "205" }));
        await JsonAsync(admin.DeleteAsync($"{url}/product-types/{type}/subtypes/{sub}"));
        await IdAsync(admin.PostAsJsonAsync($"{url}/product-types/{type}/subtypes", new { name = "206" }));
        await JsonAsync(admin.DeleteAsync($"{url}/product-types/{type}"));
        await JsonAsync(admin.DeleteAsync(url));
        await JsonAsync(admin.DeleteAsync(url));

        Assert.Equal(
        [
            "created", $"changed|||name|{name}|{name}x", "added|contact|Kowalska", "changed|contact|Kowalska|phone", "removed|contact|Kowalska",
            "added|product_type|NU", "added|product_type|NJ", "changed|product_type|NU|name|NU|NUP",
            "added|product_subtype|NUP / 204", "changed|product_subtype|NUP / 204|name|204|205", "removed|product_subtype|NUP / 205",
            "added|product_subtype|NUP / 206", "removed|product_type|NUP", "deleted",
        ], await HistoryAsync(admin, $"manufacturers/{id}"));

        var newest = (await admin.GetFromJsonAsync<JsonElement>("/api/manufacturers/history"))[0];
        Assert.Equal((name + "x", "deleted"), (newest.GetProperty("entityName").GetString(), newest.GetProperty("change").GetString()));
        Assert.False(string.IsNullOrEmpty(newest.GetProperty("userName").GetString()));
    }

    [Fact]
    public async Task Everything_done_to_a_process_is_in_its_history()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        var languages = (await admin.GetFromJsonAsync<JsonElement>("/api/project-languages")).EnumerateArray()
            .OrderByDescending(l => l.GetProperty("isDefault").GetBoolean()).Select(l => (Id: l.GetProperty("id").GetInt32(), Code: l.GetProperty("code").GetString())).ToList();
        var (first, second) = (languages[0], languages[1]);
        var id = await IdAsync(admin.PostAsJsonAsync("/api/processes", new { name = "Welding", forParts = true, forAssemblies = false }));
        var url = $"/api/processes/{id}";
        await JsonAsync(admin.PatchAsJsonAsync(url, new { name = "Welding", description = "TIG", forParts = true, forAssemblies = true }));
        object Texts(params (int Id, string Name)[] texts) => new { texts = texts.Select(t => new { languageId = t.Id, name = t.Name, description = "TIG" }) };
        await JsonAsync(admin.PutAsJsonAsync($"{url}/texts", new { texts = new object[] { new { languageId = first.Id, name = "Welding", description = "TIG" }, new { languageId = second.Id, name = "Other" } } }));
        await JsonAsync(admin.PutAsJsonAsync($"{url}/texts", Texts((first.Id, "Welding"))));
        await JsonAsync(admin.PutAsJsonAsync($"{url}/texts", Texts((first.Id, "Welding"))));
        await JsonAsync(admin.DeleteAsync(url));
        Assert.Equal(
        [
            "created", "changed|||for_assemblies|false|true", $"changed|text|{first.Code}: Welding|description||TIG",
            $"added|text|{second.Code}: Other", $"removed|text|{second.Code}: Other", "deleted",
        ], await HistoryAsync(admin, $"processes/{id}"));
    }

    [Fact]
    public async Task A_material_tells_its_changes_and_that_it_came_with_an_item()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        var name = $"Steel {Guid.NewGuid():N}";
        var id = await IdAsync(admin.PostAsJsonAsync("/api/materials", new { name }));
        await JsonAsync(admin.PatchAsJsonAsync($"/api/materials/{id}", new { name, group = "Steel", subgroup = "Bars" }));
        await JsonAsync(admin.DeleteAsync($"/api/materials/{id}"));
        Assert.Equal(["created", "changed|||group||Steel", "changed|||subgroup||Bars", "deleted"], await HistoryAsync(admin, $"materials/{id}"));

        var project = await admin.CreateProjectAsync($"Mat {Guid.NewGuid()}");
        var part = await admin.CreateNodeAsync(project, "Plate", "part");
        for (var i = 0; i < 2; i++)
            await JsonAsync(admin.PatchAsJsonAsync($"/api/items/{part}/properties", new { material = name + "c" }));
        var entries = (await admin.GetFromJsonAsync<JsonElement>("/api/materials/history")).EnumerateArray()
            .Where(e => e.GetProperty("entityName").GetString() == name + "c").ToList();
        Assert.Equal(("created", "item"), (Assert.Single(entries).GetProperty("change").GetString(), entries[0].GetProperty("field").GetString()));
    }

    [Fact]
    public async Task Everything_done_to_a_project_is_in_its_history()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        var client = await IdAsync(admin.PostAsJsonAsync("/api/clients", new { name = $"Bosch {Guid.NewGuid():N}" }));
        var clientName = (await admin.GetFromJsonAsync<JsonElement>($"/api/clients/{client}")).GetProperty("name").GetString();
        var contact = await IdAsync(admin.PostAsJsonAsync($"/api/clients/{client}/contacts", new { firstName = "Anna", lastName = "Nowak" }));
        var name = $"Project {Guid.NewGuid()}";
        var id = await admin.CreateProjectAsync(name);
        var url = $"/api/projects/{id}";
        var username = $"cat{Guid.NewGuid():N}"[..20];
        var userId = await admin.CreateUserAsync(username, "Haslo-123!-test");
        var person = $"Jan Testowy {username}";
        var outsider = factory.CreateClient();
        await outsider.LoginAsync(username, "Haslo-123!-test");
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"{url}/history")).StatusCode);

        object Body(string? description, bool closed) => new { name, description, clientId = client, leadContactId = contact, closed, startDate = "2027-01-02" };
        await JsonAsync(admin.PatchAsJsonAsync(url, Body(null, false)));
        await JsonAsync(admin.PatchAsJsonAsync(url, Body("", false)));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/closed", new { closed = true }));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/closed", new { closed = false }));
        await JsonAsync(admin.PostAsync($"{url}/users/{userId}", null));
        await JsonAsync(admin.PostAsync($"{url}/users/{userId}", null));
        await JsonAsync(admin.PutAsJsonAsync($"{url}/lead-user", new { userId }));
        var member = (await JsonAsync(admin.PostAsJsonAsync($"{url}/team", new { userId, role = "" }))).GetProperty("id").GetInt64();
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/team/{member}", new { role = "Welder" }));
        var onClientSide = (await JsonAsync(admin.PostAsJsonAsync($"{url}/contacts", new { contactId = contact, role = "" }))).GetProperty("id").GetInt64();
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/contacts/{onClientSide}", new { role = "Buyer" }));
        await JsonAsync(admin.DeleteAsync($"{url}/contacts/{onClientSide}"));
        var before = (await HistoryAsync(admin, $"projects/{id}")).ToHashSet();
        Assert.Equal(new HashSet<string>
        {
            "created", $"changed|||client||{clientName}", "changed|||lead_contact||Anna Nowak", "changed|||start_date||2027-01-02",
            "changed|||closed|false|true", "changed|||closed|true|false", $"added|user|{person}", $"changed|||lead_user||{person}",
            $"added|team|{person}", $"changed|team|{person}|role||Welder", "added|client_person|Anna Nowak", "changed|client_person|Anna Nowak|role||Buyer",
            "removed|client_person|Anna Nowak (Buyer)",
        }, before);

        // Without access the person leaves the team and the lead as well.
        await JsonAsync(admin.DeleteAsync($"{url}/users/{userId}"));
        var count = before.Count;
        Assert.Equal(new HashSet<string> { $"removed|user|{person}", $"changed|||lead_user|{person}", $"removed|team|{person} (Welder)" },
            (await HistoryAsync(admin, $"projects/{id}")).Skip(count).ToHashSet());
        count += 3;

        var file = (await JsonAsync(admin.PostAsync($"{url}/attachments", Form("offer.pdf")))).GetProperty("id").GetGuid();
        await JsonAsync(admin.DeleteAsync($"/api/project-attachments/{file}"));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/milestones-enabled", new { enabled = false }));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/milestones-enabled", new { enabled = true }));
        var list = await JsonAsync(admin.PostAsJsonAsync($"{url}/milestones", new { name = "Paint" }));
        var milestone = list.GetProperty("milestones").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Paint").GetProperty("id").GetInt32();
        await JsonAsync(admin.PutAsJsonAsync($"{url}/milestones/{milestone}", new { name = "Painting" }));
        await JsonAsync(admin.PatchAsJsonAsync($"{url}/milestones/{milestone}", new { dueDate = "2027-02-03" }));
        await JsonAsync(admin.DeleteAsync($"{url}/milestones/{milestone}"));
        var rest = (await HistoryAsync(admin, $"projects/{id}")).Skip(count).ToList();
        Assert.Equal(["added|attachment|offer.pdf", "removed|attachment|offer.pdf"], rest.Take(2));
        Assert.Equal(2, rest.Count(e => e.StartsWith("changed|||milestones_enabled")));
        Assert.Equal(["added|milestone|Paint", "changed|milestone|Paint|name|Paint|Painting", "changed|milestone|Painting|due_date||2027-02-03", "removed|milestone|Painting"], rest.TakeLast(4));

        await JsonAsync(admin.DeleteAsync(url));
        Assert.Equal("deleted", (await HistoryAsync(admin, $"projects/{id}"))[^1]);
    }

    [Fact]
    public async Task Two_people_changing_one_entry_at_once_each_get_their_own_change()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        var id = await IdAsync(admin.PostAsJsonAsync("/api/manufacturers", new { name = $"Busy {Guid.NewGuid():N}" }));
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => JsonAsync(admin.PostAsJsonAsync($"/api/manufacturers/{id}/product-types", new { name = $"T{i}" }))));
        var history = await HistoryAsync(admin, $"manufacturers/{id}");
        Assert.Equal(13, history.Count);
        Assert.Equal(13, history.Distinct().Count());
    }
}
