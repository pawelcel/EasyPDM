using Npgsql;

// Earlier versions of CAD files, drawings and ordinary attachments: listing, downloading, putting back, and the setting
// that keeps them. What a version is: FileVersions.cs.
static class FileVersionEndpoints
{
    private const int MaxLimit = 1000;

    public static void MapFileVersionEndpoints(this WebApplication app, string connectionString, StorageSettings storage)
    {
        // GET /api/items/{id}/file-versions -- newest first. Open to every signed-in user, like the
        // attachments themselves.
        app.MapGet("/api/items/{id:guid}/file-versions", async (Guid id) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"""
                SELECT v.id, v.file_name, v.preview_role, v.file_size, v.revision_number, v.uploaded_at, {UserNames.FullNameSql("u")},
                       v.replaced_at, {UserNames.FullNameSql("r")}, v.revision_number IS NOT DISTINCT FROM i.revision_number
                FROM item_file_versions v
                JOIN items i ON i.id = v.item_id
                LEFT JOIN users u ON u.id = v.uploaded_by
                LEFT JOIN users r ON r.id = v.replaced_by
                WHERE v.item_id = @id
                ORDER BY v.replaced_at DESC, v.uploaded_at DESC NULLS LAST, v.id;
                """, conn);
            cmd.Parameters.AddWithValue("id", id);
            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var revision = reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4);
                result.Add(new
                {
                    id = reader.GetGuid(0),
                    fileName = reader.GetString(1),
                    role = reader.IsDBNull(2) ? null : reader.GetString(2),
                    fileSize = reader.IsDBNull(3) ? (long?)null : reader.GetInt64(3),
                    revisionNumber = revision,
                    revisionLabel = revision is null ? null : RevisionLabeling.Label(revision),
                    uploadedAt = reader.IsDBNull(5) ? (DateTime?)null : reader.GetDateTime(5),
                    uploadedBy = reader.IsDBNull(6) ? null : reader.GetString(6),
                    replacedAt = reader.GetDateTime(7),
                    replacedBy = reader.IsDBNull(8) ? null : reader.GetString(8),
                    // Restoring needs the item in progress as well (POST .../restore).
                    currentRevision = reader.GetBoolean(9),
                });
            }
            return Results.Ok(result);
        });

        app.MapGet("/api/file-versions/{id:guid}/file", async (Guid id) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return await FindAsync(conn, null, id) is { } version ? await StoredFiles.SendAsync(storage, version.File) : Results.NotFound();
        });

        // POST /api/file-versions/{id}/restore -- the version becomes the item's current file, and the
        // current one becomes a version. Nothing is copied: the two entries change places.
        app.MapPost("/api/file-versions/{id:guid}/restore", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await FindAsync(conn, null, id) is not { } version)
                return Results.NotFound();
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, version.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();
            if (await StoredFiles.RefuseAsync(storage, await version.File.StateAsync()) is { } unusable)
                return unusable;

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var tx = await conn.BeginTransactionAsync();
            var (refused, revision) = await ItemEndpoints.LockForEditAsync(conn, tx, version.ItemId, user.Id,
                () => Results.BadRequest("An earlier version can only be restored while the item is In progress."));
            if (refused is not null)
                return refused;
            // A released revision keeps the files it was released with.
            if (version.Revision != revision)
                return Results.BadRequest("Only a version of the item's current revision can be restored.");

            await using (var cmd = new NpgsqlCommand("DELETE FROM item_file_versions WHERE id = @id;", conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                // Restored or deleted by somebody else since.
                if (await cmd.ExecuteNonQueryAsync() == 0)
                    return Results.NotFound();
            }
            var toDelete = await AttachmentEndpoints.DeleteAttachmentsAsync(conn, tx, version.ItemId, version.Role, version.File.Name, user.Id,
                version.File.Hash, version.File.Path, keepAlways: true, revision: revision);

            var attachmentId = Guid.NewGuid();
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO item_attachments (id, item_id, file_name, file_path, file_hash, file_size, uploaded_at, uploaded_by, preview_role, revision_number, content_version)
                VALUES (@id, @itemId, @name, @path, @hash, @size, now(), @userId, @role, @revision, @contentVersion);
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", attachmentId);
                cmd.Parameters.AddWithValue("itemId", version.ItemId);
                cmd.Parameters.AddWithValue("name", version.File.Name);
                cmd.Parameters.AddWithValue("path", version.File.Path);
                cmd.Parameters.AddWithValue("hash", (object?)version.File.Hash ?? DBNull.Value);
                cmd.Parameters.AddWithValue("size", (object?)version.File.Size ?? DBNull.Value);
                cmd.Parameters.AddWithValue("userId", user.Id);
                cmd.Parameters.AddWithValue("role", (object?)version.Role ?? DBNull.Value);
                cmd.Parameters.AddWithValue("revision", (object?)revision ?? DBNull.Value);
                cmd.Parameters.AddWithValue("contentVersion", (object?)version.ContentVersion ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync();
            }
            // The CAD add-ons ask which file is current: from now on it is this one again.
            if (version.Role == "cad")
                await CadVersionEndpoints.RecordAsync(conn, tx, version.ItemId, attachmentId, version.File.Name,
                    version.ContentVersion, version.File.Hash, revision, user.Id);
            await AttachmentEndpoints.LogAttachmentHistoryAsync(conn, tx, version.ItemId, version.File.Name, "restored", user.Id);
            await tx.CommitAsync();
            AttachmentEndpoints.DeleteStoredFiles(toDelete, version.File.Path);
            return Results.Ok(new { id = attachmentId, fileName = version.File.Name, role = version.Role });
        });

        app.MapDelete("/api/file-versions/{id:guid}", async (Guid id, HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("DELETE FROM item_file_versions WHERE id = @id RETURNING file_path;", conn);
            cmd.Parameters.AddWithValue("id", id);
            if (await cmd.ExecuteScalarAsync() is not string path)
                return Results.NotFound();
            StoredFiles.Delete(path);
            return Results.Ok();
        });

        app.MapGet("/api/settings/file-versions", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return Results.Ok(await SettingAsync(conn));
        });

        // PATCH /api/settings/file-versions   { "enabled": true, "limit": 10 }   limit 0 = all of them
        // Turning it off deletes nothing. A lower limit takes effect on a file when it is next replaced.
        app.MapPatch("/api/settings/file-versions", async (HttpContext ctx, FileVersionsRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            if (body.Enabled is null && body.Limit is null)
                return Results.BadRequest("Give at least one of the fields: 'enabled', 'limit'.");
            if (body.Limit is < 0 or > MaxLimit)
                return Results.BadRequest($"The limit must be in the range 0-{MaxLimit}.");
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO system_state (id, keep_file_versions, file_versions_limit)
                VALUES (true, COALESCE(@enabled, false), NULLIF(@limit, 0))
                ON CONFLICT (id) DO UPDATE SET
                    keep_file_versions = COALESCE(@enabled, system_state.keep_file_versions),
                    file_versions_limit = CASE WHEN @limit IS NULL THEN system_state.file_versions_limit ELSE NULLIF(@limit, 0) END;
                """, conn);
            cmd.Parameters.Add(new NpgsqlParameter("enabled", NpgsqlTypes.NpgsqlDbType.Boolean) { Value = (object?)body.Enabled ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("limit", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)body.Limit ?? DBNull.Value });
            await cmd.ExecuteNonQueryAsync();
            return Results.Ok(await SettingAsync(conn));
        });

        // Every version kept so far; the current files are not touched.
        app.MapDelete("/api/settings/file-versions", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            var paths = new List<string>();
            await using (var cmd = new NpgsqlCommand("DELETE FROM item_file_versions RETURNING file_path;", conn))
            await using (var reader = await cmd.ExecuteReaderAsync())
                while (await reader.ReadAsync())
                    paths.Add(reader.GetString(0));
            foreach (var path in paths)
                StoredFiles.Delete(path);
            return Results.Ok(new { deleted = paths.Count });
        });
    }

    private sealed record Version(Guid ItemId, Guid? ProjectId, string? Role, int? Revision, string? ContentVersion, RecordedFile File);

    // Through `items`: a version of an item in the recycle bin is out of reach until the item is back.
    private static async Task<Version?> FindAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT v.file_path, v.file_name, v.file_hash, v.file_size, v.item_id, i.project_id, v.preview_role, v.revision_number, v.content_version
            FROM item_file_versions v JOIN items i ON i.id = v.item_id WHERE v.id = @id;
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync()
            ? new Version(reader.GetGuid(4), reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7), reader.IsDBNull(8) ? null : reader.GetString(8), RecordedFile.From(reader))
            : null;
    }

    private static async Task<object> SettingAsync(NpgsqlConnection conn)
    {
        var (keep, limit) = await FileVersions.GetSettingAsync(conn);
        await using var cmd = new NpgsqlCommand("SELECT count(*), COALESCE(sum(file_size), 0)::bigint FROM item_file_versions;", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        return new { enabled = keep, limit = limit ?? 0, count = reader.GetInt64(0), size = reader.GetInt64(1) };
    }

    private static IResult Forbidden() =>
        Results.Text("Only an administrator can do this.", statusCode: StatusCodes.Status403Forbidden);
}

record FileVersionsRequest(bool? Enabled = null, int? Limit = null);
