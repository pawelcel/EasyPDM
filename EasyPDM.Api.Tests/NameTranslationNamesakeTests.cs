using System.Net.Http.Json;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Translating one item's name can be passed on to its namesakes: the other items of the same
// project and kind with exactly the same name. Only translations they lack are added, and only
// to items that could be edited by hand now.
[Collection("EasyPDM database")]
public class NameTranslationNamesakeTests
{
    static async Task<string?> EnglishNameAsync(HttpClient client, Guid id, int en)
    {
        var item = await client.GetFromJsonAsync<JsonElement>($"/api/items/{id}");
        if (!item.GetProperty("properties").TryGetProperty("nameTexts", out var texts) || texts.ValueKind != JsonValueKind.Array)
            return null;
        return texts.EnumerateArray().Where(t => t.GetProperty("languageId").GetInt32() == en)
            .Select(t => t.GetProperty("name").GetString()).FirstOrDefault();
    }

    [Fact]
    public async Task A_name_translation_is_passed_on_to_namesakes_that_lack_it()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var languages = (await client.GetFromJsonAsync<JsonElement>("/api/project-languages")).EnumerateArray().ToList();
        var en = languages.Single(l => l.GetProperty("code").GetString() == "EN").GetProperty("id").GetInt32();
        var de = languages.Single(l => l.GetProperty("code").GetString() == "PL").GetProperty("id").GetInt32();

        var projectId = await client.CreateProjectAsync($"Płyty {Guid.NewGuid()}");
        var otherProject = await client.CreateProjectAsync($"Płyty inne {Guid.NewGuid()}");
        var source = await client.CreateNodeAsync(projectId, "Płyta", "part");
        var bare = await client.CreateNodeAsync(projectId, "Płyta", "part");
        var ownTranslation = await client.CreateNodeAsync(projectId, "Płyta", "part");
        var released = await client.CreateNodeAsync(projectId, "Płyta", "part");
        var differentName = await client.CreateNodeAsync(projectId, "Płyta górna", "part");
        var elsewhere = await client.CreateNodeAsync(otherProject, "Płyta", "part");

        (await client.PatchAsJsonAsync($"/api/items/{ownTranslation}/properties",
            new { nameTexts = new[] { new { languageId = en, name = "Board" } } })).EnsureSuccessStatusCode();
        foreach (var status in new[] { "sprawdzany", "wydany" })
            (await client.PatchAsJsonAsync($"/api/items/{released}/status", new { status })).EnsureSuccessStatusCode();

        // Nothing to pass on before the source has a translation.
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>($"/api/items/{source}/name-texts/others")).GetProperty("count").GetInt32());

        (await client.PatchAsJsonAsync($"/api/items/{source}/properties",
            new { nameTexts = new[] { new { languageId = en, name = "Plate" }, new { languageId = de, name = "Platte" } } })).EnsureSuccessStatusCode();

        // The bare one lacks both, the one with its own English lacks the other language.
        Assert.Equal(2, (await client.GetFromJsonAsync<JsonElement>($"/api/items/{source}/name-texts/others")).GetProperty("count").GetInt32());
        var result = await (await client.PostAsync($"/api/items/{source}/name-texts/others", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, result.GetProperty("updated").GetInt32());

        Assert.Equal("Plate", await EnglishNameAsync(client, bare, en));
        Assert.Equal("Board", await EnglishNameAsync(client, ownTranslation, en));   // its own translation kept
        Assert.Equal("Platte", await EnglishNameAsync(client, ownTranslation, de));   // the missing language added
        Assert.Null(await EnglishNameAsync(client, released, en));                    // not editable
        Assert.Null(await EnglishNameAsync(client, differentName, en));
        Assert.Null(await EnglishNameAsync(client, elsewhere, en));                   // another project

        // Done once, nothing is left to pass on; the change is in the item's history.
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>($"/api/items/{source}/name-texts/others")).GetProperty("count").GetInt32());
        var history = await client.GetStringAsync($"/api/items/{bare}/history");
        Assert.Contains("nameTexts", history);
    }
}
