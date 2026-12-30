using System.IO.Compression;
using Npgsql;

// Pobieranie "dokumentacji" — załączników (item_attachments) zebranych z całego poddrzewa
// Folderu/Złożenia (rekurencyjnie przez item_relations) albo z całego projektu — jako
// jeden plik ZIP, z możliwością wybrania rozszerzeń plików do uwzględnienia (np. tylko .txt).
// Struktura tree'a (Część/Plik jako osobne elementy) NIE wchodzi w skład dokumentacji —
// tu chodzi wyłącznie o pliki "podpięte" (załączniki) do elementów, zgodnie z tym, jak
// AttachmentsPanel już rozróżnia to od struktury.
static class DocumentationEndpoints
{
    public static void MapDocumentationEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/items/{id}/documentation/extensions — odczyt, świadomie otwarty dla
        // KAŻDEGO zalogowanego użytkownika (zob. GET /api/items), bez sprawdzenia dostępu
        // do projektu. W odróżnieniu od tego, endpointy /api/projects/{projectId}/documentation*
        // niżej dotyczą całego PROJEKTU (jego struktury), więc zostają ograniczone do
        // project_users.
        app.MapGet("/api/items/{id:guid}/documentation/extensions", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemExistsAsync(conn, id))
                return Results.NotFound();

