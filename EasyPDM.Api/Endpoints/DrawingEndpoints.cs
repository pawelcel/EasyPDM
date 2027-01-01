using Npgsql;

// Drawings that are items of their own (item_type 'drawing', migration 109): what each of them
// shows, and whether it has to be looked at again.
//
// A drawing shows one item, several, or none (a diagram). The link is not a BOM: no quantity, no
// cost, and a drawing is never a component. Each link remembers the revision of the item the drawing was
// last checked against; when the item has a higher one, the drawing is "to be checked" until
// somebody says it has been. The mark says so and nothing more: it stops no status change.
static class DrawingEndpoints
{
    // Of drawing i: whether an item it shows has got a new revision since the last check.
    internal const string ToCheckSql = """
        EXISTS (SELECT 1 FROM item_drawing_links l JOIN items s ON s.id = l.item_id
                WHERE l.drawing_id = i.id AND s.revision_number > l.checked_revision)
        """;

    public static void MapDrawingEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/items/{id}/drawing-links -- of a drawing: the items it shows; of a part or an
        // assembly: its drawings. Open to every logged-in user, like GET /api/items.
        app.MapGet("/api/items/{id:guid}/drawing-links", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await ItemEndpoints.GetItemTypeAndStatus(conn, null, id) is not { } info)
                return Results.NotFound();

