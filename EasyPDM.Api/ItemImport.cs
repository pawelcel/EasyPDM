using System.Text.RegularExpressions;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

// Settings -> Import: parts, assemblies and their BOMs from a CSV file, one line per item. An item
// used in several assemblies has a line for each, with the same number. Everything the file says is
// checked first and shown; it is saved whole or not at all.
//
// The items get EasyPDM's own numbers. The number from the file stays in properties.importedNumber,
// where search finds it, and is how a second import knows what is already here: such an item is used
// as a component but not changed.
static partial class ItemImport
{
    public const string NumberKey = "importedNumber";
    public const int MaxRows = 20_000;

    public sealed record Issue(int Line, string? Column, string Code, string? Value);

    public sealed class Entry
    {
        public required int Line;
        public required string Number;
        public string Name = "";
        public string ItemType = "";
        public string Kind = "";
        public Dictionary<string, string> Fields = [];
        public Dictionary<string, string> Raw = [];
        public Guid Id = Guid.NewGuid();
        public Guid? Existing;
    }

    public sealed record Link(int Line, string Parent, string Child, decimal Quantity);

    public sealed class Plan
    {
        public List<Entry> Entries = [];
        public List<Link> Links = [];
        public List<Issue> Errors = [];
        public List<Issue> Warnings = [];
        public SortedSet<string> NewMaterials = new(StringComparer.OrdinalIgnoreCase);
        // Manufacturer -> type -> subtypes that the catalog does not have.
        // Exact names: the catalog may hold two manufacturers, or two types, that differ only by case.
        public SortedDictionary<string, SortedDictionary<string, SortedSet<string>>> NewProducts = new(StringComparer.Ordinal);
        public SortedSet<string> NewManufacturers = new(StringComparer.OrdinalIgnoreCase);
    }

    // The columns, by the names they may have (pl, en, de, fr first: the template uses those).
    public static readonly (string Key, string[] Names)[] Columns =
    [
        ("number", ["Numer", "Number", "Nummer", "Numéro"]),
        ("name", ["Nazwa", "Name", "Name", "Nom"]),
        ("type", ["Typ", "Type", "Typ", "Type"]),
        ("kind", ["Rodzaj", "Kind", "Art", "Genre"]),
        ("parent", ["Złożenie nadrzędne", "Parent assembly", "Übergeordnete Baugruppe", "Assemblage parent"]),
        ("quantity", ["Ilość", "Quantity", "Menge", "Quantité"]),
        ("material", ["Materiał", "Material", "Material", "Matériau"]),
        ("norm", ["Norma", "Standard", "Norm", "Norme"]),
        ("manufacturer", ["Producent", "Manufacturer", "Hersteller", "Fabricant"]),
        ("productType", ["Seria/Typ", "Series/Type", "Serie/Typ", "Série/Type"]),
        ("productSubtype", ["Podtyp", "Subtype", "Untertyp", "Sous-type"]),
        ("orderNumber", ["Numer zamówieniowy 1", "Order number 1", "Bestellnummer 1", "Référence de commande 1", "Numer zamówieniowy", "Order number", "Bestellnummer", "Référence de commande"]),
        ("orderNumber2", ["Numer zamówieniowy 2", "Order number 2", "Bestellnummer 2", "Référence de commande 2"]),
        ("price", ["Cena", "Price", "Preis", "Prix"]),
        ("currency", ["Waluta", "Currency", "Währung", "Devise"]),
        ("priceType", ["Netto/Brutto", "Net/Gross", "Netto/Brutto", "HT/TTC"]),
        ("mass", ["Masa [kg]", "Mass [kg]", "Masse [kg]", "Masse [kg]", "Masa", "Mass", "Masse"]),
        ("client", ["Klient", "Client", "Kunde", "Client"]),
        ("clientName2", ["Nazwa 2", "Name 2", "Name 2", "Nom 2"]),
        ("notes", ["Dodatkowe informacje", "Additional information", "Zusätzliche Informationen", "Informations complémentaires"]),
    ];