            var itemIds = await GetSelfAndDescendantIdsAsync(conn, id);
            var extensions = await GetExtensionsAsync(conn, itemIds);
            return Results.Ok(extensions);
        });

        // GET /api/items/{id}/documentation?ext=txt&ext=pdf&bom=full&bom=aggregated — bez "ext"
        // pobiera wszystkie rozszerzenia. "bom" dokłada do archiwum (w jego korzeń) te same CSV,
        // co /bom/csv ("full") i /bom/aggregated-csv ("aggregated"); gdy podano "bom", a nie
        // podano "ext", archiwum zawiera tylko BOM — w przeciwnym razie odznaczenie wszystkich
        // rozszerzeń w oknie i zostawienie BOM-u pobierałoby wszystkie załączniki.
        // Odczyt, świadomie otwarty dla KAŻDEGO zalogowanego użytkownika (jak BOM).
        app.MapGet("/api/items/{id:guid}/documentation", async (Guid id, string[]? ext, string[]? bom, string? date, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemExistsAsync(conn, id))
                return Results.NotFound();

            var extraFiles = new List<(string Name, byte[] Bytes)>();
            if (bom is { Length: > 0 })
            {
                if (bom.Contains("full", StringComparer.OrdinalIgnoreCase))
                    extraFiles.Add(await BomEndpoints.BomCsvAsync(conn, id, prices: false));
                if (bom.Contains("aggregated", StringComparer.OrdinalIgnoreCase))
                    extraFiles.Add(await BomEndpoints.AggregatedBomCsvAsync(conn, id, prices: false));
            }
            var attachmentsWanted = ext is { Length: > 0 } || bom is not { Length: > 0 };

            var itemIds = attachmentsWanted ? await GetSelfAndDescendantIdsAsync(conn, id) : new List<Guid>();
            var zip = await BuildZipAsync(conn, itemIds, ext, extraFiles);
            if (zip is null)
                return Results.BadRequest("No attachments match the selected extensions.");

            return Results.File(TempFiles.OpenDeleteOnClose(zip), "application/zip", ZipFileName(await ItemRecordNameAsync(conn, id), date));
        });

        // GET /api/projects/{projectId}/documentation/extensions
        app.MapGet("/api/projects/{projectId:guid}/documentation/extensions", async (Guid projectId, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ProjectExistsAsync(conn, projectId))
                return Results.NotFound();
            if (!await HasProjectAccessAsync(conn, ctx, projectId))
                return AccessForbidden();

            var itemIds = await GetProjectItemIdsAsync(conn, projectId);
            var extensions = await GetExtensionsAsync(conn, itemIds);
            return Results.Ok(extensions);
        });

        // GET /api/projects/{projectId}/documentation?ext=txt&ext=pdf
        app.MapGet("/api/projects/{projectId:guid}/documentation", async (Guid projectId, string[]? ext, string? date, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ProjectExistsAsync(conn, projectId))
                return Results.NotFound();
            if (!await HasProjectAccessAsync(conn, ctx, projectId))
                return AccessForbidden();

            var itemIds = await GetProjectItemIdsAsync(conn, projectId);
            var zip = await BuildZipAsync(conn, itemIds, ext);
            if (zip is null)
                return Results.BadRequest("No attachments match the selected extensions.");

            return Results.File(TempFiles.OpenDeleteOnClose(zip), "application/zip", ZipFileName(await ProjectNameAsync(conn, projectId), date));
        });
    }

    // The archive is named after what it was downloaded from -- the item's record name with
    // its revision ("5(Assembly).A", as in its file names) or the project's name
    // -- and the day as yyyy-MM-dd, so several downloads do not all arrive as
    // "dokumentacja.zip" and get mixed up, and they sort by date. The day comes from the browser
    // ("date", the user's own time zone); anything not shaped yyyy-MM-dd is replaced by the
    // server's. Characters Windows does not allow in a file name become "-".
    private static string ZipFileName(string? baseName, string? date)
    {
        var day = date is not null && System.Text.RegularExpressions.Regex.IsMatch(date, @"^\d{4}-\d{2}-\d{2}$")
            ? date
            : DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var name = string.IsNullOrWhiteSpace(baseName) ? "documentation" : baseName.Trim();
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }).ToHashSet();
        string Clean(string s) => new string(s.Select(c => invalid.Contains(c) || char.IsControl(c) ? '-' : c).ToArray()).Trim();
        return $"{Clean(name)} {Clean(day)}.zip";
    }

    private static async Task<string?> ItemRecordNameAsync(NpgsqlConnection conn, Guid id)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT item_number, item_number_prefix, item_number_digits, item_number_with_name, file_name, revision_number
            FROM items WHERE id = @id;
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;
        // The same as the item's CAD file names: record name and revision, "5(Assembly).A".
        var recordName = ItemNumbering.RecordName(
            reader.IsDBNull(0) ? null : reader.GetInt32(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetInt32(2),
            reader.IsDBNull(3) ? null : reader.GetBoolean(3),
            reader.GetString(4));
        return reader.IsDBNull(5) ? recordName : $"{recordName}.{RevisionLabeling.Label(reader.GetInt32(5))}";
    }

    private static async Task<string?> ProjectNameAsync(NpgsqlConnection conn, Guid projectId)
    {
        await using var cmd = new NpgsqlCommand("SELECT name FROM projects WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", projectId);
        return await cmd.ExecuteScalarAsync() as string;
    }

    private static IResult AccessForbidden() =>
        Results.Text("You do not have access to this project.", statusCode: StatusCodes.Status403Forbidden);

    private static async Task<bool> HasProjectAccessAsync(NpgsqlConnection conn, HttpContext ctx, Guid projectId)
    {
        var user = (CurrentUser)ctx.Items["CurrentUser"]!;
        if (user.Role == "admin") return true;

        await using var cmd = new NpgsqlCommand(
            "SELECT 1 FROM project_users WHERE project_id = @projectId AND user_id = @userId;", conn);
        cmd.Parameters.AddWithValue("projectId", projectId);
        cmd.Parameters.AddWithValue("userId", user.Id);
        return await cmd.ExecuteScalarAsync() is not null;
    }

    private static async Task<bool> ProjectExistsAsync(NpgsqlConnection conn, Guid projectId)
    {
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM projects WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", projectId);
        return await cmd.ExecuteScalarAsync() is not null;
    }

    private static async Task<bool> ItemExistsAsync(NpgsqlConnection conn, Guid id)
    {
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM items WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync() is not null;
    }

    // Element sam + wszyscy jego potomkowie w strukturze (item_relations) — dla Części
    // (liścia) to po prostu on sam; dla Folderu/Złożenia całe poddrzewo.
    private static async Task<List<Guid>> GetSelfAndDescendantIdsAsync(NpgsqlConnection conn, Guid id)
    {
        const string sql = """
            WITH RECURSIVE descendants AS (
                SELECT @id::uuid AS item_id
                UNION
                SELECT ir.child_id FROM item_relations ir
                JOIN descendants d ON ir.parent_id = d.item_id
            )
            SELECT item_id FROM descendants;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);

        var result = new List<Guid>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result.Add(reader.GetGuid(0));
        return result;
    }

    // Wszystkie elementy "mieszkające" w danym projekcie (project_id), niezależnie od tego,
    // czy są w strukturze drzewa, czy nie — to najszersze, najprostsze rozumienie "elementów
    // podpiętych pod projekt".
    private static async Task<List<Guid>> GetProjectItemIdsAsync(NpgsqlConnection conn, Guid projectId)
    {
        const string sql = "SELECT id FROM items WHERE project_id = @projectId;";
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("projectId", projectId);

        var result = new List<Guid>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result.Add(reader.GetGuid(0));
        return result;
    }

    private static async Task<List<string>> GetExtensionsAsync(NpgsqlConnection conn, List<Guid> itemIds)
    {
        if (itemIds.Count == 0)
            return new List<string>();

        const string sql = "SELECT file_name FROM item_attachments WHERE item_id = ANY(@ids);";
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("ids", itemIds.ToArray());

        var extensions = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var extension = Path.GetExtension(reader.GetString(0)).TrimStart('.').ToLowerInvariant();
            if (extension.Length > 0)
                extensions.Add(extension);
        }
        return extensions.ToList();
    }

    // Zwraca bajty gotowego ZIP-a albo null, jeśli nie znaleziono żadnego pasującego pliku
    // (pusty "ext" = wszystkie rozszerzenia). Wszystkie pliki leżą w jednym katalogu
    // archiwum; powtórzona nazwa dostaje " (2)", więc nic się nie nadpisuje.
    // Zwraca ścieżkę gotowego archiwum w katalogu tymczasowym (zob. TempFiles) albo null, gdy nic
    // nie pasowało do filtra. Wywołujący wysyła je strumieniem, który usuwa plik po wysłaniu.
    // "extraFiles" (np. CSV z BOM-em) trafiają do korzenia archiwum, przed załącznikami.
    private static async Task<string?> BuildZipAsync(NpgsqlConnection conn, List<Guid> itemIds, string[]? extensionFilter,
        List<(string Name, byte[] Bytes)>? extraFiles = null)
    {
        extraFiles ??= new List<(string Name, byte[] Bytes)>();
        if (itemIds.Count == 0 && extraFiles.Count == 0)
            return null;

        const string sql = """
            SELECT ia.id, ia.file_name
            FROM item_attachments ia
            JOIN items i ON i.id = ia.item_id
            WHERE ia.item_id = ANY(@ids)
            ORDER BY i.item_number NULLS LAST, i.file_name, ia.file_name;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("ids", itemIds.ToArray());

        var wantedExtensions = extensionFilter is { Length: > 0 }
            ? extensionFilter.Select(e => e.TrimStart('.').ToLowerInvariant()).ToHashSet()
            : null;

        var zipPath = TempFiles.NewPath("pdm_docs", ".zip");
        var wroteAny = false;
        var missing = new List<string>();
        var damaged = new List<string>();
        try
        {
            await using (var zipFile = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous))
            using (var archive = new ZipArchive(zipFile, ZipArchiveMode.Create))
            {
                var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var (name, bytes) in extraFiles)
                {
                    var extraEntry = archive.CreateEntry(MakeUniqueEntryName(SanitizeSegment(name), usedEntryNames), CompressionLevel.Fastest);
                    await using var extraStream = extraEntry.Open();
                    await extraStream.WriteAsync(bytes);
                    wroteAny = true;
                }

                var attachments = new List<(Guid Id, string FileName)>();
                await using (var reader = await cmd.ExecuteReaderAsync())
                    while (await reader.ReadAsync())
                        attachments.Add((reader.GetGuid(0), reader.GetString(1)));

                foreach (var (attachmentId, attachmentFileName) in attachments)
                {
                    var extension = Path.GetExtension(attachmentFileName).TrimStart('.').ToLowerInvariant();
                    if (wantedExtensions is not null && !wantedExtensions.Contains(extension))
                        continue;
                    // Looked at and opened before its entry is made: a file that is gone from the
                    // storage, or is no longer the one that was saved, is listed instead (below).
                    // Null: deleted or replaced since the list was read.
                    if (await RecordedFile.AttachmentAsync(conn, attachmentId) is not { } attachment
                        || attachment.State is StoredState.Missing or StoredState.Unreadable)
                    {
                        missing.Add(attachmentFileName);
                        continue;
                    }
                    if (attachment.State == StoredState.Damaged)
                    {
                        damaged.Add(attachmentFileName);
                        continue;
                    }
                    FileStream fileStream;
                    try { fileStream = File.OpenRead(attachment.File.Path); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        missing.Add(attachmentFileName);
                        continue;
                    }
                    await using var closeFile = fileStream;

                    // Everything on one level: the files the CAD add-ons upload already carry the
                    // record name ("13(Assem1).A.pdf"), and a folder per item made people dig.
                    // Two attachments with the same name get " (2)" (MakeUniqueEntryName).
                    var entryName = MakeUniqueEntryName(SanitizeSegment(attachmentFileName), usedEntryNames);

                    var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
                    await using var entryStream = entry.Open();
                    await fileStream.CopyToAsync(entryStream);
                    wroteAny = true;
                }

                // Documentation goes out to a workshop or a client: an archive that lacks files must
                // not look complete.
                async Task NoteAsync(string name, string text, List<string> files)
                {
                    if (files.Count == 0)
                        return;
                    var note = archive.CreateEntry(MakeUniqueEntryName(name, usedEntryNames), CompressionLevel.Fastest);
                    await using var writer = new StreamWriter(note.Open(), new System.Text.UTF8Encoding(true));
                    await writer.WriteAsync($"{text}\r\nso they are not in this archive:\r\n\r\n" + string.Concat(files.Select(file => $"- {file}\r\n")));
                    wroteAny = true;
                }
                await NoteAsync("MISSING FILES.txt", "These attachments are in EasyPDM, but their files could not be read from the server's storage,", missing);
                await NoteAsync("DAMAGED FILES.txt", "The files of these attachments in the server's storage are damaged (not what was saved),", damaged);
            }
        }
        catch
        {
            TempFiles.TryDelete(zipPath);
            throw;
        }

        if (!wroteAny)
        {
            TempFiles.TryDelete(zipPath);
            return null;
        }
        return zipPath;
    }

    private static string SanitizeSegment(string segment) => segment.Replace('/', '-').Replace('\\', '-').Trim();

    private static string MakeUniqueEntryName(string entryName, HashSet<string> used)
    {
        if (used.Add(entryName))
            return entryName;

        var extension = Path.GetExtension(entryName);
        var withoutExtension = entryName[..^extension.Length];
        var counter = 2;
        string candidate;
        do
        {
            candidate = $"{withoutExtension} ({counter}){extension}";
            counter++;
        } while (!used.Add(candidate));
        return candidate;
    }
}