            var ofDrawing = info.ItemType == "drawing";
            await using var cmd = new NpgsqlCommand($"""
                SELECT o.id, o.item_type, o.file_name, o.item_number, o.item_number_prefix, o.item_number_digits, o.status,
                       o.revision_number, o.properties ->> '{DocumentNumberKey}', s.revision_number, l.checked_revision, o.item_number_with_name
                FROM item_drawing_links l
                JOIN items o ON o.id = l.{(ofDrawing ? "item_id" : "drawing_id")}
                JOIN items s ON s.id = l.item_id
                WHERE l.{(ofDrawing ? "drawing_id" : "item_id")} = @id
                ORDER BY o.item_number NULLS LAST, o.file_name;
                """, conn);
            cmd.Parameters.AddWithValue("id", id);
            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                int? shownRevision = reader.IsDBNull(9) ? null : reader.GetInt32(9);
                var checkedRevision = reader.GetInt32(10);
                result.Add(new
                {
                    id = reader.GetGuid(0),
                    itemType = reader.GetString(1),
                    fileName = reader.GetString(2),
                    itemNumber = reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3),
                    itemNumberPrefix = reader.IsDBNull(4) ? null : reader.GetString(4),
                    itemNumberLabel = ItemNumbering.Label(
                        reader.IsDBNull(3) ? null : reader.GetInt32(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.IsDBNull(5) ? null : reader.GetInt32(5)),
                    recordName = ItemNumbering.RecordName(
                        reader.IsDBNull(3) ? null : reader.GetInt32(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.IsDBNull(5) ? null : reader.GetInt32(5),
                        reader.IsDBNull(11) ? null : reader.GetBoolean(11),
                        reader.GetString(2)),
                    status = reader.IsDBNull(6) ? null : reader.GetString(6),
                    revisionLabel = reader.IsDBNull(7) ? null : RevisionLabeling.Label(reader.GetInt32(7)),
                    documentNumber = reader.IsDBNull(8) ? null : reader.GetString(8),
                    // Of the item shown, which is not always the one listed.
                    shownRevision,
                    shownRevisionLabel = shownRevision is { } n ? RevisionLabeling.Label(n) : null,
                    checkedRevisionLabel = RevisionLabeling.Label(checkedRevision),
                    toCheck = shownRevision > checkedRevision,
                });
            }
            return Results.Ok(result);
        });

        // POST /api/items/{id}/shown-items   body: { "itemId": "..." }
        // The drawing is taken as checked against the revision the item has now.
        app.MapPost("/api/items/{id:guid}/shown-items", async (Guid id, ShownItemRequest body, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await RefuseAsync(conn, ctx, id) is { } refused)
                return refused;
            if (await ItemEndpoints.GetItemTypeAndStatus(conn, null, body.ItemId) is not { } shown)
                return Results.NotFound("The item does not exist.");
            if (shown.ItemType is not ("part" or "assembly"))
                return Results.BadRequest("A drawing can only show parts and assemblies.");
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, shown.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, id, user.Id, OnlyInProgress)).Refused is { } refusedNow)
                return refusedNow;
            await using var cmd = new NpgsqlCommand($"""
                WITH added AS (
                    INSERT INTO item_drawing_links (drawing_id, item_id, checked_revision)
                    SELECT @drawing, id, COALESCE(revision_number, 1) FROM items WHERE id = @item
                    ON CONFLICT DO NOTHING
                    RETURNING item_id)
                INSERT INTO item_change_history (item_id, change, prop_key, user_id)
                SELECT @drawing, 'drawing_linked', {LabelSql}, @user FROM added JOIN items c ON c.id = added.item_id;
                """, conn, tx);
            AddIds(cmd, id, body.ItemId, user.Id);
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Results.NoContent();
        });

        app.MapDelete("/api/items/{id:guid}/shown-items/{itemId:guid}", async (Guid id, Guid itemId, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await RefuseAsync(conn, ctx, id) is { } refused)
                return refused;

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, id, user.Id, OnlyInProgress)).Refused is { } refusedNow)
                return refusedNow;
            await using var cmd = new NpgsqlCommand($"""
                WITH removed AS (
                    DELETE FROM item_drawing_links WHERE drawing_id = @drawing AND item_id = @item RETURNING item_id)
                INSERT INTO item_change_history (item_id, change, prop_key, user_id)
                SELECT @drawing, 'drawing_unlinked', {LabelSql}, @user FROM removed JOIN items_all c ON c.id = removed.item_id;
                """, conn, tx);
            AddIds(cmd, id, itemId, user.Id);
            if (await cmd.ExecuteNonQueryAsync() == 0)
                return Results.NotFound("The drawing does not show this item.");
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // POST /api/items/{id}/shown-items/{itemId}/checked   body: { "revision": 2 }
        // The drawing still fits the item. Works in every status: mostly it is a released drawing that
        // a new revision of the item has not touched. `revision` is the one the person looked at,
        // so a still newer one, started meanwhile, is not taken as checked.
        app.MapPost("/api/items/{id:guid}/shown-items/{itemId:guid}/checked", async (Guid id, Guid itemId, CheckedRequest body, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await RefuseAsync(conn, ctx, id) is { } refused)
                return refused;

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, id, user.Id, OnlyInProgress, anyStatus: true)).Refused is { } refusedNow)
                return refusedNow;
            int? revision;
            await using (var find = new NpgsqlCommand("""
                SELECT i.revision_number FROM item_drawing_links l JOIN items i ON i.id = l.item_id
                WHERE l.drawing_id = @drawing AND l.item_id = @item;
                """, conn, tx))
            {
                AddIds(find, id, itemId, user.Id);
                await using var reader = await find.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return Results.NotFound("The drawing does not show this item.");
                revision = reader.IsDBNull(0) ? null : reader.GetInt32(0);
            }
            if (body.Revision < 1 || body.Revision > revision)
                return Results.BadRequest("The item has no such revision.");
            await using var cmd = new NpgsqlCommand($"""
                WITH done AS (
                    UPDATE item_drawing_links SET checked_revision = @revision
                    WHERE drawing_id = @drawing AND item_id = @item AND checked_revision < @revision
                    RETURNING item_id)
                INSERT INTO item_change_history (item_id, change, prop_key, new_value, user_id)
                SELECT @drawing, 'drawing_checked', {LabelSql}, @label, @user FROM done JOIN items c ON c.id = done.item_id;
                """, conn, tx);
            AddIds(cmd, id, itemId, user.Id);
            cmd.Parameters.AddWithValue("revision", body.Revision);
            cmd.Parameters.AddWithValue("label", RevisionLabeling.Label(body.Revision));
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Results.NoContent();
        });
    }

    // The firm's own number of the document, beside the one EasyPDM gives; found by the search
    // like every property.
    private const string DocumentNumberKey = "documentNumber";

    // As the structure history writes an item's name.
    private const string LabelSql =
        "COALESCE(item_number_label(c.item_number_prefix, c.item_number, c.item_number_digits) || '(' || c.file_name || ')', c.file_name)";

    private static void AddIds(NpgsqlCommand cmd, Guid drawing, Guid item, Guid user)
    {
        cmd.Parameters.AddWithValue("drawing", drawing);
        cmd.Parameters.AddWithValue("item", item);
        cmd.Parameters.AddWithValue("user", user);
    }

    private static async Task<IResult?> RefuseAsync(NpgsqlConnection conn, HttpContext ctx, Guid id)
    {
        if (await ItemEndpoints.GetItemTypeAndStatus(conn, null, id) is not { } info)
            return Results.NotFound();
        if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, info.ProjectId))
            return ItemEndpoints.ProjectAccessForbidden();
        return info.ItemType == "drawing" ? null : Results.BadRequest("This item is not a drawing.");
    }

    private static IResult OnlyInProgress() =>
        Results.BadRequest("What a drawing shows can only be changed while the drawing is In progress.");

    private sealed record ShownItemRequest(Guid ItemId);
    private sealed record CheckedRequest(int Revision);
}
