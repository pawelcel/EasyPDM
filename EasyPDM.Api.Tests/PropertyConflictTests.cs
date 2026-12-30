using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Two people changing one property: the second is told instead of overwriting the first unseen.
[Collection("EasyPDM database")]
public class PropertyConflictTests
{
    [Fact]
    public async Task A_property_changed_since_the_page_showed_it_is_not_overwritten()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var item = await client.CreateNodeAsync(await client.CreateProjectAsync($"Conflict {Guid.NewGuid()}"), "Plate", "part");
        Task<HttpResponseMessage> SaveAsync(string body) =>
            client.PatchAsync($"/api/items/{item}/properties", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        async Task<JsonElement> PropertiesAsync() => (await client.GetFromJsonAsync<JsonElement>($"/api/items/{item}")).GetProperty("properties");

        // Both opened the page with no notes; an empty field and none at all are the same.
        (await SaveAsync("""{ "notes": "first", "_was": { "notes": null } }""")).EnsureSuccessStatusCode();
        var refused = await SaveAsync("""{ "notes": "second", "mass": "2", "_was": { "notes": "", "mass": null } }""");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var answer = await refused.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("changedMeanwhile", answer.GetProperty("error").GetString());
        Assert.Equal("notes", answer.GetProperty("key").GetString());
        Assert.False(string.IsNullOrEmpty(answer.GetProperty("by").GetString()));
        var now = await PropertiesAsync();
        Assert.Equal("first", now.GetProperty("notes").GetString());
        Assert.False(now.TryGetProperty("mass", out _));   // all or nothing
        Assert.False(now.TryGetProperty("_was", out _));

        // Another property, the same new value, or a sender who saw the current one: saved.
        (await SaveAsync("""{ "mass": "2", "_was": { "mass": "" } }""")).EnsureSuccessStatusCode();
        (await SaveAsync("""{ "notes": "first", "_was": { "notes": "" } }""")).EnsureSuccessStatusCode();
        (await SaveAsync("""{ "notes": "second", "_was": { "notes": "first" } }""")).EnsureSuccessStatusCode();
        // The CAD add-ons do not say what they saw: the material follows the CAD.
        (await SaveAsync("""{ "notes": "from CAD" }""")).EnsureSuccessStatusCode();
        Assert.Equal("from CAD", (await PropertiesAsync()).GetProperty("notes").GetString());
        // Lists compare by content.
        (await SaveAsync("""{ "processes": ["Turning"], "_was": { "processes": null } }""")).EnsureSuccessStatusCode();
        (await SaveAsync("""{ "processes": ["Milling"], "_was": { "processes": [ "Turning" ] } }""")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await SaveAsync("""{ "processes": [], "_was": { "processes": ["Turning"] } }""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync("""{ "notes": "x", "_was": 5 }""")).StatusCode);
    }

    [Fact]
    public async Task Of_two_saves_at_once_one_is_refused()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var item = await client.CreateNodeAsync(await client.CreateProjectAsync($"Conflict 2 {Guid.NewGuid()}"), "Plate", "part");
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(n =>
            client.PatchAsync($"/api/items/{item}/properties", new StringContent($$"""{ "notes": "{{n}}", "_was": { "notes": null } }""", System.Text.Encoding.UTF8, "application/json"))));
        Assert.Single(answers, a => a.IsSuccessStatusCode);
        Assert.Equal(5, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
    }
}