    private static readonly string[] Languages = ["pl", "en", "de", "fr"];

    private static readonly Dictionary<string, string> Types = Words(
        ("part", ["część", "part", "teil", "pièce"]),
        ("assembly", ["złożenie", "assembly", "baugruppe", "assemblage"]));

    private static readonly Dictionary<string, string> Kinds = Words(
        ("made", ["wykonywana", "wykonywane", "manufactured", "gefertigt", "fabriqué", "fabriquée"]),
        ("bought", ["zakupowa", "zakupowe", "purchased", "zugekauft", "acheté", "achetée"]),
        ("standard", ["normalia", "standard part", "standard", "normteil", "pièce standard"]),
        ("client", ["klienta", "client's", "client", "kundenteil", "vom kunden", "du client"]));

    private static readonly Dictionary<string, string> PriceTypes = Words(
        ("Netto", ["netto", "net", "ht"]), ("Brutto", ["brutto", "gross", "ttc"]));

    // The fields each kind has in the panel (PART_KIND_FIELDS in part-property-form.tsx): anything
    // else would be data nobody sees but search finds.
    private static readonly Dictionary<string, (string Stored, string[] Fields)> PartKinds = new()
    {
        ["made"] = ("Wykonywana", ["material", "price", "currency", "priceType"]),
        ["bought"] = ("Zakupowa", ["manufacturer", "productType", "productSubtype", "orderNumber", "orderNumber2", "price", "currency", "priceType"]),
        ["standard"] = ("Normalia", ["material", "norm", "price", "currency", "priceType"]),
        ["client"] = ("Klienta", ["client", "clientName2"]),
    };

    private static readonly Dictionary<string, (string Stored, string[] Fields)> AssemblyKinds = new()
    {
        ["made"] = ("Wykonywane", []),
        ["bought"] = ("Zakupowe", ["manufacturer", "productType", "productSubtype", "price", "currency", "priceType"]),
        ["client"] = ("Klienta", ["client", "clientName2"]),
    };

    private static Dictionary<string, string> Words(params (string Value, string[] Names)[] words) =>
        words.SelectMany(w => w.Names.Select(n => (n, w.Value))).ToDictionary(p => p.n, p => p.Value);

