using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

[Collection("EasyPDM database")]
public class BomEndpointsTests
{
    private const string AdminUsername = "admin";
    private const string AdminPassword = "admin";

    // zlozenie1 -> zlozenie2 (ilość 3) -> czesc2 (ilość 2) — czesc2 jest widoczna w BOM-ie
    // zlozenie1 tylko na drugim poziomie (depth 2), z SUROWĄ ilością z jej bezpośredniej
    // relacji (2, NIE 3*2=6 — to rozróżnienie surowa/rozwinięta ilość jest tym, co
    // "/bom" (widok ekranowy) i "/bom/aggregated-csv" (zsumowany eksport) celowo różni).
    private static async Task<(Guid projectId, Guid zlozenie1, Guid zlozenie2, Guid czesc2)> BuildNestedAssemblyAsync(HttpClient client)
    {
        var projectId = await client.CreateProjectAsync($"Projekt BOM zaglebiony {Guid.NewGuid()}");
        var zlozenie1 = await client.CreateNodeAsync(projectId, "Zlozenie1", "assembly");
        var zlozenie2 = await client.CreateNodeAsync(projectId, "Zlozenie2", "assembly");

        var createCzesc = await client.PostAsJsonAsync($"/api/projects/{projectId}/nodes", new
        {
            name = "Czesc2",
            itemType = "part",
            properties = new
            {
                rodzaj = "Zakupowa",
                material = "Stal nierdzewna",
                manufacturer = "ACME",
                productType = "Łożyska kulkowe",
                productSubtype = "Zwykłe",
                orderNumber = "ORD-1",
                orderNumber2 = "ORD-2",
            },
            parentId = (Guid?)null,
        });
        createCzesc.EnsureSuccessStatusCode();
        var czesc2Body = await createCzesc.Content.ReadFromJsonAsync<JsonElement>();
        var czesc2 = czesc2Body.GetProperty("id").GetGuid();

        var addZlozenie2 = await client.PostAsJsonAsync($"/api/items/{zlozenie1}/children", new { childId = zlozenie2, quantity = 3 });
        addZlozenie2.EnsureSuccessStatusCode();

        var addCzesc2 = await client.PostAsJsonAsync($"/api/items/{zlozenie2}/children", new { childId = czesc2, quantity = 2 });
        addCzesc2.EnsureSuccessStatusCode();

        return (projectId, zlozenie1, zlozenie2, czesc2);
    }

