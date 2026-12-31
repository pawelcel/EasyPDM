using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Settings -> Import (ItemImport.cs): parts, assemblies and BOMs from a CSV file.
[Collection("EasyPDM database")]
public class ItemImportTests
{
    private readonly string _m = Guid.NewGuid().ToString("N")[..8];

    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        return admin;
    }

    private static async Task<JsonElement> SendAsync(HttpClient client, byte[] file, bool save, Guid? project = null, string language = "en")
    {
        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(file), "file", "items.csv" }, { new StringContent(language), "language" },
            { new StringContent(save ? "true" : "false"), "save" }, { new StringContent(project?.ToString() ?? ""), "projectId" },
        };
        var response = await client.PostAsync("/api/import/items", form);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<JsonElement> SendAsync(HttpClient client, string file, bool save, Guid? project = null) =>
        SendAsync(client, Encoding.UTF8.GetBytes(file), save, project);

    // "line column code value"
    private static string[] Issues(JsonElement result, string list) => result.GetProperty(list).EnumerateArray()
        .Select(i => $"{i.GetProperty("line")} {i.GetProperty("column")} {i.GetProperty("code")} {i.GetProperty("value")}".Trim()).ToArray();

    private static async Task<List<JsonElement>> ItemsAsync(HttpClient client, Guid project) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/items?projectId={project}")).EnumerateArray()];

    private static JsonElement Named(List<JsonElement> items, string name) => Assert.Single(items, i => i.GetProperty("fileName").GetString() == name);

    [Fact]
    public async Task A_file_becomes_items_with_their_bom_and_a_second_run_adds_only_what_is_new()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var project = await admin.CreateProjectAsync("Import " + _m);
        var file = $""""
            Number;Name;Type;Kind;Parent assembly;Quantity;Material;Manufacturer;Series/Type;Subtype;Order number 1;Price;Currency;Net/Gross;Mass [kg]
            {_m}-1;Trolley;Assembly;Manufactured;;;;;;;;;;;
            {_m}-2;Frame;;Manufactured;{_m}-1;1;;;;;;;;;
            {_m}-3;"Plate; ""thick""";part;manufactured;{_m}-2;2;Steel {_m};;;;;1 234,50;zł;gross;2,4
            {_m}-4;Bearing;Part;Purchased;{_m}-2;4;;Maker {_m};Ball;Sealed;6204;12.5;EUR;Net;
            {_m}-4;;;;{_m}-1;6;;;;;;;;;
            """";

        var preview = await SendAsync(admin, file, save: false, project);
        Assert.Empty(Issues(preview, "errors"));
        Assert.False(preview.GetProperty("saved").GetBoolean());
        Assert.Equal((2, 2, 4), (preview.GetProperty("parts").GetInt32(), preview.GetProperty("assemblies").GetInt32(), preview.GetProperty("links").GetInt32()));
        Assert.Equal($"Steel {_m}", Assert.Single(preview.GetProperty("newMaterials").EnumerateArray()).GetString());
        Assert.Empty(await ItemsAsync(admin, project));

        Assert.True((await SendAsync(admin, file, save: true, project)).GetProperty("saved").GetBoolean());
        var items = await ItemsAsync(admin, project);
        Assert.Equal(4, items.Count);
        var plate = Named(items, "Plate; \"thick\"");
        var props = plate.GetProperty("properties");
        Assert.Equal(("Wykonywana", "1234.50", "PLN", "Brutto", "2.4", $"{_m}-3"),
            (props.GetProperty("rodzaj").GetString(), props.GetProperty("price").GetString(), props.GetProperty("currency").GetString(),
             props.GetProperty("priceType").GetString(), props.GetProperty("mass").GetString(), props.GetProperty("importedNumber").GetString()));
        Assert.NotEqual(JsonValueKind.Null, plate.GetProperty("itemNumber").ValueKind);
        Assert.False(plate.GetProperty("ownerLocked").GetBoolean());

        var trolley = Named(items, "Trolley").GetProperty("id").GetGuid();
        var cost = (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{trolley}/bom/cost")).GetProperty("totals").EnumerateArray()
            .Select(t => $"{t.GetProperty("amount").GetDecimal():0.##} {t.GetProperty("currency")}").ToArray();
        Assert.Equal(["125 EUR", "2469 PLN"], cost);
        Assert.Contains((await admin.GetFromJsonAsync<JsonElement>($"/api/items/{trolley}/history")).EnumerateArray(), h => h.GetRawText().Contains("bom_added"));

        // The catalogs know the manufacturer with its type and subtype.
        var maker = Assert.Single((await admin.GetFromJsonAsync<JsonElement>("/api/manufacturers")).EnumerateArray(), m => m.GetProperty("name").GetString() == $"Maker {_m}");
        var detail = (await admin.GetFromJsonAsync<JsonElement>($"/api/manufacturers/{maker.GetProperty("id")}")).GetRawText();
        Assert.Contains("Ball", detail);
        Assert.Contains("Sealed", detail);

        // Again, with one more part: the rest is recognised and left alone.
        var again = await SendAsync(admin, file + $"\n{_m}-5;Wheel;Part;Purchased;{_m}-1;4;;MAKER {_m};BALL;;;;;;", save: true, project);
        Assert.Equal((1, 0, 0, 4), (again.GetProperty("parts").GetInt32(), again.GetProperty("assemblies").GetInt32(), again.GetProperty("links").GetInt32(), again.GetProperty("existing").GetInt32()));
        items = await ItemsAsync(admin, project);
        Assert.Equal(5, items.Count);
        Assert.Equal($"Maker {_m}", Named(items, "Wheel").GetProperty("properties").GetProperty("manufacturer").GetString());

        // A copy is another item, so it does not answer to the imported number.
        var copy = (await (await admin.PostAsJsonAsync($"/api/items/{trolley}/duplicate", new { })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.DoesNotContain("importedNumber", (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{copy}")).GetRawText());
    }

    [Fact]
    public async Task A_mistyped_price_is_refused_and_not_guessed()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var project = await admin.CreateProjectAsync("Import prices " + _m);
        string[] wrong = ["12..50", "1.2.3", "12 50", "1,23,456", "1.234.56", "."];
        string[] right = ["12.50", "12,50", "1 234,50", "1.234,50", "1,234.50", "1 234 567", "7"];
        string Csv(string[] prices) => "Number;Name;Kind;Price\n" + string.Join("\n", prices.Select((x, i) => $"{_m}{i};N{i};Purchased;{x}"));

        var errors = Issues(await SendAsync(admin, Csv(wrong), save: true, project), "errors");
        Assert.Equal(wrong.Select((x, i) => $"{i + 2} price badNumber {x}"), errors);
        Assert.Empty(await ItemsAsync(admin, project));
        Assert.Empty(Issues(await SendAsync(admin, Csv(right), save: false, project), "errors"));
    }

    [Fact]
    public async Task A_quote_left_open_is_an_error_and_a_cell_of_several_lines_is_one_row()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var project = await admin.CreateProjectAsync("Import quotes " + _m);
        const string head = "Number;Name;Kind\n";
        foreach (var body in new[]
        {
            $"{_m}a;A;Purchased\n{_m}b;\"B;Purchased\n{_m}c;C;Purchased",         // never closed
            $"{_m}a;A;Purchased\n{_m}b;\"B;Purchased\n{_m}c;\"C\";Purchased",     // closed by the next row's quote
        })
        {
            var result = await SendAsync(admin, head + body, save: true, project);
            Assert.False(result.GetProperty("saved").GetBoolean());
            Assert.Equal(["3  badQuotes"], Issues(result, "errors").Select(e => e.TrimEnd()));
        }
        Assert.Empty(await ItemsAsync(admin, project));

        // Rows are counted as a spreadsheet counts them.
        var counted = await SendAsync(admin, head + $"{_m}a;\"A\nsecond line \"\"x\"\"\";Purchased\n{_m}b;;Purchased", save: false, project);
        Assert.Equal(["3 name missingValue"], Issues(counted, "errors").Select(e => e.TrimEnd()));
    }

    // The catalogs are unique as written, so "Firma" and "FIRMA" can both be there.
    [Fact]
    public async Task Names_that_differ_only_by_case_are_told_apart()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var project = await admin.CreateProjectAsync("Import case " + _m);
        async Task<int> AddAsync(string path, object body)
        {
            var response = await admin.PostAsJsonAsync(path, body);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        }
        foreach (var name in new[] { "Firma", "FIRMA" })
        {
            var maker = await AddAsync("/api/manufacturers", new { name = $"{name} {_m}" });
            await AddAsync($"/api/manufacturers/{maker}/product-types", new { name = name == "Firma" ? "Ball" : "Roller" });
            await AddAsync("/api/materials", new { name = $"{name} steel {_m}" });
            await AddAsync("/api/clients", new { name = $"{name} client {_m}" });
        }

        var saved = await SendAsync(admin, $"""
            Number;Name;Kind;Manufacturer;Series/Type;Material;Client
            {_m}1;One;Purchased;Firma {_m};Ball;;
            {_m}2;Two;Purchased;FIRMA {_m};Roller;;
            {_m}3;Three;Purchased;FIRMA {_m};Ball;;
            {_m}4;Four;Manufactured;;;FIRMA steel {_m};
            {_m}5;Five;Client's;;;;FIRMA client {_m}
            """, save: true, project);
        Assert.Empty(Issues(saved, "errors"));
        Assert.True(saved.GetProperty("saved").GetBoolean());
        Assert.Empty(saved.GetProperty("newManufacturers").EnumerateArray());
        Assert.Empty(saved.GetProperty("newMaterials").EnumerateArray());
        var items = await ItemsAsync(admin, project);
        string? Value(string name, string key) => Named(items, name).GetProperty("properties").GetProperty(key).GetString();
        Assert.Equal(($"Firma {_m}", $"FIRMA {_m}", $"FIRMA {_m}", $"FIRMA steel {_m}", $"FIRMA client {_m}"),
            (Value("One", "manufacturer"), Value("Two", "manufacturer"), Value("Three", "manufacturer"), Value("Four", "material"), Value("Five", "client")));

        // The new type went to the manufacturer that was named, and only there.
        var makers = (await admin.GetFromJsonAsync<JsonElement>($"/api/manufacturers?search={_m}")).EnumerateArray().ToList();
        async Task<string> TypesAsync(string name)
        {
            var id = makers.Single(m => m.GetProperty("name").GetString() == $"{name} {_m}").GetProperty("id").GetInt32();
            var maker = await admin.GetFromJsonAsync<JsonElement>($"/api/manufacturers/{id}");
            return string.Join(",", maker.GetProperty("productTypes").EnumerateArray().Select(t => t.GetProperty("name").GetString()).Order());
        }
        Assert.Equal(("Ball", "Ball,Roller"), (await TypesAsync("Firma"), await TypesAsync("FIRMA")));

        // Of a type the catalog does not have yet, the first row gives the spelling.
        saved = await SendAsync(admin, $"""
            Number;Name;Kind;Manufacturer;Series/Type
            {_m}10;Ten;Purchased;Firma {_m};Needle
            {_m}11;Eleven;Purchased;Firma {_m};NEEDLE
            """, save: true, project);
        Assert.Empty(Issues(saved, "errors"));
        Assert.Equal("Ball,Needle", await TypesAsync("Firma"));
        items = await ItemsAsync(admin, project);
        Assert.Equal(("Needle", "Needle"), (Value("Ten", "productType"), Value("Eleven", "productType")));

        // A third spelling could be either; with one entry it still finds it.
        await AddAsync("/api/materials", new { name = $"Brass {_m}" });
        var guess = await SendAsync(admin, $"""
            Number;Name;Kind;Manufacturer;Material;Client
            {_m}6;Six;Purchased;firma {_m};;
            {_m}7;Seven;Manufactured;;firma steel {_m};
            {_m}8;Eight;Client's;;;firma client {_m}
            {_m}9;Nine;Manufactured;;BRASS {_m};
            """, save: true, project);
        Assert.Equal([$"2 manufacturer ambiguousName firma {_m}", $"3 material ambiguousName firma steel {_m}", $"4 client ambiguousName firma client {_m}"],
            Issues(guess, "errors"));
        Assert.Empty(guess.GetProperty("newMaterials").EnumerateArray());
        Assert.Equal(7, (await ItemsAsync(admin, project)).Count);
    }

    [Fact]
    public async Task Mistakes_are_named_by_line_and_nothing_is_saved()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var project = await admin.CreateProjectAsync("Import errors " + _m);
        var result = await SendAsync(admin, $"""
            Number,Name,Kind,Parent assembly,Quantity,Standard,Price,Currency,Client,Colour
            {_m}a,A,Manufactured,{_m}c,1,,,,,
            {_m}b,B,Manufactured,{_m}a,1,,,,,red
            {_m}c,C,Manufactured,{_m}b,1,,,,,
            {_m}d,,Purchased,,,ISO 1,abc,CHF,,
            {_m}e,E,Odd,nowhere,-1,,,,,
            {_m}f,F,Client's,,,,,,Nobody {_m},
            {_m}a,Other,,,,,,,,
            ,G,Purchased,,,,,,,
            """, save: true, project);
        Assert.False(result.GetProperty("saved").GetBoolean());
        var errors = Issues(result, "errors");
        foreach (var expected in new[]
        {
            "5 name missingValue", "5 price badNumber abc", "5 currency unknownWord CHF", "6 kind unknownWord Odd", "6 parent unknownParent nowhere",
            "6 quantity badNumber -1", $"7 client unknownClient Nobody {_m}", "8 name differs Other", "9 number missingValue",
        })
            Assert.Contains(expected, errors);
        Assert.Single(errors, e => e.Contains(" loop "));
        Assert.Equal(10, errors.Length);
        Assert.Contains("1  unknownColumn Colour", Issues(result, "warnings"));
        Assert.Contains("5 norm notForKind ISO 1", Issues(result, "warnings"));
        Assert.Empty(await ItemsAsync(admin, project));

        Assert.Equal(["1 number missingColumn", "1 kind missingColumn"], Issues(await SendAsync(admin, "Name;x\na;b", save: true), "errors"));
        Assert.Equal(["1  empty"], Issues(await SendAsync(admin, "", save: true), "errors"));
    }

    [Fact]
    public async Task The_template_of_every_language_imports_as_it_is_and_only_for_an_administrator()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        foreach (var language in new[] { "pl", "en", "de", "fr" })
        {
            var preview = await SendAsync(admin, await admin.GetByteArrayAsync($"/api/import/items/template?language={language}"), save: false);
            Assert.Empty(Issues(preview, "errors"));
            Assert.Empty(Issues(preview, "warnings"));
            Assert.Equal((3, 1, 3), (preview.GetProperty("parts").GetInt32(), preview.GetProperty("assemblies").GetInt32(), preview.GetProperty("links").GetInt32()));
        }

        // As Excel in Polish saves "CSV": the Windows code page.
        var old = CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetBytes($"Numer;Nazwa;Rodzaj\n{_m};Łożysko;Zakupowa");
        Assert.Equal("Łożysko", (await SendAsync(admin, old, save: false, language: "pl")).GetProperty("items")[0].GetProperty("name").GetString());

        await admin.CreateUserAsync("imp" + _m, "haslo1234");
        using var user = factory.CreateClient();
        await user.LoginAsync("imp" + _m, "haslo1234");
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/import/items/template")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync("/api/import/items", new MultipartFormDataContent { { new StringContent("x"), "language" } })).StatusCode);
    }
}
