using Npgsql;

// Settings -> Recycle bin (migration 089, see RecycleBin.cs). Administrator only, like deleting
// items itself. One entry per deletion: what was deleted, by whom, when, how many items went with
// it and when the bin deletes it for good.
static class RecycleBinEndpoints
{
    public static void MapRecycleBinEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/recycle-bin -> { days, entries: [...] }, newest deletion first.
        app.MapGet("/api/recycle-bin", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            var days = await RecycleBin.GetDaysAsync(conn);

            var entries = new List<object>();
            await using (var cmd = new NpgsqlCommand($"""
                SELECT b.id, b.deleted_at, {UserNames.FullNameSql("u")},
                       r.id, r.item_type, r.file_name, r.item_number, r.item_number_prefix,
                       r.item_number_digits, r.item_number_with_name, p.name,
                       (SELECT count(*) FROM items_all i WHERE i.deleted_batch = b.id)::int
                FROM recycle_bin_batches b
                JOIN items_all r ON r.id = b.root_item_id
                LEFT JOIN users u ON u.id = b.deleted_by
                LEFT JOIN projects p ON p.id = r.project_id
                ORDER BY b.deleted_at DESC;
                """, conn))
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var deletedAt = reader.GetFieldValue<DateTimeOffset>(1);
                    entries.Add(new
                    {
                        id = reader.GetGuid(0),
                        deletedAt,
                        // Null while the bin is off: nothing expires then (see PurgeExpiredAsync).
                        expiresAt = days > 0 ? deletedAt.AddDays(days) : (DateTimeOffset?)null,
                        deletedBy = reader.IsDBNull(2) ? null : reader.GetString(2),
                        itemId = reader.GetGuid(3),
                        itemType = reader.GetString(4),
                        label = ItemEndpoints.ItemLabel(
                            reader.GetString(5),
                            reader.IsDBNull(6) ? null : reader.GetInt32(6),
                            reader.IsDBNull(7) ? null : reader.GetString(7),
                            reader.IsDBNull(8) ? null : reader.GetInt32(8),
                            reader.IsDBNull(9) ? null : reader.GetBoolean(9)),
                        projectName = reader.IsDBNull(10) ? null : reader.GetString(10),
                        itemCount = reader.GetInt32(11),
                    });
                }
            }
            return Results.Ok(new { days, entries });
        });

        // POST /api/recycle-bin/{id}/restore -> { linksLeftOut, releasedLinksLeftOut } (see RestoreAsync) -- puts one deletion back.
        app.MapPost("/api/recycle-bin/{id:guid}/restore", async (Guid id, HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return await RecycleBin.RestoreAsync(conn, id, (ctx.Items["CurrentUser"] as CurrentUser)?.Id) is { } leftOut
                ? Results.Ok(new { linksLeftOut = leftOut.Loops, releasedLinksLeftOut = leftOut.Released })
                : Results.NotFound();
        });

        // DELETE /api/recycle-bin/{id} -- deletes one deletion for good, now.
        app.MapDelete("/api/recycle-bin/{id:guid}", async (Guid id, HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using (var check = new NpgsqlCommand("SELECT 1 FROM recycle_bin_batches WHERE id = @id;", conn))
            {
                check.Parameters.AddWithValue("id", id);
                if (await check.ExecuteScalarAsync() is null)
                    return Results.NotFound();
            }
            var deleted = await RecycleBin.PurgeBatchesAsync(conn, [id]);
            return Results.Ok(new { deletedCount = deleted });
        });

        // DELETE /api/recycle-bin -- empties the bin.
        app.MapDelete("/api/recycle-bin", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            var deleted = await RecycleBin.PurgeBatchesAsync(conn, null);
            return Results.Ok(new { deletedCount = deleted });
        });

        // PATCH /api/settings/recycle-bin   body: { days }  (0 = off: delete at once)
        app.MapPatch("/api/settings/recycle-bin", async (HttpContext ctx, RecycleBinSettingsRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            if (body.Days is < 0 or > 3650)
                return Results.BadRequest("The number of days must be in the range 0-3650.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("UPDATE system_state SET recycle_bin_days = @d;", conn);
            cmd.Parameters.AddWithValue("d", body.Days);
            await cmd.ExecuteNonQueryAsync();
            return Results.Ok(new { days = body.Days });
        });
    }

    private static IResult Forbidden() => Results.Text("Administrator rights required.", statusCode: StatusCodes.Status403Forbidden);
}

record RecycleBinSettingsRequest(int Days);
