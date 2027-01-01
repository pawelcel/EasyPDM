using System.Text.Json;
using Npgsql;

// RELACJE MIĘDZY ELEMENTAMI (BOM/złożenia — struktura projektu)
static class StructureEndpoints
{
    // Klucz blokady (pg_advisory_xact_lock) na czas dopinania elementu w strukturze — dowolna
    // stała, unikalna w obrębie aplikacji (MigrationRunner ma swoją).
    private const long StructureLockKey = 875_142_002;

    // Struktura (BOM) złożenia jest częścią tego, co się wydaje — tak jak nazwa i właściwości,
    // zmienia się tylko w statusie "W pracy". Wcześniej wydane złożenie dawało się przebudować
    // (dopisać komponent, zmienić ilość) bez nowej rewizji, więc wydana rewizja przestawała
    // odpowiadać temu, co poszło do produkcji. Dotyczy listy dzieci RODZICA: wydany element dalej
    // można dopiąć jako komponent do złożenia w pracy.
    internal static IResult StructureLocked() => Results.BadRequest(
        "The structure of this assembly can only be changed while it is In progress — set it back to In progress first.");

    // Taken by everything that adds structure links, so that two of them cannot each pass the loop
    // check before the other has written its link. Held until the transaction ends.
    internal static async Task LockStructureAsync(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key);", conn, tx);
        cmd.Parameters.AddWithValue("key", StructureLockKey);
        await cmd.ExecuteNonQueryAsync();
    }

    // Whether putting `child` under `parent` would close a loop: the parent is the child itself or
    // already somewhere below it.
    internal static async Task<bool> WouldCloseLoopAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid parent, Guid child)
    {
        await using var cmd = new NpgsqlCommand("""
            WITH RECURSIVE below AS (
                SELECT @child::uuid AS id
                UNION
                SELECT ir.child_id FROM item_relations ir JOIN below b ON ir.parent_id = b.id
            )
            SELECT 1 FROM below WHERE id = @parent;
            """, conn, tx);
        cmd.Parameters.AddWithValue("child", child);
        cmd.Parameters.AddWithValue("parent", parent);
        return await cmd.ExecuteScalarAsync() is not null;
    }

    public static void MapStructureEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/items/{id}/children — bezpośrednie dzieci (item_relations, depth=1) tego
        // elementu jako PEŁNE obiekty Item + quantity/position — dla widoków, które (w
        // odróżnieniu od widoku jednego projektu) nie mają załadowanego całego drzewka
        // relacji z góry, np. "Cała baza" (item-list.tsx), gdzie zaznaczony element może
        // być z dowolnego projektu. Odczyt elementu — świadomie otwarty dla KAŻDEGO
        // zalogowanego użytkownika (zob. GET /api/items), bez sprawdzenia dostępu do projektu.
        // GET /api/items/{id}/descendants — element i CAŁE jego poddrzewo, spłaszczone jednym
        // zapytaniem. Istnieje po to, żeby makro pobierania mogło pokazać listę plików ZANIM
        // zacznie ściągać: samo makro schodzi poziom po poziomie (DownloadChildrenRecursive)
        // i w momencie startu nie wie, ile tego będzie, więc pasek postępu kłamałby.
        //
        // Lekki rozmyślnie: tylko to, co potrzebne na etykietę pozycji na liście, bez
        // właściwości, załączników i reszty, którą zwraca /children. Deduplikacja przez UNION
        // odpowiada deduplikacji po "seen" w makrze, więc obie strony liczą tyle samo pozycji
        // nawet wtedy, gdy ta sama część wchodzi w kilka podzespołów.
        app.MapGet("/api/items/{id:guid}/descendants", async (Guid id, HttpContext ctx) =>
        {
            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            // depth pilnuje kolejności "rodzic przed dzieckiem" -- tej samej, w której makro
            // faktycznie pobiera, więc lista odhacza się z góry na dół, a nie na przeskok.
            const string sql = """
                WITH RECURSIVE tree AS (
                    SELECT i.id, i.file_name, i.item_type, i.item_number, i.item_number_prefix,
                           i.item_number_digits, i.item_number_with_name, 0 AS depth
                    FROM items i WHERE i.id = @id
                    UNION
                    SELECT i.id, i.file_name, i.item_type, i.item_number, i.item_number_prefix,
                           i.item_number_digits, i.item_number_with_name, t.depth + 1
                    FROM item_relations ir
                    JOIN tree t ON ir.parent_id = t.id
                    JOIN items i ON i.id = ir.child_id
                )
                SELECT DISTINCT ON (id) id, file_name, item_type, item_number, item_number_prefix,
                       item_number_digits, item_number_with_name, depth
                FROM tree ORDER BY id, depth;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);

            var rows = new List<(int Depth, string RecordName, object Row)>();
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var recordName = ItemNumbering.RecordName(
                        reader.IsDBNull(3) ? null : reader.GetInt32(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.IsDBNull(5) ? null : reader.GetInt32(5),
                        reader.IsDBNull(6) ? null : reader.GetBoolean(6),
                        reader.GetString(1));
                    rows.Add((reader.GetInt32(7), recordName, new
                    {
                        id = reader.GetGuid(0),
                        fileName = reader.GetString(1),
                        itemType = reader.GetString(2),
                        recordName,
                    }));
                }
            }

            // Sortowanie poza SQL-em, bo DISTINCT ON wymusza ORDER BY po kluczu deduplikacji.
            return Results.Ok(rows.OrderBy(r => r.Depth).ThenBy(r => r.RecordName, StringComparer.Ordinal)
                                  .Select(r => r.Row));
        });

        app.MapGet("/api/items/{id:guid}/children", async (Guid id, HttpContext ctx) =>
        {
            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            const string sql = """
                SELECT i.id, i.project_id, i.file_name, i.file_type, i.file_path, i.properties, i.modified_at,
                       i.item_type, i.item_number, i.item_number_prefix, i.show_in_tree, i.status, i.revision_number,
                       i.root_position, i.owner_id, i.owner_locked, u.display_name, ir.quantity, ir.position, i.item_number_digits,
                       EXISTS (SELECT 1 FROM item_attachments ia
                               WHERE ia.item_id = i.id AND ia.preview_role IS NOT NULL) AS kind_locked,
                       i.item_number_with_name, i.revision_in_file_name
                FROM item_relations ir
                JOIN items i ON i.id = ir.child_id
                LEFT JOIN users u ON u.id = i.owner_id
                WHERE ir.parent_id = @id
                ORDER BY ir.position;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);

            var rows = new List<(Dictionary<string, object?> Item, decimal Quantity, int Position)>();
            var childIds = new List<Guid>();
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var childId = reader.GetGuid(0);
                    childIds.Add(childId);
                    var itemDict = new Dictionary<string, object?>
                    {
                        ["id"] = childId,
                        ["projectId"] = reader.IsDBNull(1) ? null : reader.GetGuid(1),
                        ["fileName"] = reader.GetString(2),
                        ["fileType"] = reader.IsDBNull(3) ? null : reader.GetString(3),
                        ["filePath"] = reader.IsDBNull(4) ? null : reader.GetString(4),
                        ["properties"] = JsonDocument.Parse(reader.GetFieldValue<string>(5)).RootElement,
                        ["modifiedAt"] = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                        ["itemType"] = reader.GetString(7),
                        ["itemNumber"] = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        ["itemNumberPrefix"] = reader.IsDBNull(9) ? null : reader.GetString(9),
                        ["itemNumberLabel"] = ItemNumbering.Label(
                            reader.IsDBNull(8) ? null : reader.GetInt32(8),
                            reader.IsDBNull(9) ? null : reader.GetString(9),
                            reader.IsDBNull(19) ? null : reader.GetInt32(19)),
                        // Czy rodzaju elementu nie da się już zmienić: ma plik w którymś z czterech
                        // wyróżnionych pól, a te noszą jego numer w nazwie (zob. PropertyEndpoints).
                        ["kindLocked"] = reader.GetBoolean(20),
                        // Nazwy też nie, chyba że element powstał bez nazwy w nazwie rekordu.
                        ["nameLocked"] = reader.GetString(7) != "drawing" && reader.GetBoolean(20) && (reader.IsDBNull(21) || reader.GetBoolean(21)),
                        // Pełna nazwa rekordu z serwera: numer i -- zależnie od ustawienia zamrożonego
                        // na elemencie -- nazwa w nawiasie. Klienci jej nie składają (zob. ItemNumbering).
                        ["revisionInFileName"] = ItemNumbering.RevisionInFileName(reader),
                        ["recordName"] = ItemNumbering.RecordName(
                            reader.IsDBNull(8) ? null : reader.GetInt32(8),
                            reader.IsDBNull(9) ? null : reader.GetString(9),
                            reader.IsDBNull(19) ? null : reader.GetInt32(19),
                            reader.IsDBNull(21) ? null : reader.GetBoolean(21),
                            reader.GetString(2)),
                        ["showInTree"] = reader.GetBoolean(10),
                        ["status"] = reader.IsDBNull(11) ? null : reader.GetString(11),
                        ["revisionNumber"] = reader.IsDBNull(12) ? null : reader.GetInt32(12),
                        ["revisionLabel"] = reader.IsDBNull(12) ? null : RevisionLabeling.Label(reader.GetInt32(12)),
                        ["rootPosition"] = reader.GetInt32(13),
                        ["ownerId"] = reader.IsDBNull(14) ? null : reader.GetGuid(14),
                        ["ownerLocked"] = reader.GetBoolean(15),
                        ["ownerDisplayName"] = reader.IsDBNull(16) ? null : reader.GetString(16),
                        ["tags"] = new List<string>()
                    };
                    rows.Add((itemDict, reader.GetDecimal(17), reader.GetInt32(18)));
                }
            }

            if (childIds.Count > 0)
            {
                var tagsByItem = await ItemEndpoints.LoadTagsForItems(conn, childIds);
                foreach (var (itemDict, _, _) in rows)
                {
                    var childId = (Guid)itemDict["id"]!;
                    itemDict["tags"] = tagsByItem.TryGetValue(childId, out var t) ? t : new List<string>();
                }
            }

            var response = rows.Select(r => new { item = r.Item, quantity = r.Quantity, position = r.Position });
            return Results.Ok(response);
        });

        // GET /api/projects/{projectId}/relations — wszystkie relacje rodzic-dziecko
        // dla elementów należących do danego projektu (do zbudowania drzewka po stronie klienta),
        // ZAGŁĘBIONE rekurencyjnie -- nie tylko relacje, w których RODZIC formalnie należy do
        // tego projektu. Bez tego współdzielony komponent (Część/Złożenie dodane przez "Dodaj
        // istniejący element" mimo że jego project_id wskazuje na INNY projekt -- zob. komentarz
        // przy use-project-tree.ts, ten sam mechanizm co "Whole database") pokazywał się w
        // drzewku jako LIŚĆ: jego WŁASNE dzieci mają za rodzica JEGO, więc "i.project_id =
        // @projectId" (i tu, "i" to rodzic KAŻDEJ relacji) odrzucało te wiersze, mimo że
        // struktura w bazie była kompletna -- ten sam wzorzec rekurencji co
        // BomEndpoints.FetchBomRowsAsync (BOM pojedynczego elementu), tylko punktem startowym
        // jest tu CAŁY zestaw elementów tego projektu, nie jeden konkretny id.
        // Nieprzypisany zwykły użytkownik dostaje pustą listę (nie błąd) — z jego punktu widzenia
        // projekt po prostu nie ma żadnej struktury do pokazania, spójnie z tym, że w ogóle nie
        // widzi go na liście projektów (GET /api/projects).
        app.MapGet("/api/projects/{projectId:guid}/relations", async (Guid projectId, HttpContext ctx) =>
        {
            var user = (CurrentUser)ctx.Items["CurrentUser"]!;

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            const string sql = """
                WITH RECURSIVE reachable AS (
                    SELECT id AS item_id FROM items WHERE project_id = @projectId
                    UNION
                    SELECT ir.child_id FROM item_relations ir
                    JOIN reachable r ON ir.parent_id = r.item_id
                )
                SELECT ir.parent_id, ir.child_id, ir.quantity, ir.position
                FROM item_relations ir
                JOIN reachable r ON r.item_id = ir.parent_id
                WHERE @isAdmin OR EXISTS (
                    SELECT 1 FROM project_users pu WHERE pu.project_id = @projectId AND pu.user_id = @userId
                )
                ORDER BY ir.parent_id, ir.position;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("projectId", projectId);
            cmd.Parameters.AddWithValue("isAdmin", user.Role == "admin");
            cmd.Parameters.AddWithValue("userId", user.Id);

            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new
                {
                    parentId = reader.GetGuid(0),
                    childId = reader.GetGuid(1),
                    quantity = reader.GetDecimal(2),
                    position = reader.GetInt32(3)
                });
            }

            return Results.Ok(result);
        });

        // POST /api/items/{parentId}/children   body: { "childId": "...", "quantity": 1 }
        // Dodaje element jako podelement innego elementu (krawędź w strukturze złożenia).
        app.MapPost("/api/items/{parentId:guid}/children", async (Guid parentId, ChildRelationRequest body, HttpContext ctx) =>
        {
            if (parentId == body.ChildId)
                return Results.BadRequest("An item cannot be a child of itself.");

            if (body.Quantity is <= 0)
                return Results.BadRequest("The quantity must be greater than zero.");

            var parentInfo = await ItemEndpoints.GetItemTypeAndStatus(connectionString, parentId);
            if (parentInfo is null)
                return Results.NotFound("The parent item does not exist.");
            var childInfo = await ItemEndpoints.GetItemTypeAndStatus(connectionString, body.ChildId);
            if (childInfo is null)
                return Results.NotFound("The child item does not exist.");
            if (!ItemEndpoints.IsChildTypeAllowed(parentInfo.Value.ItemType, childInfo.Value.ItemType))
                return Results.BadRequest("Nothing can be added under this item in the structure.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, parentInfo.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            // Dostęp sprawdzany też do projektu DZIECKA, nie tylko rodzica — bez tego
            // użytkownik z dostępem tylko do projektu A mógłby dopisać do BOM-u element z
            // zupełnie innego, prywatnego projektu B, do którego nie ma żadnych uprawnień.
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, childInfo.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!ItemEndpoints.CanEditOwnerLocked(user.Id, parentInfo.Value.OwnerId, parentInfo.Value.OwnerLocked))
                return ItemEndpoints.OwnerLockedForbidden();
            if (ItemEndpoints.IsLocked(parentInfo.Value.ItemType, parentInfo.Value.Status))
                return StructureLocked();

            // Zapobiega cyklowi: odrzuć, jeśli parentId jest już potomkiem childId
            // (czyli dodanie tej krawędzi zamknęłoby pętlę w strukturze).
            // Sprawdzenie cyklu, dopięcie i przejęcie projektu w jednej transakcji, pod blokadą
            // wspólną dla wszystkich dopięć. Bez niej dwa równoległe żądania (A pod B i B pod A)
            // przechodziły sprawdzenie, zanim któreś zapisało krawędź, i razem tworzyły cykl,
            // na którym zapętlały się zapytania rekurencyjne po strukturze.
            await using var tx = await conn.BeginTransactionAsync();
            await LockStructureAsync(conn, tx);
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, parentId, user.Id, StructureLocked)).Refused is { } refused)
                return refused;
            if (await WouldCloseLoopAsync(conn, tx, parentId, body.ChildId))
                return Results.BadRequest("Cannot add — it would create a cycle in the structure.");

            // Nowa relacja trafia na koniec BOM-u rodzica (position = max + 1); przy aktualizacji
            // samej ilości (ON CONFLICT) pozycja zostaje bez zmian — nie miesza kolejności BOM-u.
            var before = await QuantityAsync(conn, tx, parentId, body.ChildId);
            const string sql = """
                INSERT INTO item_relations (parent_id, child_id, quantity, position)
                VALUES (
                    @parentId, @childId, @quantity,
                    COALESCE((SELECT MAX(position) FROM item_relations WHERE parent_id = @parentId), 0) + 1
                )
                ON CONFLICT (parent_id, child_id) DO UPDATE SET quantity = EXCLUDED.quantity;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("parentId", parentId);
            cmd.Parameters.AddWithValue("childId", body.ChildId);
            cmd.Parameters.AddWithValue("quantity", body.Quantity ?? 1);
            await cmd.ExecuteNonQueryAsync();
            await StructureHistory.LinkAsync(conn, tx, parentId, body.ChildId, before, body.Quantity ?? 1, user.Id);

            // Element bez projektu, podpięty pod element z projektem, wchodzi do tego projektu
            // razem ze swoimi podzespołami, które też projektu nie mają. Tak trafiają do
            // projektu komponenty złożenia wysłane z makra CAD: przeglądarka nie daje dla nich
            // wyboru projektu (ich miejsce wynika z drzewa CAD), a projekt wybiera się raz, dla
            // elementu głównego, który makro wysyła na końcu. Elementy, które już mają projekt,
            // zostają w swoim.
            //
            // show_in_tree = false: taki element nie był dotąd korzeniem żadnego projektu i ma
            // być widoczny w nowym jako pozycja złożenia, nie dodatkowo luzem w korzeniu.
            if (parentInfo.Value.ProjectId is Guid parentProjectId)
            {
                await AdoptSubtreeAsync(conn, tx, body.ChildId, parentProjectId, user.Id);
            }

            await tx.CommitAsync();
            return Results.Ok();
        });

        // PATCH /api/items/{parentId}/children/{childId}/position   body: { "position": 3 }
        // Ręczna zmiana L.p. jednej pozycji BOM — wpisanie liczby wprost. Numer musi być
        // dodatnią liczbą całkowitą i nie może powtarzać się wśród innych podelementów tego
        // samego rodzica (bez automatycznego przesuwania pozostałych — użytkownik musi wybrać
        // wolny numer, albo skorzystać z przeciągnięcia, które przenumerowuje całość).
        app.MapPatch("/api/items/{parentId:guid}/children/{childId:guid}/position", async (Guid parentId, Guid childId, PositionRequest body, HttpContext ctx) =>
        {
            if (body.Position <= 0)
                return Results.BadRequest("The position must be a whole number greater than zero.");

            var parentInfo = await ItemEndpoints.GetItemTypeAndStatus(connectionString, parentId);
            if (parentInfo is null)
                return Results.NotFound("The parent item does not exist.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, parentInfo.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!ItemEndpoints.CanEditOwnerLocked(user.Id, parentInfo.Value.OwnerId, parentInfo.Value.OwnerLocked))
                return ItemEndpoints.OwnerLockedForbidden();
            if (ItemEndpoints.IsLocked(parentInfo.Value.ItemType, parentInfo.Value.Status))
                return StructureLocked();

            // Sprawdzenie "czy numer wolny" i UPDATE są tu jednym atomowym zapytaniem (zamiast
            // dawnych dwóch osobnych) — bazuje na ograniczeniu UNIQUE (parent_id, position)
            // DEFERRABLE INITIALLY DEFERRED (zob. migracja 036) — dwa niemal jednoczesne żądania
            // próbujące nadać ten sam numer dwóm różnym podelementom kończą się dla DRUGIEGO
            // z nich naruszeniem ograniczenia (23505) zamiast cichej kolizji L.p. w bazie.
            const string sql = "UPDATE item_relations SET position = @position WHERE parent_id = @parentId AND child_id = @childId;";
            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, parentId, user.Id, StructureLocked)).Refused is { } refused)
                return refused;
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("parentId", parentId);
            cmd.Parameters.AddWithValue("childId", childId);
            cmd.Parameters.AddWithValue("position", body.Position);
            try
            {
                var affected = await cmd.ExecuteNonQueryAsync();
                await tx.CommitAsync();   // the unique constraint is checked here (deferred)
                return affected == 0 ? Results.NotFound() : Results.Ok();
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                return Results.Conflict("This position is already taken in this BOM.");
            }
        });

        // PATCH /api/items/{parentId}/children/reorder   body: { "childIds": ["...", "...", ...] }
        // Przeciągnięcie podelementu w inne miejsce w UI — klient wysyła CAŁĄ nową kolejność
        // dzieci tego rodzica, a serwer przenumerowuje L.p. na 1..N w jednej transakcji.
        app.MapPatch("/api/items/{parentId:guid}/children/reorder", async (Guid parentId, ReorderRequest body, HttpContext ctx) =>
        {
            if (body.ChildIds is null)
                return Results.BadRequest("Field 'childIds' is required.");
            var parentInfo = await ItemEndpoints.GetItemTypeAndStatus(connectionString, parentId);
            if (parentInfo is null)
                return Results.NotFound("The parent item does not exist.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, parentInfo.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!ItemEndpoints.CanEditOwnerLocked(user.Id, parentInfo.Value.OwnerId, parentInfo.Value.OwnerLocked))
                return ItemEndpoints.OwnerLockedForbidden();
            if (ItemEndpoints.IsLocked(parentInfo.Value.ItemType, parentInfo.Value.Status))
                return StructureLocked();

            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, parentId, user.Id, StructureLocked)).Refused is { } refused)
                return refused;

            var existingIds = new List<Guid>();
            await using (var selectCmd = new NpgsqlCommand(
                "SELECT child_id FROM item_relations WHERE parent_id = @parentId;", conn, tx))
            {
                selectCmd.Parameters.AddWithValue("parentId", parentId);
                await using var reader = await selectCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    existingIds.Add(reader.GetGuid(0));
            }

            if (existingIds.Count != body.ChildIds.Count || existingIds.ToHashSet().SetEquals(body.ChildIds) is false)
            {
                await tx.RollbackAsync();
                return Results.BadRequest("The new order must contain exactly the same children as the current BOM.");
            }

            for (var i = 0; i < body.ChildIds.Count; i++)
            {
                await using var updateCmd = new NpgsqlCommand(
                    "UPDATE item_relations SET position = @position WHERE parent_id = @parentId AND child_id = @childId;",
                    conn, tx);
                updateCmd.Parameters.AddWithValue("parentId", parentId);
                updateCmd.Parameters.AddWithValue("childId", body.ChildIds[i]);
                updateCmd.Parameters.AddWithValue("position", i + 1);
                await updateCmd.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return Results.Ok();
        });

        // DELETE /api/items/{parentId}/children/{childId} — usuwa powiązanie (nie usuwa elementu).
        app.MapDelete("/api/items/{parentId:guid}/children/{childId:guid}", async (Guid parentId, Guid childId, HttpContext ctx) =>
        {
            var parentInfo = await ItemEndpoints.GetItemTypeAndStatus(connectionString, parentId);
            if (parentInfo is null)
                return Results.NotFound("The parent item does not exist.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, parentInfo.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!ItemEndpoints.CanEditOwnerLocked(user.Id, parentInfo.Value.OwnerId, parentInfo.Value.OwnerLocked))
                return ItemEndpoints.OwnerLockedForbidden();
            if (ItemEndpoints.IsLocked(parentInfo.Value.ItemType, parentInfo.Value.Status))
                return StructureLocked();

            const string sql = "DELETE FROM item_relations WHERE parent_id = @parentId AND child_id = @childId;";
            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, parentId, user.Id, StructureLocked)).Refused is { } refused)
                return refused;
            var before = await QuantityAsync(conn, tx, parentId, childId);
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("parentId", parentId);
            cmd.Parameters.AddWithValue("childId", childId);
            await cmd.ExecuteNonQueryAsync();
            await StructureHistory.LinkAsync(conn, tx, parentId, childId, before, null, user.Id);
            await tx.CommitAsync();

            return Results.Ok();
        });

        // PATCH /api/projects/{projectId}/roots/reorder   body: { "itemIds": ["...", "...", ...] }
        // To samo co /children/reorder, ale dla elementów bez rodzica (korzeni drzewka
        // w danym projekcie) — te nie mają wpisu w item_relations, więc kolejność trzyma
        // osobna kolumna items.root_position, przenumerowywana tu na 1..N.
        app.MapPatch("/api/projects/{projectId:guid}/roots/reorder", async (Guid projectId, RootReorderRequest body, HttpContext ctx) =>
        {
            if (body.ItemIds is null)
                return Results.BadRequest("Field 'itemIds' is required.");
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, projectId))
                return ItemEndpoints.ProjectAccessForbidden();

            await using var tx = await conn.BeginTransactionAsync();
            await LockStructureAsync(conn, tx);

            // Korzeń = show_in_tree=true, NIEZALEŻNIE od tego, czy element ma też rodzica gdzie
            // indziej -- element może być jednocześnie widoczny jako korzeń projektu I zagnieżdżony
            // pod złożeniem (np. część dodana do projektu, a potem dołączona jako podelement już
            // istniejącego złożenia -- oba miejsca mają pozostać widoczne, patrz komentarz przy
            // show_in_tree w item-creation insertach).
            var existingIds = new List<Guid>();
            const string selectSql = """
                SELECT i.id FROM items i
                WHERE i.project_id = @projectId AND i.show_in_tree = true;
                """;
            await using (var selectCmd = new NpgsqlCommand(selectSql, conn, tx))
            {
                selectCmd.Parameters.AddWithValue("projectId", projectId);
                await using var reader = await selectCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    existingIds.Add(reader.GetGuid(0));
            }

            if (existingIds.Count != body.ItemIds.Count || existingIds.ToHashSet().SetEquals(body.ItemIds) is false)
            {
                await tx.RollbackAsync();
                return Results.BadRequest("The new order must contain exactly the same roots as the current tree.");
            }

            for (var i = 0; i < body.ItemIds.Count; i++)
            {
                await using var updateCmd = new NpgsqlCommand(
                    "UPDATE items SET root_position = @position WHERE id = @id;", conn, tx);
                updateCmd.Parameters.AddWithValue("id", body.ItemIds[i]);
                updateCmd.Parameters.AddWithValue("position", i + 1);
                await updateCmd.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return Results.Ok();
        });
    }

    private static async Task<decimal?> QuantityAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid parentId, Guid childId)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT quantity FROM item_relations WHERE parent_id = @parentId AND child_id = @childId;", conn, tx);
        cmd.Parameters.AddWithValue("parentId", parentId);
        cmd.Parameters.AddWithValue("childId", childId);
        return await cmd.ExecuteScalarAsync() as decimal?;
    }

    // The item put into a BOM, and what is in it, as far as they have no project yet.
    internal static async Task AdoptSubtreeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid childId, Guid projectId, Guid userId)
    {
        const string sql = """
            WITH RECURSIVE subtree AS (
                SELECT @childId AS id
                UNION
                SELECT ir.child_id FROM item_relations ir JOIN subtree s ON ir.parent_id = s.id
            )
            SELECT id FROM items WHERE id IN (SELECT id FROM subtree) AND project_id IS NULL FOR UPDATE;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("childId", childId);
        await AdoptAsync(conn, tx, cmd, projectId, userId);
    }

    // Puts the items without a project that `select` names in the project of what holds them.
    internal static async Task AdoptAsync(NpgsqlConnection conn, NpgsqlTransaction tx, NpgsqlCommand select, Guid projectId, Guid userId)
    {
        var ids = new List<Guid>();
        await using (var reader = await select.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                ids.Add(reader.GetGuid(0));
        if (ids.Count == 0)
            return;
        await StructureHistory.ProjectAsync(conn, tx, ids, projectId, userId);
        await using var cmd = new NpgsqlCommand(
            "UPDATE items SET project_id = @projectId, show_in_tree = false WHERE id = ANY(@ids);", conn, tx);
        cmd.Parameters.AddWithValue("projectId", projectId);
        cmd.Parameters.AddWithValue("ids", ids.ToArray());
        await cmd.ExecuteNonQueryAsync();
    }
}

record ChildRelationRequest(Guid ChildId, decimal? Quantity);
record PositionRequest(int Position);
record RootReorderRequest(List<Guid> ItemIds);
record ReorderRequest(List<Guid> ChildIds);
