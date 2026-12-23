using System.Text.Json;
using Npgsql;

// Podpowiedzi nazw przy tworzeniu Części/Złożenia: nazwy istniejących elementów w danym języku
// dokumentacji razem z ich tłumaczeniami na inne języki — wybór podpowiedzi przenosi te
// tłumaczenia do nowego elementu (properties.nameTexts), żeby "Kostka" nie była tłumaczona
// od nowa przy każdym kolejnym elemencie.
//
// Nazwa elementu (file_name) jest w głównym języku jego projektu (bez projektu — w domyślnym),
// a properties.nameTexts trzyma tłumaczenia na pozostałe. Odczyt otwarty dla każdego
// zalogowanego, tak jak "Cała baza" (GET /api/items).
static class ItemNameEndpoints
{
    private const int MaxSuggestions = 50;

    public static void MapItemNameEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/items/{id}/name-texts/others -> { count, names: [...] }
        // POST /api/items/{id}/name-texts/others -> { updated }
        // Other items of the same project and kind with exactly the same name, which lack at least
        // one of this item's name translations: the name dialog offers to give them the same, so
        // translating one "Płyta" translates its fifteen namesakes too. Only what they lack is
        // added -- a translation of their own is kept -- and only to items that could be edited
        // by hand now: in progress and not locked by another owner. Each gets a history entry.
        app.MapGet("/api/items/{id:guid}/name-texts/others", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            var found = await NamesakesAsync(conn, ctx, id);
            if (found.Refusal is { } refused) return refused;
            return Results.Ok(new { count = found.Targets.Count });
        });

        app.MapPost("/api/items/{id:guid}/name-texts/others", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            var found = await NamesakesAsync(conn, ctx, id);
            if (found.Refusal is { } refused) return refused;
            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var tx = await conn.BeginTransactionAsync();
            // Held first, and only then read again: a translation someone has just saved on one of
            // them is not lacking any more, and must not be written over.
            await StructureEndpoints.LockStructureAsync(conn, tx);
            foreach (var target in found.Targets)
                await ItemEndpoints.LockItemAsync(conn, tx, target.Item1);
            var held = found.Targets.Select(t => t.Item1).ToHashSet();
            var now = await NamesakesAsync(conn, ctx, id);
            if (now.Refusal is { } refusedNow) return refusedNow;
            var updated = 0;
            foreach (var (targetId, oldTexts, newTexts) in now.Targets.Where(t => held.Contains(t.Item1)))
            {
                updated++;
                await using (var history = new NpgsqlCommand("""
                    INSERT INTO item_change_history (item_id, change, prop_key, old_value, new_value, user_id)
                    VALUES (@id, 'property_set', 'nameTexts', @old, @new, @user);
                    """, conn, tx))
                {
                    history.Parameters.AddWithValue("id", targetId);
                    history.Parameters.AddWithValue("old", (object?)oldTexts ?? DBNull.Value);
                    history.Parameters.AddWithValue("new", newTexts);
                    history.Parameters.AddWithValue("user", user.Id);
                    await history.ExecuteNonQueryAsync();
                }
                await using var update = new NpgsqlCommand(
                    "UPDATE items SET properties = jsonb_set(properties, '{nameTexts}', @texts::jsonb) WHERE id = @id;", conn, tx);
                update.Parameters.AddWithValue("id", targetId);
                update.Parameters.AddWithValue("texts", newTexts);
                await update.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
            return Results.Ok(new { updated });
        });

        // PATCH /api/items/{id}/name-texts
        //   body: { forName, changes: [{ languageId, name, was }] }
        // Changes single translations of the name. Two people translating one item, each into
        // another language, both keep theirs; sending the whole list (PATCH .../properties) put
        // back what the other had just changed. "was" is what the window showed when it was opened:
        // when the translation -- or the name it translates -- is another one by now, nothing is
        // saved and 409 says how it stands.
        app.MapPatch("/api/items/{id:guid}/name-texts", async (Guid id, NameTextsRequest body, HttpContext ctx) =>
        {
            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();
            if (body.Changes is null || body.Changes.Contains(null!) || body.Changes.Select(c => c.LanguageId).Distinct().Count() != body.Changes.Count)
                return Results.BadRequest("'changes' must be a list with each language at most once.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, id, user.Id, PropertyEndpoints.NotInProgress)).Refused is { } refused)
                return refused;

            string itemName;
            string? before;
            await using (var cmd = new NpgsqlCommand("SELECT file_name, properties -> 'nameTexts' FROM items WHERE id = @id;", conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using var reader = await cmd.ExecuteReaderAsync();
                await reader.ReadAsync();
                itemName = reader.GetString(0);
                before = reader.IsDBNull(1) ? null : reader.GetString(1);
            }
            var texts = ReadTexts(before);
            string? Now(int languageId) => texts.GetValueOrDefault(languageId);
            static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

            var changes = body.Changes.Select(c => c with { Name = Blank(c.Name), Was = Blank(c.Was) }).ToList();
            var conflicts = changes.Where(c => Now(c.LanguageId) != c.Was && Now(c.LanguageId) != c.Name)
                .Select(c => new { c.LanguageId, name = Now(c.LanguageId) }).ToList();
            if (conflicts.Count > 0 || (body.ForName is not null && body.ForName != itemName))
                return Results.Conflict(new { name = itemName, conflicts });

            foreach (var change in changes)
                if (change.Name is null)
                    texts.Remove(change.LanguageId);
                else
                    texts[change.LanguageId] = change.Name;
            var after = JsonSerializer.Serialize(texts.OrderBy(kv => kv.Key).Select(kv => new { languageId = kv.Key, name = kv.Value }));

            await using (var cmd = new NpgsqlCommand("""
                WITH old AS (SELECT properties -> 'nameTexts' AS value FROM items WHERE id = @id),
                logged AS (
                    INSERT INTO item_change_history (item_id, change, prop_key, old_value, new_value, user_id)
                    SELECT @id, 'property_set', 'nameTexts', old.value #>> '{}', @texts::jsonb #>> '{}', @user FROM old
                    WHERE COALESCE(old.value, '[]') IS DISTINCT FROM @texts::jsonb
                )
                UPDATE items SET properties = jsonb_set(COALESCE(properties, '{}'), '{nameTexts}', @texts::jsonb)
                WHERE id = @id AND COALESCE(properties -> 'nameTexts', '[]') IS DISTINCT FROM @texts::jsonb;
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("texts", after);
                cmd.Parameters.AddWithValue("user", user.Id);
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
            return Results.Ok();
        });

        // GET /api/item-names?languageId=2&itemType=part&search=kost
        // -> [{ name, texts: [{ languageId, name }] }], alfabetycznie, bez powtórzeń nazwy,
        // najwyżej MaxSuggestions pozycji. search zawęża już w bazie do elementów, które mają
        // ten tekst w nazwie albo w tłumaczeniach -- okno pyta w trakcie pisania, więc nie ma
        // powodu wozić nazw wszystkich elementów przy każdym jego otwarciu.
        app.MapGet("/api/item-names", async (int languageId, string itemType, string? search) =>
        {
            var needle = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
            if (itemType is not ("part" or "assembly"))
                return Results.BadRequest("itemType must be 'part' or 'assembly'.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                SELECT i.file_name, i.properties -> 'nameTexts',
                       COALESCE(p.main_language_id, default_project_language_id())
                FROM items i LEFT JOIN projects p ON p.id = i.project_id
                WHERE i.item_type = @itemType
                  AND (@search::text IS NULL
                       OR position(fold_case(@search) in fold_case(i.file_name)) > 0
                       OR position(fold_case(@search) in fold_case(COALESCE(i.properties ->> 'nameTexts', ''))) > 0);
                """, conn);
            cmd.Parameters.AddWithValue("itemType", itemType);
            cmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)needle ?? DBNull.Value });

            // Ta sama nazwa bywa w wielu elementach — zostaje wpis z największą liczbą tłumaczeń.
            var byName = new Dictionary<string, (string Name, Dictionary<int, string> Texts)>(StringComparer.CurrentCultureIgnoreCase);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var all = new Dictionary<int, string>();
                if (!reader.IsDBNull(2))
                    all[reader.GetInt32(2)] = reader.GetString(0);
                if (!reader.IsDBNull(1))
                {
                    using var doc = JsonDocument.Parse(reader.GetString(1));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in doc.RootElement.EnumerateArray())
                        {
                            if (t.ValueKind == JsonValueKind.Object
                                && t.TryGetProperty("languageId", out var lang) && lang.ValueKind == JsonValueKind.Number
                                && t.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                                && !string.IsNullOrWhiteSpace(n.GetString()))
                                all.TryAdd(lang.GetInt32(), n.GetString()!.Trim());
                        }
                    }
                }

                if (!all.TryGetValue(languageId, out var name) || string.IsNullOrWhiteSpace(name))
                    continue;
                // Baza dopasowała element po którejkolwiek z jego nazw; podpowiada się tylko ta
                // w żądanym języku, więc i ona musi zawierać szukany tekst.
                if (needle is not null && !name.Contains(needle, StringComparison.CurrentCultureIgnoreCase))
                    continue;
                var texts = all.Where(kv => kv.Key != languageId).ToDictionary(kv => kv.Key, kv => kv.Value);
                if (!byName.TryGetValue(name, out var existing) || texts.Count > existing.Texts.Count)
                    byName[name] = (name, texts);
            }

            var result = byName.Values
                .OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
                .Take(MaxSuggestions)
                .Select(v => new
                {
                    name = v.Name,
                    texts = v.Texts.Select(kv => new { languageId = kv.Key, name = kv.Value }),
                });
            return Results.Ok(result);
        });
    }

    private sealed record Namesakes(IResult? Refusal, List<(Guid Id, string? OldTexts, string NewTexts)> Targets);

    private static Dictionary<int, string> ReadTexts(string? json)
    {
        var texts = new Dictionary<int, string>();
        if (string.IsNullOrEmpty(json)) return texts;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return texts;
        foreach (var t in doc.RootElement.EnumerateArray())
            if (t.TryGetProperty("languageId", out var l) && l.TryGetInt32(out var lid)
                && t.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } name)
                texts[lid] = name;
        return texts;
    }

    // The namesakes of an item that lack some of its translations, with their translations
    // before and after adding the missing ones.
    private static async Task<Namesakes> NamesakesAsync(NpgsqlConnection conn, HttpContext ctx, Guid id)
    {
        Guid? projectId;
        string? sourceJson;
        await using (var cmd = new NpgsqlCommand(
            "SELECT project_id, properties -> 'nameTexts' FROM items WHERE id = @id AND item_type IN ('part', 'assembly');", conn))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return new(Results.NotFound(), []);
            projectId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
            sourceJson = reader.IsDBNull(1) ? null : reader.GetString(1);
        }
        if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, projectId))
            return new(ItemEndpoints.ProjectAccessForbidden(), []);
        var source = ReadTexts(sourceJson);
        var targets = new List<(Guid, string?, string)>();
        if (source.Count == 0) return new(null, targets);

        var me = ((CurrentUser)ctx.Items["CurrentUser"]!).Id;
        await using (var cmd = new NpgsqlCommand("""
            SELECT i.id, i.properties -> 'nameTexts'
            FROM items i JOIN items s ON s.id = @id
            WHERE i.id <> s.id
              AND i.project_id IS NOT DISTINCT FROM s.project_id
              AND i.item_type = s.item_type
              AND i.file_name = s.file_name
              AND i.status = 'w_pracy'
              AND NOT (i.owner_locked AND i.owner_id IS DISTINCT FROM @me);
            """, conn))
        {
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("me", me);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var oldJson = reader.IsDBNull(1) ? null : reader.GetString(1);
                var texts = ReadTexts(oldJson);
                var missing = source.Where(kv => !texts.ContainsKey(kv.Key)).ToList();
                if (missing.Count == 0) continue;
                foreach (var (lang, name) in missing) texts[lang] = name;
                var merged = JsonSerializer.Serialize(texts.OrderBy(kv => kv.Key).Select(kv => new { languageId = kv.Key, name = kv.Value }));
                targets.Add((reader.GetGuid(0), oldJson, merged));
            }
        }
        return new(null, targets);
    }

    // Whether saving `list` as the item's translations would change or remove one it has.
    internal static async Task<bool> WouldLoseTextsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, JsonElement list)
    {
        await using var cmd = new NpgsqlCommand("SELECT properties -> 'nameTexts' FROM items WHERE id = @id;", conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        var now = ReadTexts(await cmd.ExecuteScalarAsync() as string);
        var sent = ReadTexts(list.ValueKind == JsonValueKind.Array ? list.GetRawText() : null);
        return now.Any(text => sent.GetValueOrDefault(text.Key) != text.Value);
    }
}

record NameTextChange(int LanguageId, string? Name, string? Was);
record NameTextsRequest(string? ForName, List<NameTextChange>? Changes);