    private static string Fold(string text) => string.Join(' ', text.Replace('’', '\'').ToLowerInvariant()
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ---- The template ----

    public static string Template(string? language)
    {
        var n = Math.Max(0, Array.IndexOf(Languages, language));
        string Word(Dictionary<string, string> words, string value) => value switch
        {
            // The first word of each language, as the panel shows the kind.
            "part" => new[] { "Część", "Part", "Teil", "Pièce" }[n],
            "assembly" => new[] { "Złożenie", "Assembly", "Baugruppe", "Assemblage" }[n],
            "made" => new[] { "Wykonywana", "Manufactured", "Gefertigt", "Fabriqué" }[n],
            "bought" => new[] { "Zakupowa", "Purchased", "Zugekauft", "Acheté" }[n],
            _ => new[] { "Normalia", "Standard part", "Normteil", "Pièce standard" }[n],
        };
        string[] names =
        [
            new[] { "Wózek", "Trolley", "Wagen", "Chariot" }[n], new[] { "Płyta", "Plate", "Platte", "Plaque" }[n],
            new[] { "Łożysko", "Bearing", "Lager", "Roulement" }[n], new[] { "Śruba M8x20", "Screw M8x20", "Schraube M8x20", "Vis M8x20" }[n],
        ];
        var comma = language == "en" ? "." : ",";
        Dictionary<string, string>[] rows =
        [
            new() { ["number"] = "100", ["name"] = names[0], ["type"] = Word(Types, "assembly"), ["kind"] = Word(Kinds, "made") },
            new() { ["number"] = "101", ["name"] = names[1], ["type"] = Word(Types, "part"), ["kind"] = Word(Kinds, "made"), ["parent"] = "100", ["quantity"] = "1", ["material"] = "S235JR", ["mass"] = $"2{comma}4" },
            new() { ["number"] = "102", ["name"] = names[2], ["type"] = Word(Types, "part"), ["kind"] = Word(Kinds, "bought"), ["parent"] = "100", ["quantity"] = "4", ["manufacturer"] = "SKF", ["orderNumber"] = "6204-2RSH", ["price"] = $"12{comma}5", ["currency"] = "EUR", ["priceType"] = n == 3 ? "HT" : n == 1 ? "Net" : "Netto" },
            new() { ["number"] = "103", ["name"] = names[3], ["type"] = Word(Types, "part"), ["kind"] = Word(Kinds, "standard"), ["parent"] = "100", ["quantity"] = "8", ["norm"] = "ISO 4017" },
        ];
        var lines = new List<string> { string.Join(';', Columns.Select(c => c.Names[n])) };
        lines.AddRange(rows.Select(r => string.Join(';', Columns.Select(c => r.GetValueOrDefault(c.Key, "")))));
        return string.Join("\r\n", lines) + "\r\n";
    }

    // ---- Reading and checking ----

    public static async Task<Plan> ReadAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string text)
    {
        var plan = new Plan();
        var records = CsvText.Parse(text, out var badQuotes);
        if (badQuotes is { } at)
        {
            plan.Errors.Add(new(at, null, "badQuotes", null));
            return plan;
        }
        if (records.Count < 2)
        {
            plan.Errors.Add(new(1, null, "empty", null));
            return plan;
        }
        if (records.Count - 1 > MaxRows)
        {
            plan.Errors.Add(new(1, null, "tooManyRows", MaxRows.ToString(CultureInfo.InvariantCulture)));
            return plan;
        }

        var columns = new Dictionary<string, int>();
        var (headerLine, header) = records[0];
        for (var i = 0; i < header.Count; i++)
        {
            if (header[i].Length == 0)
                continue;
            var key = Columns.FirstOrDefault(c => c.Names.Any(n => Fold(n) == Fold(header[i]))).Key;
            if (key is null)
                plan.Warnings.Add(new(headerLine, null, "unknownColumn", header[i]));
            else if (!columns.TryAdd(key, i))
                plan.Errors.Add(new(headerLine, key, "columnTwice", header[i]));
        }
        foreach (var key in new[] { "number", "name", "kind" })
            if (!columns.ContainsKey(key))
                plan.Errors.Add(new(headerLine, key, "missingColumn", null));
        if (plan.Errors.Count > 0)
            return plan;

        var byNumber = new Dictionary<string, Entry>();
        var links = new Dictionary<(string, string), Link>();
        foreach (var (line, record) in records.Skip(1))
        {
            var raw = new Dictionary<string, string>();
            foreach (var (key, i) in columns)
                if (i < record.Count && record[i].Length > 0)
                    // The apostrophe our own export puts before a value Excel would take for a formula.
                    raw[key] = record[i] is ['\'', '=' or '+' or '-' or '@', ..] ? record[i][1..] : record[i];

            raw.Remove("parent", out var parent);
            raw.Remove("quantity", out var quantityText);
            if (!raw.Remove("number", out var number))
            {
                plan.Errors.Add(new(line, "number", "missingValue", null));
                continue;
            }
            if (!byNumber.TryGetValue(number, out var entry))
            {
                byNumber[number] = entry = new Entry { Line = line, Number = number, Raw = raw };
                plan.Entries.Add(entry);
            }
            else
                // The same item in another assembly: its data may be left out, but not differ.
                foreach (var (key, value) in raw)
                    if (!entry.Raw.TryAdd(key, value) && entry.Raw[key] != value)
                        plan.Errors.Add(new(line, key, "differs", value));

            var quantity = 1m;
            if (quantityText is not null && (Number(quantityText) is not { } q || q <= 0))
                plan.Errors.Add(new(line, "quantity", "badNumber", quantityText));
            else if (quantityText is not null)
                quantity = Number(quantityText)!.Value;
            if (parent is null)
                continue;
            if (links.TryGetValue((parent, number), out var known))
            {
                links[(parent, number)] = known with { Quantity = known.Quantity + quantity };
                plan.Warnings.Add(new(line, "parent", "merged", number));
            }
            else
                links[(parent, number)] = new(line, parent, number, quantity);
        }

        var existing = await ExistingAsync(conn, tx, [.. byNumber.Keys, .. links.Keys.Select(k => k.Item1)]);
        var catalog = await Catalog.ReadAsync(conn, tx);
        var parents = links.Keys.Select(k => k.Item1).ToHashSet();
        foreach (var entry in plan.Entries)
        {
            if (existing.TryGetValue(entry.Number, out var id))
            {
                entry.Existing = id;
                entry.Name = entry.Raw.GetValueOrDefault("name", "");
                plan.Warnings.Add(new(entry.Line, "number", "exists", entry.Number));
            }
            else
                Check(plan, entry, parents.Contains(entry.Number), catalog);
        }

        foreach (var link in links.Values)
        {
            if (byNumber.TryGetValue(link.Parent, out var parent) ? parent.Existing is not null : existing.ContainsKey(link.Parent))
                // Its BOM may have been worked on since; an import does not change it.
                plan.Warnings.Add(new(link.Line, "parent", "parentExists", link.Parent));
            else if (parent is null)
                plan.Errors.Add(new(link.Line, "parent", "unknownParent", link.Parent));
            else if (parent.ItemType == "part")
                plan.Errors.Add(new(link.Line, "parent", "parentIsPart", link.Parent));
            else
                plan.Links.Add(link);
        }
        FindLoop(plan);
        return plan;
    }

