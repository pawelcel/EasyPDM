using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// GET /api/items on a large database: what a project's tree loads (treeOf), what the pickers show
// (itemType, sort=number) and that the stored search text (migration 097) follows every change.
[Collection("EasyPDM database")]
public class ItemSearchTests
{
    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        return client;
    }

    private static async Task<Guid> ProjectAsync(HttpClient client, string name) =>
        (await (await client.PostAsJsonAsync("/api/projects", new { name })).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetGuid();

    private static async Task<Guid> NodeAsync(HttpClient client, Guid projectId, string name, string itemType = "part",
        Guid? parentId = null, object? properties = null)
    {
        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/nodes",
            new { name, itemType, parentId, properties = properties ?? new { rodzaj = "Wykonywana" } });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<List<JsonElement>> ItemsAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/items?" + query)).EnumerateArray().ToList();

    private static List<Guid> Ids(IEnumerable<JsonElement> items) => items.Select(i => i.GetProperty("id").GetGuid()).ToList();

    private static async Task ExecuteAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task TreeOf_IsTheProjectAndEveryComponentBelowIt_AlsoFromOtherProjects()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var mine = await ProjectAsync(admin, "Tree mine");
        var other = await ProjectAsync(admin, "Tree other");

        var left = await NodeAsync(admin, mine, "Left", "assembly");
        var right = await NodeAsync(admin, mine, "Right", "assembly");
        var shared = await NodeAsync(admin, other, "Shared", "assembly");
        var deep = await NodeAsync(admin, other, "Deep", "part", shared);
        var unrelated = await NodeAsync(admin, other, "Unrelated");
        foreach (var parent in new[] { left, right })
            (await admin.PostAsJsonAsync($"/api/items/{parent}/children", new { childId = shared, quantity = 1 })).EnsureSuccessStatusCode();

        var tree = Ids(await ItemsAsync(admin, $"treeOf={mine}"));

        Assert.Equal(new[] { left, right, shared, deep }.Order(), tree.Order());
        Assert.DoesNotContain(unrelated, tree);
        // The other project's tree does not climb up to the assemblies that use its parts.
        Assert.Equal(new[] { shared, deep, unrelated }.Order(), Ids(await ItemsAsync(admin, $"treeOf={other}")).Order());
        Assert.Empty(await ItemsAsync(admin, $"treeOf={Guid.NewGuid()}"));
    }

    [Fact]
    public async Task SearchText_FollowsNameAndProperties_AndIgnoresKeysAndCase()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var project = await ProjectAsync(admin, "Search text");
        var id = await NodeAsync(admin, project, "Śruba zamkowa", properties: new
        {
            rodzaj = "Wykonywana", supplierCode = "QX-77", nested = new { inner = new[] { "Głęboko" } },
        });
        async Task<bool> FoundAsync(string search) =>
            Ids(await ItemsAsync(admin, $"projectId={project}&search={Uri.EscapeDataString(search)}")).Contains(id);

        Assert.True(await FoundAsync("ruba ZAMK"));
        Assert.True(await FoundAsync("qx-77"));
        Assert.True(await FoundAsync("boko"));
        Assert.False(await FoundAsync("supplierCode"));

        (await admin.PatchAsJsonAsync($"/api/items/{id}/name", new { name = "Nit" })).EnsureSuccessStatusCode();
        Assert.True(await FoundAsync("nit"));
        Assert.False(await FoundAsync("zamkowa"));

        // The record name, as it stands in the tree and in file names.
        var record = (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{id}")).GetProperty("recordName").GetString()!;
        Assert.True(await FoundAsync(record));
    }

    [Fact]
    public async Task SortByNumber_PutsTheTypedNumberFirst_ThenTheNewest()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var project = await ProjectAsync(admin, "Sort by number");
        var ids = new List<Guid>();
        foreach (var name in new[] { "One", "Two", "Three" })
            ids.Add(await NodeAsync(admin, project, name));
        var folder = await NodeAsync(admin, project, "Folder 7771", "folder", properties: new { });
        await ExecuteAsync($"""
            UPDATE items SET item_number = 7771, item_number_prefix = 'Z', item_number_digits = 6 WHERE id = '{ids[0]}';
            UPDATE items SET item_number = 77710 WHERE id = '{ids[1]}';
            UPDATE items SET item_number = 77711 WHERE id = '{ids[2]}';
            """);

        foreach (var typed in new[] { "7771", "z7771", "Z007771" })
            Assert.Equal(ids[0], Ids(await ItemsAsync(admin, $"sort=number&limit=50&search={typed}"))[0]);
        Assert.Equal(new[] { ids[0], ids[2], ids[1] },
            Ids(await ItemsAsync(admin, $"projectId={project}&itemType=part&itemType=assembly&sort=number&search=7771")));
        Assert.Equal(new[] { ids[2], ids[1], ids[0], folder }, Ids(await ItemsAsync(admin, $"projectId={project}&sort=number")));
    }

    [Fact]
    public async Task AVeryLongName_IsStillAccepted()
    {
        // The name index holds only the beginning: PostgreSQL refuses an index entry over 2.7 kB.
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var project = await ProjectAsync(admin, "Long names");
        var random = new Random(1);
        var name = new string(Enumerable.Range(0, 6000).Select(_ => (char)random.Next('a', 'z' + 1)).ToArray());

        var id = await NodeAsync(admin, project, name);

        Assert.Equal(new[] { id }, Ids(await ItemsAsync(admin, $"projectId={project}&search={name[5000..5040]}")));
    }

    // On a database created with the C locale lower() and ILIKE know only A-Z.
    [Fact]
    public async Task Search_IgnoresCase_AlsoOfPolishGermanAndCyrillicLetters()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var project = await ProjectAsync(admin, "Letters");
        var screw = await NodeAsync(admin, project, "Śruba ŻÓŁTA", properties: new { rodzaj = "Wykonywana", note = "ÖLBEHÄLTER Вал" });

        foreach (var search in new[] { "śruba", "ŚRUBA", "żółta", "ölbehälter", "ВАЛ" })
            Assert.Contains(screw, Ids(await ItemsAsync(admin, $"projectId={project}&search={Uri.EscapeDataString(search)}")));
        Assert.Empty(await ItemsAsync(admin, $"projectId={project}&search={Uri.EscapeDataString("sruba")}"));

        (await admin.PostAsJsonAsync("/api/clients", new { name = "Łożyska Świdnik" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/manufacturers", new { name = "Żuraw" })).EnsureSuccessStatusCode();
        foreach (var url in new[] { "/api/clients?search=łożyska świdnik", "/api/manufacturers?search=żuRAW" })
            Assert.Equal(1, (await admin.GetFromJsonAsync<JsonElement>(url)).GetArrayLength());
    }
}
