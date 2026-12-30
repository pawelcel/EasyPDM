using Npgsql;

// ZAŁĄCZNIKI PROJEKTU — dokumenty dotyczące całego zlecenia, nie pojedynczej Części:
// oferta, potwierdzenie przyjęcia zlecenia i wszystko inne, co przychodzi "do projektu".
//
// W odróżnieniu od załączników elementu (AttachmentEndpoints) nie ma tu blokad statusu ani
// właściciela — projekt nie ma ani jednego, ani drugiego. Jedyną strażą jest dostęp do
// samego projektu (project_users), i to po OBU stronach: także przy odczycie, bo lista
// ofert/zleceń mówi o warunkach handlowych, a nie jest — jak "Cała baza" — świadomie
// otwartym katalogiem części.
static class ProjectAttachmentEndpoints
{
    private static readonly string[] Roles = ["oferta", "zlecenie"];

    public static void MapProjectAttachmentEndpoints(this WebApplication app, string connectionString, StorageSettings storage, UploadPolicy uploads)
    {
        // GET /api/projects/{projectId}/attachments
        app.MapGet("/api/projects/{projectId:guid}/attachments", async (Guid projectId, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, projectId))
                return ItemEndpoints.ProjectAccessForbidden();

            const string sql = """
                SELECT a.id, a.file_name, a.file_size, a.role, a.uploaded_at, u.display_name
                FROM project_attachments a
                LEFT JOIN users u ON u.id = a.uploaded_by
                WHERE a.project_id = @projectId
                ORDER BY a.uploaded_at;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("projectId", projectId);

            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new
                {
                    id = reader.GetGuid(0),
                    fileName = reader.GetString(1),
                    fileSize = reader.IsDBNull(2) ? (long?)null : reader.GetInt64(2),
                    role = reader.IsDBNull(3) ? null : reader.GetString(3),
                    uploadedAt = reader.GetDateTime(4),
                    uploadedBy = reader.IsDBNull(5) ? null : reader.GetString(5),
                });
            }
            return Results.Ok(result);
        });

        // POST /api/projects/{projectId}/attachments   multipart: file (wymagane), role (opcjonalne)
        app.MapPost("/api/projects/{projectId:guid}/attachments", async (Guid projectId, HttpRequest request, HttpContext ctx) =>
        {
            if (!request.HasFormContentType)
                return Results.BadRequest("Expected multipart/form-data.");

            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
                return Results.BadRequest("No file in the 'file' field.");
            if (uploads.Check(file) is { } refused)
                return refused;

            // Brak roli = zwykły załącznik (trzecia, nieograniczona kategoria obok oferty
            // i potwierdzenia zlecenia).
            var role = form["role"].ToString();
            if (string.IsNullOrWhiteSpace(role))
                role = null;
            else if (!Roles.Contains(role))
                return Results.BadRequest($"Field 'role' must be '{string.Join("' albo '", Roles)}' or empty.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, projectId))
                return ItemEndpoints.ProjectAccessForbidden();

            await using (var checkCmd = new NpgsqlCommand("SELECT 1 FROM projects WHERE id = @id;", conn))
            {
                checkCmd.Parameters.AddWithValue("id", projectId);
                if (await checkCmd.ExecuteScalarAsync() is null)
                    return Results.NotFound("The project does not exist.");
            }

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            var attachmentId = Guid.NewGuid();
            var dir = Path.Combine(storage.Path, "project-attachments", projectId.ToString());
            var storedPath = Path.Combine(dir, $"{attachmentId}{FilenameSanitizing.StoredExtension(file.FileName)}");

            using var incoming = await IncomingFile.ReceiveAsync(storage, file);
            if (role is null && await SameFileAsync(conn, projectId, FilenameSanitizing.Leaf(file.FileName), file.Length, incoming, storage) is { } same)
                return Results.Ok(new { id = same, fileName = FilenameSanitizing.Leaf(file.FileName), role });
            await incoming.MoveToAsync(storedPath);

            const string insertSql = """
                INSERT INTO project_attachments (id, project_id, file_name, file_path, file_size, role, uploaded_by)
                VALUES (@id, @projectId, @fileName, @filePath, @size, @role, @uploadedBy);
                """;
            try
            {
                await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", projectId);
                await using var cmd = new NpgsqlCommand(insertSql, conn);
                cmd.Parameters.AddWithValue("id", attachmentId);
                cmd.Parameters.AddWithValue("projectId", projectId);
                cmd.Parameters.AddWithValue("fileName", FilenameSanitizing.Leaf(file.FileName));
                cmd.Parameters.AddWithValue("filePath", storedPath);
                cmd.Parameters.AddWithValue("size", file.Length);
                cmd.Parameters.AddWithValue("role", (object?)role ?? DBNull.Value);
                cmd.Parameters.AddWithValue("uploadedBy", user.Id);
                await cmd.ExecuteNonQueryAsync();
                await history.SaveAsync();
            }
            catch (Exception e)
            {
                // Plik bez wiersza w bazie byłby sierotą w magazynie — nie do znalezienia
                // przez aplikację, a zajmujący miejsce.
                StoredFiles.Undo(storedPath, e);
                throw;
            }

            return Results.Created($"/api/project-attachments/{attachmentId}",
                new { id = attachmentId, fileName = FilenameSanitizing.Leaf(file.FileName), role });
        });

        // GET /api/project-attachments/{id}/download
        app.MapGet("/api/project-attachments/{id:guid}/download", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            RecordedFile file;
            Guid projectId;
            await using (var cmd = new NpgsqlCommand(
                "SELECT file_path, file_name, NULL, file_size, project_id FROM project_attachments WHERE id = @id;", conn))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return Results.NotFound();
                file = RecordedFile.From(reader);
                projectId = reader.GetGuid(4);
            }

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, projectId))
                return ItemEndpoints.ProjectAccessForbidden();

            return await StoredFiles.SendAsync(storage, file);
        });

        // DELETE /api/project-attachments/{id}
        app.MapDelete("/api/project-attachments/{id:guid}", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            string filePath;
            Guid projectId;
            await using (var cmd = new NpgsqlCommand(
                "SELECT file_path, project_id FROM project_attachments WHERE id = @id;", conn))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return Results.NotFound();
                filePath = reader.GetString(0);
                projectId = reader.GetGuid(1);
            }

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, projectId))
                return ItemEndpoints.ProjectAccessForbidden();

            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", projectId);
            await using (var cmd = new NpgsqlCommand("DELETE FROM project_attachments WHERE id = @id;", conn))
            {
                cmd.Parameters.AddWithValue("id", id);
                await cmd.ExecuteNonQueryAsync();
            }

            await history.SaveAsync();
            StoredFiles.Delete(filePath);

            return Results.Ok();
        });
    }

    // The same file already attached: an upload sent again because its confirmation got lost. No
    // hash is stored here, so the few of the same name and size are read. One whose file is gone or
    // cut short is mended with this one; one of the right size with other bytes may be another file.
    private static async Task<Guid?> SameFileAsync(NpgsqlConnection conn, Guid projectId, string name, long size, IncomingFile incoming, StorageSettings storage)
    {
        var candidates = new List<(Guid Id, string Path)>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT id, file_path FROM project_attachments
            WHERE project_id = @project AND role IS NULL AND file_name = @name AND file_size = @size;
            """, conn))
        {
            cmd.Parameters.AddWithValue("project", projectId);
            cmd.Parameters.AddWithValue("name", name);
            cmd.Parameters.AddWithValue("size", size);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                candidates.Add((reader.GetGuid(0), reader.GetString(1)));
        }
        if (candidates.Count == 0)
            return null;
        var hash = await incoming.HashAsync();
        foreach (var (id, path) in candidates)
        {
            try
            {
                await using var stream = File.OpenRead(path);
                if (Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream)) == hash)
                    return id;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        foreach (var (id, path) in candidates)
            if (StoragePaths.IsUnder(path, Path.GetFullPath(storage.Path)) && (!File.Exists(path) || new FileInfo(path).Length != size))
            {
                await incoming.MoveToAsync(path, overwrite: true);
                return id;
            }
        return null;
    }
}