    private static void Check(Plan plan, Entry entry, bool hasChildren, Catalog catalog)
    {
        void Error(string column, string code, string? value = null) => plan.Errors.Add(new(entry.Line, column, code, value));
        var raw = new Dictionary<string, string>(entry.Raw);

        if (raw.Remove("name", out var name))
            entry.Name = name;
        else
            Error("name", "missingValue");

        if (!raw.Remove("type", out var type))
            entry.ItemType = hasChildren ? "assembly" : "part";
        else if (Types.TryGetValue(Fold(type), out var itemType))
            entry.ItemType = itemType;
        else
        {
            Error("type", "unknownWord", type);
            return;
        }

        if (!raw.Remove("kind", out var kindText))
        {
            Error("kind", "missingValue");
            return;
        }
        if (!Kinds.TryGetValue(Fold(kindText), out var kindKey)
            || !(entry.ItemType == "assembly" ? AssemblyKinds : PartKinds).TryGetValue(kindKey, out var kind))
        {
            Error("kind", "unknownWord", kindText);
            return;
        }
        entry.Kind = kind.Stored;

        // Currency or net/gross alone, as a filled-down column leaves them, say nothing.
        if (!raw.ContainsKey("price"))
        {
            raw.Remove("currency");
            raw.Remove("priceType");
        }
        foreach (var (key, value) in raw)
        {
            if (key is not ("mass" or "notes") && !kind.Fields.Contains(key))
            {
                plan.Warnings.Add(new(entry.Line, key, "notForKind", value));
                continue;
            }
            switch (key)
            {
                case "mass" or "price":
                    if (Number(value) is { } n && n >= 0)
                        entry.Fields[key] = n.ToString(CultureInfo.InvariantCulture);
                    else
                        Error(key, "badNumber", value);
                    break;
                case "currency":
                    var currency = value.ToUpperInvariant() switch { "ZŁ" => "PLN", "€" => "EUR", "$" => "USD", var c => c };
                    if (currency is "PLN" or "EUR" or "USD")
                        entry.Fields[key] = currency;
                    else
                        Error(key, "unknownWord", value);
                    break;
                case "priceType":
                    if (PriceTypes.TryGetValue(Fold(value), out var priceType))
                        entry.Fields[key] = priceType;
                    else
                        Error(key, "unknownWord", value);
                    break;
                default:
                    entry.Fields[key] = value;
                    break;
            }
        }

        // The catalogs are tied to items by name, so a name written another way takes the catalog's spelling
        // (Names.Find) -- unless several entries differ only by case and none is written like this one.
        if (entry.Fields.TryGetValue("material", out var material))
        {
            var match = catalog.Materials.Find(material, out var known, out _);
            if (match == Match.Several)
                Error("material", "ambiguousName", material);
            else if (match == Match.One)
                entry.Fields["material"] = known;
            else if (!plan.NewMaterials.Add(material))
                entry.Fields["material"] = plan.NewMaterials.First(m => m.Equals(material, StringComparison.OrdinalIgnoreCase));
        }
        CheckProduct(plan, entry, catalog, Error);
        if (entry.Fields.TryGetValue("client", out var client))
        {
            var match = catalog.Clients.Find(client, out var known, out var names2);
            if (match != Match.One)
                Error("client", match == Match.Several ? "ambiguousName" : "unknownClient", client);
            else
            {
                entry.Fields["client"] = known;
                if (entry.Fields.TryGetValue("clientName2", out var name2))
                {
                    match = names2!.Find(name2, out var knownName2, out _);
                    if (match == Match.One)
                        entry.Fields["clientName2"] = knownName2;
                    else
                        Error("clientName2", match == Match.Several ? "ambiguousName" : "unknownClient", name2);
                }
            }
        }
        else if (entry.Fields.ContainsKey("clientName2"))
            Error("client", "missingValue");
    }