    [Fact]
    public async Task Bom_zwraca_element_zaglebiony_na_drugim_poziomie_z_surowa_iloscia()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);

        var (_, zlozenie1, _, czesc2) = await BuildNestedAssemblyAsync(client);

        var response = await client.GetAsync($"/api/items/{zlozenie1}/bom");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var entries = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, entries.GetArrayLength());

        var entry = entries[0];
        Assert.Equal(czesc2, entry.GetProperty("itemId").GetGuid());
        Assert.Equal(2, entry.GetProperty("depth").GetInt32());
        Assert.Equal(2m, entry.GetProperty("quantity").GetDecimal());

        var path = entry.GetProperty("path").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        Assert.Equal(new[] { 1, 1 }, path);
    }

    [Fact]
    public async Task Bom_pomija_bezposrednie_dzieci_bo_te_pokazuje_juz_drzewo_projektu()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);

        var (_, _, zlozenie2, czesc2) = await BuildNestedAssemblyAsync(client);

        var response = await client.GetAsync($"/api/items/{zlozenie2}/bom");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var entries = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, entries.GetArrayLength());

        // czesc2 istnieje jako bezpośrednie dziecko zlozenie2 (depth 1) — celowo poza
        // wynikiem "/bom", bo to już pokazuje tree.childrenOf po stronie frontendu.
        _ = czesc2;
    }

    [Fact]
    public async Task Bom_zwraca_404_dla_nieistniejacego_elementu()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);

        var response = await client.GetAsync($"/api/items/{Guid.NewGuid()}/bom");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var csvResponse = await client.GetAsync($"/api/items/{Guid.NewGuid()}/bom/csv");
        Assert.Equal(HttpStatusCode.NotFound, csvResponse.StatusCode);
    }

    [Fact]
    public async Task Bom_csv_zawiera_naglowek_bom_utf8_i_zaglebiony_wiersz_z_zlozonym_lp()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);

        var (_, zlozenie1, zlozenie2, _) = await BuildNestedAssemblyAsync(client);
        (await client.PatchAsJsonAsync($"/api/items/{zlozenie2}/properties",
            new { processes = new object[]
            {
                new { id = 1, name = "Spawanie", description = "MIG" },
                new { id = 2, name = "Malowanie", description = (string?)null },
            } })).EnsureSuccessStatusCode();

        var response = await client.GetAsync($"/api/items/{zlozenie1}/bom/csv");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        // Projekt testowy ma domyślny język dokumentacji (English), więc nagłówki są angielskie.
        Assert.Equal("No.;Name;Quantity;Material;Standard;Manufacturer;Series/Type;Subtype;Order number 1;Order number 2;Processes;Price;Currency;Net/Gross;Status", lines[0]);

        // zlozenie2 to L.p. "1" (pierwsze dziecko zlozenie1), czesc2 pod nim to "1.1".
        // Obróbki stoją w jednej kolumnie, po przecinku; za nimi już tylko cena i status.
        Assert.Contains(lines, l => l.StartsWith("1;", StringComparison.Ordinal) && l.EndsWith(";Spawanie (MIG), Malowanie;;;;In progress", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("1.1;", StringComparison.Ordinal) && l.Contains("Stal nierdzewna") && l.Contains("ACME"));
    }

    // Obróbka zapisana z kopią tłumaczeń pokazuje się w CSV w głównym języku projektu; bez
    // tłumaczenia na ten język (albo starszy wpis bez kopii) -- w wersji domyślnej.
    [Fact]
    public async Task Bom_csv_podaje_obrobki_w_glownym_jezyku_projektu()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);

        var languages = await client.GetFromJsonAsync<JsonElement>("/api/project-languages");
        int Lang(string code) => languages.EnumerateArray().Single(l => l.GetProperty("code").GetString() == code).GetProperty("id").GetInt32();
        var en = Lang("EN");
        var pl = Lang("PL");

        var (projectId, zlozenie1, zlozenie2, _) = await BuildNestedAssemblyAsync(client);
        (await client.PatchAsJsonAsync($"/api/items/{zlozenie2}/properties",
            new { processes = new object[]
            {
                new { id = 1, name = "Welding", description = "MIG", texts = new object[]
                {
                    new { languageId = en, name = "Welding", description = "MIG" },
                    new { languageId = pl, name = "Spawanie", description = "MIG" },
                } },
                new { id = 2, name = "Painting", description = (string?)null, texts = new object[]
                {
                    new { languageId = en, name = "Painting", description = (string?)null },
                } },
            } })).EnsureSuccessStatusCode();

        async Task<string> ProcessesCellAsync()
        {
            var bytes = await client.GetByteArrayAsync($"/api/items/{zlozenie1}/bom/csv");
            var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            return lines.Single(l => l.StartsWith("1;", StringComparison.Ordinal)).Split(';')[^5];
        }

        Assert.Equal("Welding (MIG), Painting", await ProcessesCellAsync());

        (await client.PatchAsJsonAsync($"/api/projects/{projectId}/languages",
            new { mainLanguageId = pl, multilingual = false })).EnsureSuccessStatusCode();
        Assert.Equal("Spawanie (MIG), Painting", await ProcessesCellAsync());

        // Nagłówki idą za językiem projektu: po polsku w obu eksportach.
        async Task<string> HeaderAsync(string path)
        {
            var bytes = await client.GetByteArrayAsync($"/api/items/{zlozenie1}/{path}");
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n")[0];
        }
        Assert.Equal("L.p.;Nazwa;Ilość;Materiał;Norma;Producent;Seria/Typ;Podtyp;Numer zamówieniowy 1;Numer zamówieniowy 2;Obróbka;Cena;Waluta;Netto/Brutto;Status", await HeaderAsync("bom/csv"));
        Assert.Equal("Nazwa;Ilość łącznie;Materiał;Norma;Producent;Seria/Typ;Podtyp;Numer zamówieniowy 1;Numer zamówieniowy 2;Obróbka;Cena;Waluta;Netto/Brutto;Status", await HeaderAsync("bom/aggregated-csv"));
    }

    [Fact]
    public async Task Bom_aggregated_csv_sumuje_rozwinieta_ilosc_przez_cały_lancuch()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);

        var (_, zlozenie1, _, _) = await BuildNestedAssemblyAsync(client);

        var response = await client.GetAsync($"/api/items/{zlozenie1}/bom/aggregated-csv");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var bytes = await response.Content.ReadAsByteArrayAsync();
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        var czescLine = Assert.Single(lines, l => l.Contains("Czesc2"));
        var fields = czescLine.Split(';');
        // zlozenie1 -> zlozenie2 x3 -> czesc2 x2 = 6 sztuk czesc2 łącznie (rozwinięta ilość),
        // w odróżnieniu od surowej ilości "2" widocznej w "/bom" i "/bom/csv".
        Assert.Equal("6", fields[1]);
        Assert.Equal("Stal nierdzewna", fields[2]);
        Assert.Equal("", fields[3]);
        Assert.Equal("ACME", fields[4]);
        // Series/type and subtype follow the manufacturer, then the order numbers.
        Assert.Equal("Łożyska kulkowe", fields[5]);
        Assert.Equal("Zwykłe", fields[6]);
        Assert.Equal("ORD-1", fields[7]);
    }

    // Settings -> BOM switches optional columns off: they leave the CSV header and every row.
    [Fact]
    public async Task Columns_switched_off_in_settings_leave_the_csv()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);
        var (_, zlozenie1, _, _) = await BuildNestedAssemblyAsync(client);

        var name = "bc" + Guid.NewGuid().ToString("N")[..8];
        await client.CreateUserAsync(name, "haslo123");
        using var user = factory.CreateClient();
        await user.LoginAsync(name, "haslo123");
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PatchAsJsonAsync("/api/settings/bom", new { hidden = new[] { "norm" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync("/api/settings/bom", new { hidden = new[] { "name" } })).StatusCode);
        Assert.Equal(10, (await user.GetFromJsonAsync<JsonElement>("/api/settings/bom")).GetProperty("columns").GetArrayLength());

        try
        {
            (await client.PatchAsJsonAsync("/api/settings/bom", new { hidden = new[] { "norm", "productSubtype", "processes", "price", "status" } })).EnsureSuccessStatusCode();
            var columns = (await user.GetFromJsonAsync<JsonElement>("/api/settings/bom")).GetProperty("columns").EnumerateArray().ToList();
            Assert.False(columns.Single(c => c.GetProperty("key").GetString() == "norm").GetProperty("visible").GetBoolean());

            var text = Encoding.UTF8.GetString((await client.GetByteArrayAsync($"/api/items/{zlozenie1}/bom/aggregated-csv"))[3..]);
            var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("Name;Total quantity;Material;Manufacturer;Series/Type;Order number 1;Order number 2", lines[0]);
            Assert.Equal(["6", "Stal nierdzewna", "ACME", "Łożyska kulkowe", "ORD-1", "ORD-2"],
                Assert.Single(lines, l => l.Contains("Czesc2")).Split(';')[1..]);
            var full = Encoding.UTF8.GetString((await client.GetByteArrayAsync($"/api/items/{zlozenie1}/bom/csv"))[3..]);
            Assert.StartsWith("No.;Name;Quantity;Material;Manufacturer;Series/Type;Order number 1;Order number 2\r\n", full);
        }
        finally
        {
            (await client.PatchAsJsonAsync("/api/settings/bom", new { hidden = Array.Empty<string>() })).EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task The_cost_follows_the_quantities_and_names_what_has_no_price()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);
        // zlozenie1 -> 3 x zlozenie2 -> 2 x czesc2
        var (projectId, top, sub, part) = await BuildNestedAssemblyAsync(client);
        async Task SetAsync(Guid id, object props) => (await client.PatchAsJsonAsync($"/api/items/{id}/properties", props)).EnsureSuccessStatusCode();
        async Task<string> CostAsync()
        {
            var cost = await client.GetFromJsonAsync<JsonElement>($"/api/items/{top}/bom/cost");
            return string.Join(" + ", cost.GetProperty("totals").EnumerateArray().Select(t => $"{t.GetProperty("amount").GetDecimal():0.##} {t.GetProperty("currency")} {t.GetProperty("priceType")}".Trim()))
                + " / " + string.Join(", ", cost.GetProperty("missing").EnumerateArray().Select(m => m.GetProperty("label").GetString()![^7..]));
        }
        async Task<Guid> AddAsync(string name, string type, object props, decimal quantity)
        {
            var id = await client.CreateNodeAsync(projectId, name, type);
            await SetAsync(id, props);
            (await client.PostAsJsonAsync($"/api/items/{top}/children", new { childId = id, quantity })).EnsureSuccessStatusCode();
            return id;
        }

        Assert.Equal(" / Czesc2)", await CostAsync());
        await SetAsync(part, new { price = "2.50" });
        Assert.Equal("15 PLN / ", await CostAsync());

        // Another currency and net prices stay apart; the client's own part is free; 0 is a price.
        await AddAsync("Silnik", "part", new { rodzaj = "Zakupowa", price = "100", currency = "EUR", priceType = "Netto" }, 1.5m);
        await AddAsync("Powierzona", "part", new { rodzaj = "Klienta" }, 1);
        await AddAsync("Gratis", "part", new { rodzaj = "Zakupowa", price = "0", priceType = "Netto", currency = "EUR" }, 1);
        await AddAsync("Czesc3", "part", new { rodzaj = "Wykonywana", price = "" }, 1);
        Assert.Equal("150 EUR Netto + 15 PLN / Czesc3)", await CostAsync());

        // A purchased assembly with a price is bought whole; a price left on a manufactured one is not used.
        await SetAsync(sub, new { rodzaj = "Wykonywane", price = "7" });
        Assert.Equal("150 EUR Netto + 15 PLN / Czesc3)", await CostAsync());
        await SetAsync(sub, new { rodzaj = "Zakupowe" });
        Assert.Equal("150 EUR Netto + 21 PLN / Czesc3)", await CostAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/items/{Guid.NewGuid()}/bom/cost")).StatusCode);

        // The downloads have the price; the documentation archive, which goes to suppliers, does not.
        var csv = Encoding.UTF8.GetString((await client.GetByteArrayAsync($"/api/items/{top}/bom/aggregated-csv"))[3..]);
        Assert.EndsWith(";100;EUR;Netto;In progress", Assert.Single(csv.Split("\r\n"), l => l.Contains("Silnik")));
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await client.GetByteArrayAsync($"/api/items/{top}/documentation?bom=full&bom=aggregated")));
        Assert.Equal(2, zip.Entries.Count);
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var text = await reader.ReadToEndAsync();
            Assert.Contains("Silnik", text);
            Assert.DoesNotContain("EUR", text);
            Assert.DoesNotContain("Price", text);
        }
    }

    // One file, one decimal separator: the one of the project's language, for the quantity as for the price.
    [Theory]
    [InlineData("PL", ",")]
    [InlineData("EN", ".")]
    public async Task Quantities_and_prices_in_the_csv_have_the_same_decimal_separator(string code, string separator)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);
        var language = (await client.GetFromJsonAsync<JsonElement>("/api/project-languages")).EnumerateArray()
            .Single(l => l.GetProperty("code").GetString() == code).GetProperty("id").GetInt32();
        var project = await client.CreateProjectAsync("Decimals " + Guid.NewGuid().ToString("N")[..8]);
        (await client.PatchAsJsonAsync($"/api/projects/{project}/languages", new { mainLanguageId = language, multilingual = false })).EnsureSuccessStatusCode();
        var top = await client.CreateNodeAsync(project, "Top", "assembly");
        var tube = await client.CreateNodeAsync(project, "Tube", "part");
        (await client.PatchAsJsonAsync($"/api/items/{tube}/properties", new { rodzaj = "Wykonywana", price = "12.3456" })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/items/{top}/children", new { childId = tube, quantity = 0.125m })).EnsureSuccessStatusCode();

        static string[] Row(byte[] file) =>
            Assert.Single(Encoding.UTF8.GetString(file[3..]).Split("\r\n"), l => l.Contains("Tube")).Split(';');
        var full = Row(await client.GetByteArrayAsync($"/api/items/{top}/bom/csv"));
        var total = Row(await client.GetByteArrayAsync($"/api/items/{top}/bom/aggregated-csv"));
        Assert.Equal(($"0{separator}125", $"12{separator}3456"), (full[2], full[^4]));
        Assert.Equal(($"0{separator}125", $"12{separator}3456"), (total[1], total[^4]));
    }

    // The BOM shows the current state, so the file itself says which parts are not released.
    [Fact]
    public async Task The_csv_names_the_status_of_every_row_until_it_is_switched_off()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);
        var pl = (await client.GetFromJsonAsync<JsonElement>("/api/project-languages")).EnumerateArray()
            .Single(l => l.GetProperty("code").GetString() == "PL").GetProperty("id").GetInt32();
        var project = await client.CreateProjectAsync("Statuses " + Guid.NewGuid().ToString("N")[..8]);
        var top = await client.CreateNodeAsync(project, "Top", "assembly");
        string[] statuses = ["w_pracy", "sprawdzany", "wydany", "anulowana"];
        foreach (var status in statuses)
        {
            var part = await client.CreateNodeAsync(project, "Part " + status, "part");
            (await client.PostAsJsonAsync($"/api/items/{top}/children", new { childId = part, quantity = 1 })).EnsureSuccessStatusCode();
            await using var conn = new Npgsql.NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
            await conn.OpenAsync();
            await using var set = new Npgsql.NpgsqlCommand("UPDATE items SET status = @status WHERE id = @id;", conn);
            set.Parameters.AddWithValue("status", status);
            set.Parameters.AddWithValue("id", part);
            await set.ExecuteNonQueryAsync();
        }
        async Task<string[]> LastCellsAsync(string path) => Encoding.UTF8.GetString((await client.GetByteArrayAsync($"/api/items/{top}/bom/{path}"))[3..])
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(';')[^1]).ToArray();

        foreach (var path in new[] { "csv", "aggregated-csv" })
            Assert.Equal(["Status", "In progress", "In review", "Released", "Cancelled"], await LastCellsAsync(path));
        // The documentation ZIP has the same column.
        using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await client.GetByteArrayAsync($"/api/items/{top}/documentation?bom=full"))))
        using (var reader = new StreamReader(Assert.Single(zip.Entries, e => e.Name.EndsWith(".csv")).Open()))
            Assert.Contains(";Cancelled\r\n", await reader.ReadToEndAsync());

        (await client.PatchAsJsonAsync($"/api/projects/{project}/languages", new { mainLanguageId = pl, multilingual = false })).EnsureSuccessStatusCode();
        Assert.Equal(["Status", "W pracy", "Sprawdzany", "Wydany", "Anulowana"], await LastCellsAsync("csv"));

        (await client.PatchAsJsonAsync("/api/settings/bom", new { hidden = new[] { "status" } })).EnsureSuccessStatusCode();
        try
        {
            Assert.All(await LastCellsAsync("csv"), cell => Assert.DoesNotContain(cell, new[] { "Status", "Wydany" }));
        }
        finally
        {
            (await client.PatchAsJsonAsync("/api/settings/bom", new { hidden = Array.Empty<string>() })).EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task An_order_number_that_another_item_has_is_pointed_out()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);
        var mark = Guid.NewGuid().ToString("N")[..8];
        var project = await client.CreateProjectAsync("Order numbers " + mark);
        var first = await client.CreateNodeAsync(project, "First", "part");
        (await client.PatchAsJsonAsync($"/api/items/{first}/properties", new { manufacturer = "SKF", orderNumber = "x", orderNumber2 = $"6204 2rs{mark}" })).EnsureSuccessStatusCode();

        async Task<int> CountAsync(string query) =>
            (await client.GetFromJsonAsync<JsonElement>("/api/items/same-order-number?" + query)).GetArrayLength();
        Assert.Equal(1, await CountAsync($"manufacturer=skf&number=6204-2RS{mark}"));
        Assert.Equal(0, await CountAsync($"manufacturer=skf&number=62042RS{mark}&except={first}"));
        Assert.Equal(0, await CountAsync($"manufacturer=FAG&number=62042RS{mark}"));
        Assert.Equal(0, await CountAsync("manufacturer=skf&number="));
        (await client.DeleteAsync($"/api/items/{first}")).EnsureSuccessStatusCode();
        Assert.Equal(0, await CountAsync($"manufacturer=skf&number=62042RS{mark}"));
    }
}
