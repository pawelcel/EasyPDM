using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

static class PropertyEndpoints
{
    // Właściwości Ceny (cena/waluta/brutto-netto/data wprowadzenia ceny) można zmieniać
    // w dowolnym statusie — wszystko inne tylko w statusie 'w_pracy'.
    private static readonly HashSet<string> AlwaysEditableKeys = new()
    {
        "price", "currency", "priceType", "priceDate"
    };

    // Changing any of these counts as entering the price: the panel shows "Price entered on
    // <date> by <name>", and the name is stamped here from the session -- never taken from the
    // request, or anyone could sign a price with someone else's name.
    private static readonly string[] PriceKeys = { "price", "currency", "priceType" };
    internal const string PriceByKey = "priceBy";

    public static void MapPropertyEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/items/same-order-number?number=...&manufacturer=...&except={id} -> [{ id, label }]
        // Items that already have this order number (either of the two) from the same manufacturer;
        // spaces, hyphens and case do not matter. For the note under the field -- nothing is refused.
        app.MapGet("/api/items/same-order-number", async (string? number, string? manufacturer, Guid? except) =>
        {
            if (string.IsNullOrWhiteSpace(number))
                return Results.Ok(Array.Empty<object>());
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                SELECT id, item_number, item_number_prefix, item_number_digits, file_name FROM items
                WHERE item_type IN ('part', 'assembly') AND id IS DISTINCT FROM @except
                  AND lower(regexp_replace(@number, '[\s-]', '', 'g')) IN (
                      lower(regexp_replace(properties ->> 'orderNumber', '[\s-]', '', 'g')),
                      lower(regexp_replace(properties ->> 'orderNumber2', '[\s-]', '', 'g')))
                  AND lower(btrim(COALESCE(properties ->> 'manufacturer', ''))) = lower(btrim(@manufacturer))
                ORDER BY item_number LIMIT 5;
                """, conn);
            cmd.Parameters.AddWithValue("number", number);
            cmd.Parameters.AddWithValue("manufacturer", manufacturer ?? "");
            cmd.Parameters.Add(new NpgsqlParameter("except", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)except ?? DBNull.Value });
            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                result.Add(new
                {
                    id = reader.GetGuid(0),
                    label = ItemNumbering.Label(reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetInt32(3)) ?? reader.GetString(4),
                });
            return Results.Ok(result);
        });

        // ============================================================
        // PATCH /api/items/{id}/properties   body: { "material": "Stal S235", "supplier": "..." }
        // "_was" beside them, { "material": "S185" }, is what the sender's page showed: when one of
        // these is another value by now, nothing is saved and 409 says who changed it. Without it, as
        // the CAD add-ons send them, the new values are saved whatever is there.
        // ============================================================
        app.MapPatch("/api/items/{id:guid}/properties", async (Guid id, JsonElement body, HttpContext ctx) =>
        {
            // Bez tego sprawdzenia np. body `5` albo `[1,2]` (poprawny JSON, ale nie obiekt)
            // rzucałoby niezłapany wyjątek niżej (EnumerateObject()/JSONB `||` na nie-obiekcie) —
            // 500 zamiast czytelnego 400.
            if (body.ValueKind != JsonValueKind.Object)
                return Results.BadRequest("The body must be a JSON object.");

            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            if (ItemPropertyShapes.Validate(body) is { } shapeError)
                return Results.BadRequest(shapeError);

            var props = JsonNode.Parse(body.GetRawText())!.AsObject();
            props.Remove(PriceByKey);
            props.Remove(WasKey, out var was);
            if (was is not null and not JsonObject)
                return Results.BadRequest("'_was' must be a JSON object.");

            var anyStatus = props.All(prop => AlwaysEditableKeys.Contains(prop.Key));
            if (!anyStatus && ItemEndpoints.IsLocked(info.Value.ItemType, info.Value.Status))
                return NotInProgress();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!ItemEndpoints.CanEditOwnerLocked(user.Id, info.Value.OwnerId, info.Value.OwnerLocked))
                return ItemEndpoints.OwnerLockedForbidden();

            // Rodzaj wyznacza prefiks numeru, a prefiks wchodzi w nazwę pliku: to makro CAD
            // buduje ją z numeru elementu i pod taką nazwą plik ląduje na dysku oraz w bazie.
            // Dlatego gdy element ma już plik w którymkolwiek z czterech wyróżnionych pól
            // (preview_role: cad, drawing, pdf, step), zmiana rodzaju jest ODRZUCANA -- nie
            // "przyjmowana ze starym prefiksem", bo rodzaj rozjechany z numerem jest gorszy
            // niż brak możliwości poprawki.
            //
            // Zwykłe załączniki (preview_role IS NULL -- atest, karta materiałowa, zdjęcie)
            // nie blokują niczego: zachowują własną nazwę nadaną przez wgrywającego, więc
            // numer elementu nigdzie w nich nie występuje.
            //
            // Dopóki wyróżnione pola są puste, pomyłka w rodzaju ("wykonywana" zamiast
            // "zakupowej") da się poprawić, a prefiks przelicza się razem z nią.
            string? newRodzaj = null;
            if ((info.Value.ItemType == "part" || info.Value.ItemType == "assembly")
                && body.TryGetProperty("rodzaj", out var rodzajValue)
                && rodzajValue.ValueKind == JsonValueKind.String)
            {
                newRodzaj = rodzajValue.GetString();
            }

            if (PriceKeys.Any(props.ContainsKey))
                props[PriceByKey] = await FullNameAsync(conn, user.Id);

            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, id, user.Id, NotInProgress, anyStatus)).Refused is { } refused)
                return refused;

            // Asked with the item held, as uploads hold it too: a file saved since the request came
            // in counts. Tylko RZECZYWISTA zmiana jest blokowana -- ponowne przysłanie tej samej wartości
            // (np. zapis całego formularza) nie ma powodu kończyć się błędem.
            if (newRodzaj is not null && newRodzaj != await GetCurrentRodzajAsync(conn, id)
                && await HasNamedFileAsync(conn, id))
            {
                return Results.BadRequest(
                    "The kind cannot be changed — the item already has a file in one of the dedicated slots " +
                    "(CAD, drawing, PDF, 3D model), and those file names contain its number, " +
                    "which depends on the kind.");
            }

            // The whole list of translations, as pages loaded before 26.12.23 send it, says nothing
            // about what its sender has seen. It may add, but not change or take away what is there:
            // that may be a colleague's change the sender does not know of.
            if (props.ContainsKey("nameTexts") && await ItemNameEndpoints.WouldLoseTextsAsync(conn, tx, id, body.GetProperty("nameTexts")))
                return Results.Conflict(
                    "The name translations were not saved: the list would change or remove ones that are already there. " +
                    "Reload the page and change them again (PATCH /api/items/{id}/name-texts).");

            if (was is not null && await ChangedMeanwhileAsync(conn, tx, id, props, was) is { } changed)
                return Results.Json(new { error = "changedMeanwhile", key = changed.Key, by = changed.By }, statusCode: StatusCodes.Status409Conflict);

            // Historia najpierw, póki stare wartości są jeszcze na miejscu: jeden wpis na klucz,
            // którego wartość naprawdę się zmienia (porównanie jsonb, więc 1.50 i 1.5 to to samo).
            // Makra CAD wysyłają masę i materiał przy każdym zapisie; niezmieniona wartość nie
            // może zapychać historii. priceBy to podpis ceny stawiany przez serwer, nie zmiana.
            const string historySql = """
                INSERT INTO item_change_history (item_id, change, prop_key, old_value, new_value, user_id)
                SELECT i.id, 'property_set', n.key, i.properties ->> n.key, n.value #>> '{}', @userId
                FROM items i, jsonb_each(@props::jsonb) n
                WHERE i.id = @id AND n.key <> @priceBy AND (i.properties -> n.key) IS DISTINCT FROM n.value;
                """;
            await using (var historyCmd = new NpgsqlCommand(historySql, conn, tx))
            {
                historyCmd.Parameters.AddWithValue("id", id);
                historyCmd.Parameters.AddWithValue("props", props.ToJsonString());
                historyCmd.Parameters.AddWithValue("priceBy", PriceByKey);
                historyCmd.Parameters.AddWithValue("userId", user.Id);
                await historyCmd.ExecuteNonQueryAsync();
            }

            const string sql = """
                UPDATE items SET properties = properties || @props::jsonb
                WHERE id = @id;
                """;
            await using (var cmd = new NpgsqlCommand(sql, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("props", props.ToJsonString());
                await cmd.ExecuteNonQueryAsync();
            }

            // Nieznany materiał z makra CAD zakłada się sam -- zob. MaterialCatalog, gdzie
            // leży powód i dlaczego to samo robi ścieżka tworzenia elementu.
            await MaterialCatalog.EnsureFromPropertiesAsync(body, conn, tx, user.Id);

            var prefixRecalculated = false;
            if (newRodzaj is not null)
            {
                // Rodzaj Złożenia ma własne mapowanie na klucz numeracji (zakupowe/klienta dzielą
                // prefiks z odpowiednim rodzajem Części) -- zob. ItemEndpoints.AssemblyPrefixKind.
                var prefixKind = info.Value.ItemType == "assembly"
                    ? ItemEndpoints.AssemblyPrefixKind(newRodzaj)
                    : newRodzaj;

                // Warunek NOT EXISTS zostaje mimo sprawdzenia wyżej: tamto chroni przed
                // świadomą zmianą, ten przed wyścigiem (plik wgrany między jednym a drugim).
                const string recalcSql = """
                    UPDATE items
                    SET item_number_prefix = (SELECT prefix FROM item_number_prefixes WHERE rodzaj = @rodzaj)
                    WHERE id = @id
                      AND NOT EXISTS (
                          SELECT 1 FROM item_attachments
                          WHERE item_id = @id AND preview_role IS NOT NULL
                      );
                    """;
                await using var recalcCmd = new NpgsqlCommand(recalcSql, conn, tx);
                recalcCmd.Parameters.AddWithValue("id", id);
                recalcCmd.Parameters.AddWithValue("rodzaj", (object?)prefixKind ?? DBNull.Value);
                prefixRecalculated = await recalcCmd.ExecuteNonQueryAsync() > 0;
            }

            await tx.CommitAsync();

            return Results.Ok(new { prefixRecalculated });
        });

        // ============================================================
        // DELETE /api/items/{id}/properties/{key}
        // ============================================================
        app.MapDelete("/api/items/{id:guid}/properties/{key}", async (Guid id, string key, HttpContext ctx) =>
        {
            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            if (ItemEndpoints.IsLocked(info.Value.ItemType, info.Value.Status) && !AlwaysEditableKeys.Contains(key))
                return NotInProgress();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!ItemEndpoints.CanEditOwnerLocked(user.Id, info.Value.OwnerId, info.Value.OwnerLocked))
                return ItemEndpoints.OwnerLockedForbidden();

            // Usunięcie i jego wpis w historii jednym zapytaniem; usunięcie klucza, którego nie
            // ma, nie dodaje wpisu.
            const string sql = """
                WITH old AS (SELECT id, properties -> @key AS value FROM items WHERE id = @id),
                removed AS (UPDATE items SET properties = properties - @key WHERE id = @id),
                logged AS (
                    INSERT INTO item_change_history (item_id, change, prop_key, old_value, user_id)
                    SELECT old.id, 'property_removed', @key, old.value #>> '{}', @userId FROM old
                    WHERE old.value IS NOT NULL
                )
                SELECT 1;
                """;
            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, id, user.Id, NotInProgress, AlwaysEditableKeys.Contains(key))).Refused is { } refused)
                return refused;
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("key", key);
            cmd.Parameters.AddWithValue("userId", user.Id);
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();

            return Results.Ok();
        });
    }

    internal static IResult NotInProgress() => Results.BadRequest(
        "Properties can only be changed while the item is In progress (except price, currency, gross/net).");

    private const string WasKey = "_was";

    // The first property that is neither what the sender saw nor what they want it to be, and who
    // changed it last. An empty value and none at all are the same to whoever looks at the form.
    private static async Task<(string Key, string? By)?> ChangedMeanwhileAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, JsonObject props, JsonNode was)
    {
        await using var cmd = new NpgsqlCommand($$"""
            SELECT w.key,
                   (SELECT {{UserNames.FullNameSql("u")}} FROM item_change_history h JOIN users u ON u.id = h.user_id
                    WHERE h.item_id = i.id AND h.prop_key = w.key ORDER BY h.at DESC LIMIT 1)
            FROM items i, jsonb_each(@was::jsonb) w
            WHERE i.id = @id AND @props::jsonb ? w.key
              AND COALESCE(NULLIF(i.properties -> w.key, 'null'), '""') <> COALESCE(NULLIF(w.value, 'null'), '""')
              AND COALESCE(NULLIF(i.properties -> w.key, 'null'), '""') <> COALESCE(NULLIF(@props::jsonb -> w.key, 'null'), '""')
            ORDER BY w.key LIMIT 1;
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("was", was.ToJsonString());
        cmd.Parameters.AddWithValue("props", props.ToJsonString());
        await using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)) : null;
    }

    // Rodzaj zapisany dziś na elemencie -- do porównania, czy PATCH faktycznie go zmienia.
    private static async Task<string?> GetCurrentRodzajAsync(NpgsqlConnection conn, Guid id)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT properties->>'rodzaj' FROM items WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync() as string;
    }

    // Czy element ma plik w którymś z czterech wyróżnionych pól -- czyli taki, którego nazwę
    // makro zbudowało z numeru elementu.
    internal static async Task<bool> HasNamedFileAsync(NpgsqlConnection conn, Guid id)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM item_attachments WHERE item_id = @id AND preview_role IS NOT NULL);",
            conn);
        cmd.Parameters.AddWithValue("id", id);
        return (bool)(await cmd.ExecuteScalarAsync())!;
    }

    internal static async Task<string?> FullNameAsync(NpgsqlConnection conn, Guid userId)
    {
        await using var cmd = new NpgsqlCommand(
            $"SELECT {UserNames.FullNameSql("u")} FROM users u WHERE u.id = @id;", conn);
        cmd.Parameters.AddWithValue("id", userId);
        return await cmd.ExecuteScalarAsync() as string;
    }
}