    private static void CheckProduct(Plan plan, Entry entry, Catalog catalog, Action<string, string, string?> error)
    {
        var maker = entry.Fields.GetValueOrDefault("manufacturer");
        var type = entry.Fields.GetValueOrDefault("productType");
        var subtype = entry.Fields.GetValueOrDefault("productSubtype");
        if (subtype is not null && type is null)
            error("productType", "missingValue", null);
        else if (type is not null && maker is null)
            error("manufacturer", "missingValue", null);
        if (maker is null)
            return;

        var match = catalog.Products.Find(maker, out var knownMaker, out var knownTypes);
        if (match == Match.Several)
        {
            error("manufacturer", "ambiguousName", maker);
            return;
        }
        if (match == Match.One)
            maker = knownMaker;
        else if (!plan.NewManufacturers.Add(maker))
            maker = plan.NewManufacturers.First(m => m.Equals(maker, StringComparison.OrdinalIgnoreCase));
        entry.Fields["manufacturer"] = maker;
        if (type is null)
            return;

        string? knownType = null;
        Names<bool>? knownSubtypes = null;
        match = knownTypes?.Find(type, out knownType, out knownSubtypes) ?? Match.None;
        if (match == Match.Several)
        {
            error("productType", "ambiguousName", type);
            return;
        }
        var typeIsKnown = match == Match.One;
        if (typeIsKnown)
        {
            entry.Fields["productType"] = type = knownType!;
            if (subtype is null)
                return;
            match = knownSubtypes!.Find(subtype, out var knownSubtype, out _);
            if (match == Match.Several)
                error("productSubtype", "ambiguousName", subtype);
            if (match == Match.One)
                entry.Fields["productSubtype"] = knownSubtype;
            if (match != Match.None)
                return;
        }
        if (!plan.NewProducts.TryGetValue(maker, out var types))
            plan.NewProducts[maker] = types = new(StringComparer.Ordinal);
        // A type the catalog does not have takes the spelling of its first row.
        if (!typeIsKnown)
            entry.Fields["productType"] = type = types.Keys.FirstOrDefault(t => t.Equals(type, StringComparison.OrdinalIgnoreCase)) ?? type;
        if (!types.TryGetValue(type, out var subtypes))
            types[type] = subtypes = new(StringComparer.OrdinalIgnoreCase);
        if (subtype is not null && !subtypes.Add(subtype))
            entry.Fields["productSubtype"] = subtypes.First(s => s.Equals(subtype, StringComparison.OrdinalIgnoreCase));
    }

