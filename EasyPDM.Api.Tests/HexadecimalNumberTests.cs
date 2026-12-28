using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

[Collection("EasyPDM database")]
public class HexadecimalNumberTests : IAsyncLifetime
{
    private long _next;

    public async Task InitializeAsync()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        factory.CreateClient().Dispose();
        _next = (long)(await SqlAsync("SELECT nextval('item_number_seq');"))!;
        await SqlAsync("UPDATE system_state SET item_number_hex = DEFAULT;");
    }

    // The settings and the sequence belong to the whole database, which the other tests use too.
    public async Task DisposeAsync()
    {
        await SqlAsync($"""
            DELETE FROM items_all WHERE item_number >= 700000;
            DELETE FROM item_number_prefixes WHERE rodzaj = 'Klienta';
            UPDATE system_state SET item_number_hex = DEFAULT, item_number_digits = DEFAULT;
            SELECT setval('item_number_seq', {_next}, false);
            """);
    }

    private static async Task<object?> SqlAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task FormatAsync(HttpClient client, object format) =>
        (await client.PatchAsJsonAsync("/api/settings/item-number-format", format)).EnsureSuccessStatusCode();

    private static async Task<JsonElement> NewAsync(HttpClient client, Guid project) =>
        await client.GetFromJsonAsync<JsonElement>($"/api/items/{await client.CreateNodeAsync(project, "Shaft", "part")}");

    private static Task NextAsync(int number) => SqlAsync($"SELECT setval('item_number_seq', {number}, false);");

    private static string Label(JsonElement item) => item.GetProperty("itemNumberLabel").GetString()!;

    [Fact]
    public async Task Off_by_default_and_every_item_keeps_the_form_it_was_given()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/settings/item-number-format")).GetProperty("hex").GetBoolean());
        var project = await client.CreateProjectAsync($"Hex {Guid.NewGuid()}");
        (await client.PatchAsJsonAsync("/api/settings/item-number-prefixes/Klienta", new { prefix = "E" })).EnsureSuccessStatusCode();
        await FormatAsync(client, new { digits = 4 });
        await NextAsync(710_000);
        var plain = await NewAsync(client, project);
        Assert.Equal("E710000", Label(plain));

        await FormatAsync(client, new { hex = true });
        await NextAsync(0xAB01F);
        var hex = await NewAsync(client, project);
        Assert.Equal("EAB01F", Label(hex));
        Assert.Equal("EAB01F(Shaft)", hex.GetProperty("recordName").GetString());
        Assert.Equal(0xAB01F, hex.GetProperty("itemNumber").GetInt32());
        Assert.Equal("E710000", Label(await client.GetFromJsonAsync<JsonElement>($"/api/items/{plain.GetProperty("id").GetGuid()}")));

        foreach (var query in new[] { "EAB01F", "ab01f", "eab01f(sh" })
        {
            var found = await client.GetFromJsonAsync<JsonElement>($"/api/items?limit=20&sort=number&search={Uri.EscapeDataString(query)}");
            Assert.Equal(hex.GetProperty("id").GetGuid(), found[0].GetProperty("id").GetGuid());
        }
        Assert.Equal(hex.GetProperty("id").GetGuid(),
            (await client.GetFromJsonAsync<JsonElement>("/api/items/by-label/eab01f")).GetProperty("id").GetGuid());

        await FormatAsync(client, new { hex = false });
        Assert.Equal("EAB01F", Label(await client.GetFromJsonAsync<JsonElement>($"/api/items/{hex.GetProperty("id").GetGuid()}")));
    }

    [Fact]
    public async Task A_number_somebody_has_in_the_other_form_is_passed_over()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Hex {Guid.NewGuid()}");
        (await client.PatchAsJsonAsync("/api/settings/item-number-prefixes/Klienta", new { prefix = "H" })).EnsureSuccessStatusCode();
        await FormatAsync(client, new { digits = 0, hex = false });
        await NextAsync(800_000);
        Assert.Equal("H800000", Label(await NewAsync(client, project)));

        await FormatAsync(client, new { hex = true });
        await NextAsync(0x800_000);
        Assert.Equal("H800001", Label(await NewAsync(client, project)));
    }
}
