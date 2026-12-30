using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;

// BOM zagłębiony wielopoziomowo (nie tylko bezpośrednie dzieci) + eksport CSV.
// Struktura sama w sobie (dodawanie/usuwanie/kolejność krawędzi item_relations) jest
// w StructureEndpoints.cs — tu wyłącznie odczyt/eksport rozwiniętego drzewa BOM-u.
static class BomEndpoints
{
    public static void MapBomEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/settings/bom -> { columns: [{ key, visible }] } -- everyone (the BOM table reads it)
        app.MapGet("/api/settings/bom", async () =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return Results.Ok(await BomSettingsAsync(conn));
        });

        // PATCH /api/settings/bom   body: { hidden: ["norm", ...] } -- administrator
        app.MapPatch("/api/settings/bom", async (HttpContext ctx, BomSettingsRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Results.Text("Administrator rights required.", statusCode: StatusCodes.Status403Forbidden);
            var hidden = (body.Hidden ?? []).Distinct().ToArray();
            if (hidden.Any(h => OptionalColumns.All(c => c.Key != h)))
                return Results.BadRequest("Unknown BOM column.");
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO system_state (id, bom_hidden_columns) VALUES (true, @hidden)
                ON CONFLICT (id) DO UPDATE SET bom_hidden_columns = @hidden;
                """, conn))
            {
                cmd.Parameters.AddWithValue("hidden", hidden);
                await cmd.ExecuteNonQueryAsync();
            }
            return Results.Ok(await BomSettingsAsync(conn));
        });

        // GET /api/items/{id}/bom — zagłębione (depth >= 2) wpisy BOM-u tego elementu,
        // do dołączenia na ekranie pod bezpośrednimi dziećmi (te dziś obsługuje
        // tree.childrenOf po stronie frontendu — nie duplikujemy ich tutaj).
        app.MapGet("/api/items/{id:guid}/bom", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemExistsAsync(conn, id))
                return Results.NotFound();

            var rows = await FetchBomRowsAsync(conn, id);
            var result = rows
                .Where(r => r.Depth >= 2)
                .Select(r => new
                {
                    itemId = r.ChildId,
                    quantity = r.Quantity,
                    depth = r.Depth,
                    path = r.Path,
                    itemNumber = r.ItemNumber,
                    itemNumberPrefix = r.ItemNumberPrefix,
                    itemNumberLabel = ItemNumbering.Label(r.ItemNumber, r.ItemNumberPrefix, r.ItemNumberDigits),
                    recordName = ItemNumbering.RecordName(r.ItemNumber, r.ItemNumberPrefix,
                        r.ItemNumberDigits, r.ItemNumberWithName, r.FileName),
                    fileName = r.FileName,
                    revisionNumber = r.RevisionNumber,
                    revisionLabel = RevisionLabeling.Label(r.RevisionNumber),
                    properties = JsonDocument.Parse(r.PropertiesJson).RootElement
                });

            return Results.Ok(result);
        });

        // GET /api/items/{id}/bom/cost -> { totals: [{ currency, priceType, amount }], missing: [{ id, label }] }
        app.MapGet("/api/items/{id:guid}/bom/cost", async (Guid id) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (!await ItemExistsAsync(conn, id))
                return Results.NotFound();
            return Results.Ok(BomCost.Of([.. (await FetchBomRowsAsync(conn, id)).Select(r => new BomCost.Line(r.ChildId, r.ItemType,
                ItemNumbering.RecordName(r.ItemNumber, r.ItemNumberPrefix, r.ItemNumberDigits, r.ItemNumberWithName, r.FileName),
                r.ExtendedQuantity, r.Depth, r.PropertiesJson))]));
        });

        // GET /api/items/{id}/bom/csv — pełny (depth >= 1), zagłębiony BOM jako CSV
        // do pobrania (średnik jako separator + BOM UTF-8, żeby polski Excel otwierał
        // to poprawnie).
        app.MapGet("/api/items/{id:guid}/bom/csv", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemExistsAsync(conn, id))
                return Results.NotFound();

            var (fileName, bytes) = await BomCsvAsync(conn, id, prices: true);
            return Results.File(bytes, "text/csv; charset=utf-8", fileName);
        });

        // GET /api/items/{id}/used-in — "gdzie używane": WSZYSTKIE złożenia (na dowolnej
        // głębokości, nie tylko bezpośredni rodzic), do których ten element pośrednio albo
        // bezpośrednio należy — odwrotność /bom (tam schodzimy w dół drzewa, tu wchodzimy w
        // górę). Element współdzielony w wielu złożeniach/projektach (zob. komentarz przy
        // "candidates" w add-node-dialog.tsx) może mieć wielu "rodziców" na różnych
        // poziomach i w różnych projektach naraz — stąd DISTINCT po id złożenia, nawet gdyby
        // dawało się do niego dojść kilkoma różnymi ścieżkami.
        app.MapGet("/api/items/{id:guid}/used-in", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemExistsAsync(conn, id))
                return Results.NotFound();

            const string sql = """
                WITH RECURSIVE ancestors AS (
                    SELECT ir.parent_id, ARRAY[ir.child_id] AS visited
                    FROM item_relations ir
                    WHERE ir.child_id = @id
                    UNION ALL
                    SELECT ir.parent_id, a.visited || ir.child_id
                    FROM item_relations ir
                    JOIN ancestors a ON ir.child_id = a.parent_id
                    WHERE NOT (ir.child_id = ANY(a.visited))
                )
                SELECT DISTINCT i.id, i.item_number, i.item_number_prefix, i.file_name,
                       i.item_type, i.project_id, i.revision_number, p.name AS project_name,
                       i.item_number_digits, i.item_number_with_name, i.status
                FROM ancestors a
                JOIN items i ON i.id = a.parent_id
                LEFT JOIN projects p ON p.id = i.project_id
                ORDER BY i.file_name;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);

            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new
                {
                    id = reader.GetGuid(0),
                    itemNumber = reader.IsDBNull(1) ? (int?)null : reader.GetInt32(1),
                    itemNumberPrefix = reader.IsDBNull(2) ? null : reader.GetString(2),
                    itemNumberLabel = ItemNumbering.Label(
                        reader.IsDBNull(1) ? null : reader.GetInt32(1),
                        reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.IsDBNull(8) ? null : reader.GetInt32(8)),
                    recordName = ItemNumbering.RecordName(
                        reader.IsDBNull(1) ? null : reader.GetInt32(1),
                        reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        reader.IsDBNull(9) ? null : reader.GetBoolean(9),
                        reader.GetString(3)),
                    fileName = reader.GetString(3),
                    itemType = reader.GetString(4),
                    projectId = reader.IsDBNull(5) ? (Guid?)null : reader.GetGuid(5),
                    revisionNumber = reader.IsDBNull(6) ? (int?)null : reader.GetInt32(6),
                    revisionLabel = reader.IsDBNull(6) ? null : RevisionLabeling.Label(reader.GetInt32(6)),
                    projectName = reader.IsDBNull(7) ? null : reader.GetString(7),
                    status = reader.IsDBNull(10) ? null : reader.GetString(10),
                });
            }

            return Results.Ok(result);
        });

        // GET /api/items/{id}/bom/aggregated-csv — ten sam zagłębiony BOM co /bom/csv, ale
        // zsumowany po elemencie: ten sam komponent użyty w kilku miejscach struktury (różne
        // złożenia, różne poziomy) daje JEDEN wiersz z łączną ilością. Ilość jest "rozwinięta"
        // przez cały łańcuch (extended_quantity = iloczyn quantity na ścieżce od @id) — np.
        // złożenie użyte 2x, a w nim część 3x, liczy się jako 6 sztuk tej części łącznie.
        app.MapGet("/api/items/{id:guid}/bom/aggregated-csv", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemExistsAsync(conn, id))
                return Results.NotFound();

            var (fileName, bytes) = await AggregatedBomCsvAsync(conn, id, prices: true);
            return Results.File(bytes, "text/csv; charset=utf-8", fileName);
        });
    }

    // The full nested BOM as CSV (GET /bom/csv), also packed into the documentation ZIP -- there
    // without the prices, because that archive is what a supplier is sent.
    internal static async Task<(string FileName, byte[] Bytes)> BomCsvAsync(NpgsqlConnection conn, Guid id, bool prices)
    {
        var rows = await FetchBomRowsAsync(conn, id);

        var (languageId, language) = await DocumentationLanguageAsync(conn, id);
        var csv = new StringBuilder();
        var hidden = await HiddenColumnsAsync(conn);
        if (!prices)
            hidden.Add("price");
        var labels = await DocumentLabels.ResolveAsync(conn, languageId);
        csv.Append(CsvHeaderLine(labels, aggregated: false, hidden));
        foreach (var row in rows)
        {
            var props = JsonDocument.Parse(row.PropertiesJson).RootElement;
            var name = row.ItemNumber is not null
                ? ItemNumbering.RecordName(row.ItemNumber, row.ItemNumberPrefix,
                    row.ItemNumberDigits, row.ItemNumberWithName, row.FileName)
                : row.FileName;
            csv.Append(string.Join(';', new[]
            {
                CsvField(string.Join('.', row.Path)),
                CsvField(name),
                CsvField(CsvNumber(row.Quantity, language)),
            }.Concat(OptionalFields(props, row.Status, labels, languageId, language, hidden))));
            csv.Append("\r\n");
        }

        var itemLabel = await GetItemLabel(conn, id);
        var fileName = $"BOM_{itemLabel}.csv".Replace("\"", "");
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return (fileName, bytes);
    }

    // The aggregated BOM as CSV (GET /bom/aggregated-csv), also packed into the documentation ZIP.
    internal static async Task<(string FileName, byte[] Bytes)> AggregatedBomCsvAsync(NpgsqlConnection conn, Guid id, bool prices)
    {
        var rows = await FetchBomRowsAsync(conn, id);
        var aggregated = rows
            .GroupBy(r => r.ChildId)
            .Select(g => new
            {
                g.First().ItemNumber,
                g.First().ItemNumberPrefix,
                g.First().ItemNumberDigits,
                g.First().ItemNumberWithName,
                g.First().FileName,
                g.First().PropertiesJson,
                g.First().Status,
                TotalQuantity = g.Sum(r => r.ExtendedQuantity)
            })
            .OrderBy(a => a.ItemNumber ?? int.MaxValue);

        var (languageId, language) = await DocumentationLanguageAsync(conn, id);
        var csv = new StringBuilder();
        var hidden = await HiddenColumnsAsync(conn);
        if (!prices)
            hidden.Add("price");
        var labels = await DocumentLabels.ResolveAsync(conn, languageId);
        csv.Append(CsvHeaderLine(labels, aggregated: true, hidden));
        foreach (var row in aggregated)
        {
            var props = JsonDocument.Parse(row.PropertiesJson).RootElement;
            var name = row.ItemNumber is not null
                ? ItemNumbering.RecordName(row.ItemNumber, row.ItemNumberPrefix,
                    row.ItemNumberDigits, row.ItemNumberWithName, row.FileName)
                : row.FileName;
            csv.Append(string.Join(';', new[]
            {
                CsvField(name),
                CsvField(CsvNumber(row.TotalQuantity, language)),
            }.Concat(OptionalFields(props, row.Status, labels, languageId, language, hidden))));
            csv.Append("\r\n");
        }

        var itemLabel = await GetItemLabel(conn, id);
        var fileName = $"BOM_zsumowany_{itemLabel}.csv".Replace("\"", "");
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return (fileName, bytes);
    }

    // Odczyt BOM-u (te trzy endpointy) jest świadomie otwarty dla KAŻDEGO zalogowanego
    // użytkownika (zob. GET /api/items) — bez sprawdzenia dostępu do projektu, stąd
    // tylko zwykłe sprawdzenie istnienia elementu, bez pobierania jego project_id.
    private static async Task<bool> ItemExistsAsync(NpgsqlConnection conn, Guid id)
    {
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM items WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync() is not null;
    }

    private static async Task<string> GetItemLabel(NpgsqlConnection conn, Guid id)
    {
        await using var cmd = new NpgsqlCommand("SELECT item_number, item_number_prefix, file_name, item_number_digits, item_number_with_name FROM items WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return "BOM";
        var fileName = reader.GetString(2);
        if (reader.IsDBNull(0))
            return fileName;
        var prefix = reader.IsDBNull(1) ? "" : reader.GetString(1);
        var number = reader.GetInt32(0);
        var digits = reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3);
        var withName = reader.IsDBNull(4) ? (bool?)null : reader.GetBoolean(4);
        return ItemNumbering.RecordName(number, prefix, digits, withName, fileName);
    }

    // Obróbki elementu wykonywanego (properties.processes) w jednej komórce, po przecinku:
    // "Hartowanie (50 HRC), Malowanie". Opis idzie w nawiasie, bo ta sama nazwa bywa kilka
    // razy z różną specyfikacją. Wpis to {id, name, description}; zwykły napis (zapis sprzed
    // wprowadzenia wariantów) też jest przyjmowany. Kolumna stoi na końcu, żeby nie przesuwać
    // kolumn, na których ktoś mógł już oprzeć swój arkusz.
    // Język eksportu CSV: główny język projektu elementu, od którego liczony jest BOM; element
    // bez projektu -- domyślny język dokumentacji. Id wybiera wersję językową obróbek, a skrót
    // -- nagłówki kolumn.
    private static async Task<(int? Id, string? Code)> DocumentationLanguageAsync(NpgsqlConnection conn, Guid id)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT l.id, l.code
            FROM items i
            LEFT JOIN projects p ON p.id = i.project_id
            JOIN project_languages l ON l.id = COALESCE(p.main_language_id, default_project_language_id())
            WHERE i.id = @id;
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetInt32(0), reader.GetString(1)) : (null, null);
    }

    // Nagłówki kolumn CSV w języku projektu, z podpisów w dokumentach (Ustawienia -> Język,
    // zob. DocumentLabels). Kolejność i liczba kolumn są te same w każdym języku.
    private static string CsvHeaderLine(Dictionary<string, string> l, bool aggregated, HashSet<string> hidden)
    {
        // Pełny BOM: L.p., Nazwa, Ilość, ...; zsumowany: Nazwa, Ilość łącznie, ... (bez L.p.).
        string[] first = aggregated ? [l["csv.name"], l["csv.totalQuantity"]] : [l["csv.no"], l["csv.name"], l["csv.quantity"]];
        var rest = OptionalColumns.Where(c => !hidden.Contains(c.Key))
            .SelectMany(c => c.Key == "price" ? PriceLabels.Select(p => l[p]) : [l[c.Label]]);
        return string.Join(";", first.Concat(rest).Select(CsvField)) + "\r\n";
    }

    // The columns Settings -> BOM can switch off (migration 093), in their CSV order, with the
    // document label of each heading. The rest -- position, name, quantity -- are always there.
    internal static readonly (string Key, string Label)[] OptionalColumns =
    [
        ("material", "csv.material"),
        ("norm", "csv.standard"),
        ("manufacturer", "csv.manufacturer"),
        ("productType", "csv.productType"),
        ("productSubtype", "csv.productSubtype"),
        ("orderNumber", "csv.orderNumber1"),
        ("orderNumber2", "csv.orderNumber2"),
        ("processes", "csv.processes"),
        ("price", "csv.price"),
        // Last, so that the columns before it keep their place. The BOM shows the current state, and a file
        // that is passed on has to say itself that a part is cancelled or not released.
        ("status", "csv.status"),
    ];

    private static readonly Dictionary<string, string> StatusLabels = new()
    {
        ["w_pracy"] = "csv.statusInProgress",
        ["sprawdzany"] = "csv.statusInReview",
        ["wydany"] = "csv.statusReleased",
        ["anulowana"] = "csv.statusCancelled",
    };

    // One switch for the three columns that only make sense together.
    private static readonly string[] PriceLabels = ["csv.price", "csv.currency", "csv.priceType"];

    private static async Task<object> BomSettingsAsync(NpgsqlConnection conn)
    {
        var hidden = await HiddenColumnsAsync(conn);
        return new { columns = OptionalColumns.Select(c => new { key = c.Key, visible = !hidden.Contains(c.Key) }) };
    }

    internal static async Task<HashSet<string>> HiddenColumnsAsync(NpgsqlConnection conn)
    {
        await using var cmd = new NpgsqlCommand("SELECT bom_hidden_columns FROM system_state WHERE id = true;", conn);
        return await cmd.ExecuteScalarAsync() is string[] hidden ? hidden.ToHashSet() : [];
    }

    private static IEnumerable<string> OptionalFields(
        JsonElement props, string? status, Dictionary<string, string> labels, int? languageId, string? language, HashSet<string> hidden) =>
        OptionalColumns.Where(c => !hidden.Contains(c.Key))
            .SelectMany(c => c.Key switch
            {
                "processes" => [ProcessesOrEmpty(props, languageId)],
                "price" => PriceFields(props, language),
                "status" => [status is not null && StatusLabels.TryGetValue(status, out var label) ? labels[label] : ""],
                _ => new[] { PropertyOrEmpty(props, c.Key) },
            }).Select(CsvField);

    // Every number in the file, quantity and price alike: the decimal comma wherever the language of the
    // file writes one. Excel in such a language takes "2.50" for a date.
    private static string CsvNumber(decimal value, string? language)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        return language?.ToUpperInvariant() is "PL" or "DE" or "FR" ? text.Replace('.', ',') : text;
    }

    private static string[] PriceFields(JsonElement props, string? language)
    {
        if (BomCost.Price(props) is not { } price)
            return ["", "", ""];
        return
        [
            CsvNumber(price, language),
            PropertyOrEmpty(props, "currency") is { Length: > 0 } currency ? currency : "PLN",
            PropertyOrEmpty(props, "priceType"),
        ];
    }

    // Nazwa i opis obróbki: z kopii tłumaczeń zapisanej w elemencie (texts), w podanym języku;
    // bez tłumaczenia na ten język albo przy starszym wpisie bez kopii -- name/description.
    private static string ProcessesOrEmpty(JsonElement properties, int? languageId)
    {
        if (!properties.TryGetProperty("processes", out var value) || value.ValueKind != JsonValueKind.Array)
            return "";
        var labels = new List<string>();
        foreach (var entry in value.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.String)
                labels.Add(entry.GetString() ?? "");
            else if (entry.ValueKind == JsonValueKind.Object)
            {
                var source = entry;
                if (languageId is not null && entry.TryGetProperty("texts", out var texts) && texts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var text in texts.EnumerateArray())
                    {
                        if (text.ValueKind == JsonValueKind.Object
                            && text.TryGetProperty("languageId", out var lang) && lang.ValueKind == JsonValueKind.Number
                            && lang.GetInt32() == languageId)
                        {
                            source = text;
                            break;
                        }
                    }
                }
                var name = PropertyOrEmpty(source, "name");
                var description = PropertyOrEmpty(source, "description");
                labels.Add(string.IsNullOrWhiteSpace(description) ? name : $"{name} ({description.ReplaceLineEndings(" ")})");
            }
        }
        return string.Join(", ", labels.Where(l => l.Length > 0));
    }

    private static string PropertyOrEmpty(JsonElement properties, string key) =>
        properties.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    // Właściwości (material/manufacturer/orderNumber/...) to wolny tekst wpisywany przez
    // dowolnego użytkownika projektu -- wartość zaczynająca się od =/+/-/@ jest w Excelu/
    // Sheets interpretowana jako formuła (CSV/formula injection). Wiodący apostrof
    // wymusza traktowanie komórki jako tekstu bez zmiany widocznej wartości.
    private static string CsvField(string value)
    {
        if (value.Length > 0 && (value[0] == '=' || value[0] == '+' || value[0] == '-' || value[0] == '@' || value[0] == '\t'))
            value = "'" + value;
        if (value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    // Rekurencyjnie schodzi w głąb item_relations od @id, zwracając WSZYSTKIE zagłębione
    // wpisy (depth 1 = bezpośrednie dzieci, depth 2 = wnuki, ...) posortowane po ścieżce
    // L.p. (path) — czyli w kolejności depth-first zgodnej z numeracją "2.1". "visited"
    // to zabezpieczenie przed nieskończoną rekurencją, gdyby mimo cycle-checku przy
    // POST /children powstał kiedyś cykl inną drogą (np. bezpośrednio w bazie).
    //
    // LATERAL ... OFFSET 0 makes PostgreSQL look each row up by its key. It cannot tell how large a
    // recursive result will be, expects far too much, and with a plain JOIN reads the whole of both
    // tables: a BOM of one part took as long as one of a thousand in a database of 100,000 items.
    private static async Task<List<BomRow>> FetchBomRowsAsync(NpgsqlConnection conn, Guid id)
    {
        const string sql = """
            WITH RECURSIVE bom AS (
                SELECT ir.child_id, ir.quantity, ir.quantity AS extended_quantity, 1 AS depth,
                       ARRAY[ir.position] AS path, ARRAY[ir.parent_id] AS visited
                FROM item_relations ir
                WHERE ir.parent_id = @id
                UNION ALL
                SELECT ir.child_id, ir.quantity, b.extended_quantity * ir.quantity, b.depth + 1,
                       b.path || ir.position, b.visited || ir.parent_id
                FROM bom b
                CROSS JOIN LATERAL (SELECT * FROM item_relations WHERE parent_id = b.child_id OFFSET 0) ir
                WHERE NOT (ir.parent_id = ANY(b.visited))
            )
            SELECT b.child_id, b.quantity, b.extended_quantity, b.depth, b.path,
                   i.item_number, i.item_number_prefix, i.file_name, i.revision_number, i.properties,
                   i.item_number_digits, i.item_number_with_name, i.item_type, i.status
            FROM bom b
            CROSS JOIN LATERAL (SELECT * FROM items WHERE id = b.child_id OFFSET 0) i
            ORDER BY b.path;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);

        var rows = new List<BomRow>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new BomRow(
                ChildId: reader.GetGuid(0),
                Quantity: reader.GetDecimal(1),
                ExtendedQuantity: reader.GetDecimal(2),
                Depth: reader.GetInt32(3),
                Path: reader.GetFieldValue<int[]>(4),
                ItemNumber: reader.IsDBNull(5) ? null : reader.GetInt32(5),
                ItemNumberPrefix: reader.IsDBNull(6) ? null : reader.GetString(6),
                FileName: reader.GetString(7),
                RevisionNumber: reader.IsDBNull(8) ? null : reader.GetInt32(8),
                PropertiesJson: reader.GetFieldValue<string>(9),
                ItemNumberDigits: reader.IsDBNull(10) ? null : reader.GetInt32(10),
                ItemNumberWithName: reader.IsDBNull(11) ? null : reader.GetBoolean(11),
                ItemType: reader.GetString(12),
                Status: reader.IsDBNull(13) ? null : reader.GetString(13)));
        }
        return rows;
    }

    private record BomRow(
        Guid ChildId, decimal Quantity, decimal ExtendedQuantity, int Depth, int[] Path,
        int? ItemNumber, string? ItemNumberPrefix, string FileName, int? RevisionNumber, string PropertiesJson,
        int? ItemNumberDigits, bool? ItemNumberWithName, string ItemType, string? Status);
}

record BomSettingsRequest(string[]? Hidden);