    // Only among the new items: one that is already here cannot contain an item that is not.
    private static void FindLoop(Plan plan)
    {
        var waiting = plan.Entries.ToDictionary(e => e.Number, _ => 0);
        foreach (var link in plan.Links)
            waiting[link.Child]++;
        var children = plan.Links.ToLookup(l => l.Parent);
        var ready = new Queue<string>(waiting.Where(w => w.Value == 0).Select(w => w.Key));
        while (ready.TryDequeue(out var number))
        {
            waiting.Remove(number);
            foreach (var link in children[number])
                if (--waiting[link.Child] == 0)
                    ready.Enqueue(link.Child);
        }
        // What is left is in a loop or below one; a line of the loop itself is found by going up.
        if (waiting.Count == 0)
            return;
        var above = plan.Links.Where(l => waiting.ContainsKey(l.Parent) && waiting.ContainsKey(l.Child)).ToLookup(l => l.Child);
        var seen = new HashSet<string>();
        var at = waiting.Keys.First();
        while (seen.Add(at))
            at = above[at].First().Parent;
        plan.Errors.Add(new(above[at].First().Line, "parent", "loop", at));
    }

    // "12.5", ",5" and "1234,50"; or groups of three digits, all with the same separator, and another
    // one before the decimals: "1 234,50", "1.234,50", "1,234.50", "1.234.567". Anything else is a
    // mistake to report, such as "12..50", and not a number to guess.
    [GeneratedRegex(@"^[+-]?(?:\d*(?:[.,]\d*)?|\d{1,3}(?<group>[\s.,])\d{3}(?:\k<group>\d{3})*(?:(?!\k<group>)[.,]\d+)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    private static decimal? Number(string text)
    {
        text = text.Trim();
        if (!NumberPattern().IsMatch(text))
            return null;
        text = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        var last = text.LastIndexOfAny([',', '.']);
        if (last >= 0 && text.IndexOf(text[last]) < last)
            text = text.Replace(text[last].ToString(), "");
        else if (last >= 0)
            text = text[..last].Replace(",", "").Replace(".", "") + "." + text[(last + 1)..];
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            && n < 1_000_000_000_000m ? n : null;
    }

    private static async Task<Dictionary<string, Guid>> ExistingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string[] numbers)
    {
        await using var cmd = new NpgsqlCommand($"""
            SELECT properties ->> '{NumberKey}', id FROM items
            WHERE properties ? '{NumberKey}' AND properties ->> '{NumberKey}' = ANY(@numbers) AND item_type IN ('part', 'assembly')
            ORDER BY item_number DESC;
            """, conn, tx);
        cmd.Parameters.AddWithValue("numbers", numbers);
        var result = new Dictionary<string, Guid>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result[reader.GetString(0)] = reader.GetGuid(1);
        return result;
    }

    private enum Match { None, One, Several }

    // Names in a catalog are unique as they are written, so "Firma" and "FIRMA" can both be there. The
    // same spelling always wins; another case is accepted only while one entry alone fits it.
    private sealed class Names<T>
    {
        private readonly Dictionary<string, Dictionary<string, T>> _byName = new(StringComparer.OrdinalIgnoreCase);

        public T GetOrAdd(string name, Func<T> create)
        {
            if (!_byName.TryGetValue(name, out var spellings))
                _byName[name] = spellings = new(StringComparer.Ordinal);
            if (!spellings.TryGetValue(name, out var value))
                spellings[name] = value = create();
            return value;
        }

        public Match Find(string name, out string known, out T? value)
        {
            (known, value) = (name, default);
            if (!_byName.TryGetValue(name, out var spellings))
                return Match.None;
            if (spellings.TryGetValue(name, out value))
                return Match.One;
            if (spellings.Count > 1)
                return Match.Several;
            (known, value) = spellings.First();
            return Match.One;
        }
    }

    private sealed class Catalog
    {
        public Names<bool> Materials = new();
        // Manufacturer -> type -> subtype.
        public Names<Names<Names<bool>>> Products = new();
        // Client -> name 2.
        public Names<Names<bool>> Clients = new();

        public static async Task<Catalog> ReadAsync(NpgsqlConnection conn, NpgsqlTransaction tx)
        {
            var c = new Catalog();
            async Task RowsAsync(string sql, Action<NpgsqlDataReader> row)
            {
                await using var cmd = new NpgsqlCommand(sql, conn, tx);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    row(reader);
            }
            await RowsAsync("SELECT name FROM materials ORDER BY id;", r => c.Materials.GetOrAdd(r.GetString(0), () => true));
            await RowsAsync("""
                SELECT m.name, t.name, s.name FROM manufacturers m
                LEFT JOIN manufacturer_product_types t ON t.manufacturer_id = m.id
                LEFT JOIN manufacturer_product_subtypes s ON s.product_type_id = t.id ORDER BY m.id, t.id, s.id;
                """, r =>
            {
                var types = c.Products.GetOrAdd(r.GetString(0), () => new());
                if (r.IsDBNull(1))
                    return;
                var subtypes = types.GetOrAdd(r.GetString(1), () => new());
                if (!r.IsDBNull(2))
                    subtypes.GetOrAdd(r.GetString(2), () => true);
            });
            await RowsAsync("SELECT c.name, n.name2 FROM clients c LEFT JOIN client_name2 n ON n.client_id = c.id ORDER BY c.id, n.id;", r =>
            {
                var names2 = c.Clients.GetOrAdd(r.GetString(0), () => new());
                if (!r.IsDBNull(1))
                    names2.GetOrAdd(r.GetString(1), () => true);
            });
            return c;
        }
    }

    // ---- Saving ----

    public static async Task SaveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, HttpContext ctx, Plan plan, Guid? projectId)
    {
        var user = (CurrentUser)ctx.Items["CurrentUser"]!;
        await SaveProductsAsync(conn, tx, ctx, plan);
        foreach (var material in plan.NewMaterials)
            await MaterialCatalog.EnsureFromPropertiesAsync(JsonSerializer.SerializeToElement(new { material }), conn, tx, user.Id);

        var priceBy = await PropertyEndpoints.FullNameAsync(conn, user.Id);
        var today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var components = plan.Links.Select(l => l.Child).ToHashSet();
        int root;
        await using (var rootCmd = new NpgsqlCommand("SELECT COALESCE(MAX(root_position), 0) FROM items WHERE project_id IS NOT DISTINCT FROM @project;", conn, tx))
        {
            rootCmd.Parameters.Add(Uuid("project", projectId));
            root = (int)(await rootCmd.ExecuteScalarAsync())!;
        }

        // Nobody's: a person who imports a whole database is not working on all of it, and items
        // held by them could not be edited by anyone else.
        // In one statement, as a file may have thousands of lines; numbered in the order of the file.
        var fresh = plan.Entries.Where(e => e.Existing is null).ToList();
        string Properties(Entry entry)
        {
            var props = new Dictionary<string, string>(entry.Fields) { ["rodzaj"] = entry.Kind, [NumberKey] = entry.Number };
            if (props.ContainsKey("price"))
            {
                props.TryAdd("currency", "PLN");
                props["priceDate"] = today;
                if (priceBy is not null)
                    props[PropertyEndpoints.PriceByKey] = priceBy;
            }
            return JsonSerializer.Serialize(props);
        }
        await using (var cmd = new NpgsqlCommand($"""
            INSERT INTO items (id, project_id, item_type, file_name, properties, item_number, item_number_prefix, item_number_digits, item_number_with_name, revision_in_file_name,
                               status, revision_number, modified_at, root_position, owner_locked, created_by, show_in_tree)
            SELECT e.id, @project, e.type, e.name, e.props::jsonb, next_item_number(e.prefix, e.digits), e.prefix, e.digits,
                   (SELECT item_number_with_name FROM system_state WHERE id), {ItemNumbering.NewRevisionInFileNameSql}, 'w_pracy', 1, now(), @root + e.n, false, @user, e.show
            FROM (SELECT u.*, p.prefix, {ItemNumbering.NewDigitsSql} AS digits
                  FROM unnest(@ids, @types, @names, @props, @kinds, @show) WITH ORDINALITY AS u(id, type, name, props, kind, show, n)
                  LEFT JOIN item_number_prefixes p ON p.rodzaj = u.kind
                  ORDER BY u.n) e;
            """, conn, tx))
        {
            cmd.Parameters.Add(Uuid("project", projectId));
            cmd.Parameters.AddWithValue("root", root);
            cmd.Parameters.AddWithValue("user", user.Id);
            cmd.Parameters.AddWithValue("ids", fresh.Select(e => e.Id).ToArray());
            cmd.Parameters.AddWithValue("types", fresh.Select(e => e.ItemType).ToArray());
            cmd.Parameters.AddWithValue("names", fresh.Select(e => e.Name).ToArray());
            cmd.Parameters.AddWithValue("props", fresh.Select(Properties).ToArray());
            cmd.Parameters.AddWithValue("kinds", fresh.Select(e => (e.ItemType == "assembly" ? ItemEndpoints.AssemblyPrefixKind(e.Kind) : e.Kind) ?? "").ToArray());
            cmd.Parameters.AddWithValue("show", fresh.Select(e => !components.Contains(e.Number)).ToArray());
            await cmd.ExecuteNonQueryAsync();
        }

        var ids = plan.Entries.ToDictionary(e => e.Number, e => e.Existing ?? e.Id);
        var lines = plan.Links.GroupBy(l => l.Parent).SelectMany(g => g.Select((link, i) => (link, position: i + 1))).ToList();
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO item_relations (parent_id, child_id, quantity, position)
            SELECT * FROM unnest(@parents, @children, @quantities, @positions);
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("parents", lines.Select(l => ids[l.link.Parent]).ToArray());
            cmd.Parameters.AddWithValue("children", lines.Select(l => ids[l.link.Child]).ToArray());
            cmd.Parameters.AddWithValue("quantities", lines.Select(l => l.link.Quantity).ToArray());
            cmd.Parameters.AddWithValue("positions", lines.Select(l => l.position).ToArray());
            await cmd.ExecuteNonQueryAsync();
        }
        await StructureHistory.NewBomsAsync(conn, tx, lines.Select(l => ids[l.link.Parent]).Distinct(), user.Id);
    }

    private static async Task SaveProductsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, HttpContext ctx, Plan plan)
    {
        async Task<int> IdAsync(string sql, string name, int? owner = null)
        {
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("name", name);
            if (owner is not null)
                cmd.Parameters.AddWithValue("owner", owner.Value);
            return (int)(await cmd.ExecuteScalarAsync())!;
        }

        foreach (var name in plan.NewManufacturers)
        {
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "manufacturer", null, tx);
            await history.SaveAsync(await IdAsync("INSERT INTO manufacturers (name) VALUES (@name) RETURNING id;", name));
        }
        foreach (var (maker, types) in plan.NewProducts)
        {
            var makerId = await IdAsync("SELECT id FROM manufacturers WHERE name = @name;", maker);
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "manufacturer", makerId, tx);
            foreach (var (type, subtypes) in types)
            {
                // DO UPDATE, so that a type that is there already gives its id as well.
                var typeId = await IdAsync("""
                    INSERT INTO manufacturer_product_types (manufacturer_id, name) VALUES (@owner, @name)
                    ON CONFLICT (manufacturer_id, name) DO UPDATE SET name = EXCLUDED.name RETURNING id;
                    """, type, makerId);
                foreach (var subtype in subtypes)
                    await IdAsync("INSERT INTO manufacturer_product_subtypes (product_type_id, name) VALUES (@owner, @name) RETURNING id;", subtype, typeId);
            }
            await history.SaveAsync();
        }
    }

    private static NpgsqlParameter Uuid(string name, Guid? value) => new(name, NpgsqlDbType.Uuid) { Value = (object?)value ?? DBNull.Value };
}
