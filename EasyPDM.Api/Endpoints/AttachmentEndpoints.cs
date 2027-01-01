using System.Security.Cryptography;
using Npgsql;

// Załączniki — pliki dograne "z zewnątrz" (np. pliki CAD) do Części/Złożenia/Pliku.
// W odróżnieniu od struktury (item_relations) załącznik NIE jest osobnym elementem
// w drzewku: nie ma item_type, nie pokazuje się po lewej stronie i nie da się go
// stamtąd usunąć — zarządza się nim wyłącznie z panelu właściwości po prawej.
static class AttachmentEndpoints
{
    // A plain attachment sent again because its confirmation got lost, or because its stored file
    // went bad (RecordedFile.TakeAsync).
    private static async Task<string?> SameAttachmentAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, string fileName, string hash, int? revisionNumber,
        IncomingFile incoming, StorageSettings storage)
    {
        var matches = new List<(string, RecordedFile)>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT id, file_path FROM item_attachments
            WHERE item_id = @item AND preview_role IS NULL AND file_name = @name AND file_hash = @hash
              AND revision_number IS NOT DISTINCT FROM @revision
            ORDER BY uploaded_at, id;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("item", itemId);
            cmd.Parameters.AddWithValue("name", fileName);
            cmd.Parameters.AddWithValue("hash", hash);
            cmd.Parameters.Add(new NpgsqlParameter("revision", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)revisionNumber ?? DBNull.Value });
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                matches.Add((reader.GetGuid(0).ToString(), new(reader.GetString(1), fileName, hash, incoming.Length)));
        }
        return await RecordedFile.TakeAsync(matches, incoming, storage);
    }

    // Załączniki dotyczą tylko Części/Złożenia/Pliku — Folder ma już swój sposób
    // (podpięcie pliku jako elementu podrzędnego w strukturze).
    private static bool AcceptsAttachments(string itemType) => itemType != "folder";

    public static void MapAttachmentEndpoints(this WebApplication app, string connectionString, StorageSettings storage, UploadPolicy uploads)
    {
        // GET /api/items/{itemId}/attachments — odczyt, świadomie otwarty dla KAŻDEGO
        // zalogowanego użytkownika (zob. GET /api/items), bez sprawdzenia dostępu do projektu.
        app.MapGet("/api/items/{itemId:guid}/attachments", async (Guid itemId, HttpContext ctx) =>
        {
            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, itemId);
            if (info is null)
                return Results.NotFound();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            var sql = $"""
                SELECT a.id, a.file_name, a.file_size, a.uploaded_at, a.preview_role, a.revision_number,
                       {UserNames.FullNameSql("u")}, a.file_hash
                FROM item_attachments a
                LEFT JOIN users u ON u.id = a.uploaded_by
                WHERE a.item_id = @itemId
                ORDER BY a.uploaded_at;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("itemId", itemId);

            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new
                {
                    id = reader.GetGuid(0),
                    fileName = reader.GetString(1),
                    fileSize = reader.IsDBNull(2) ? (long?)null : reader.GetInt64(2),
                    uploadedAt = reader.IsDBNull(3) ? (DateTime?)null : reader.GetDateTime(3),
                    role = reader.IsDBNull(4) ? null : reader.GetString(4),
                    revisionNumber = reader.IsDBNull(5) ? (int?)null : reader.GetInt32(5),
                    revisionLabel = reader.IsDBNull(5) ? null : RevisionLabeling.Label(reader.GetInt32(5)),
                    uploadedBy = reader.IsDBNull(6) ? null : reader.GetString(6),
                    // Changes whenever the stored file does -- also when the server rewrites it
                    // in place, as the drawing stamp does on review and release -- so the web
                    // app can put it in the file's URL and its PDF preview reloads.
                    version = reader.IsDBNull(7) ? null : reader.GetString(7)
                });
            }

            return Results.Ok(result);
        });

        // POST /api/items/{itemId}/attachments   multipart/form-data: file (wymagany)
        app.MapPost("/api/items/{itemId:guid}/attachments", async (Guid itemId, HttpRequest request, HttpContext ctx) =>
        {
            if (!request.HasFormContentType)
                return Results.BadRequest("Expected multipart/form-data.");

            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
                return Results.BadRequest("No file in the 'file' field.");
            if (uploads.Check(file) is { } refused)
                return refused;

            var role = form["role"].ToString();
            if (role == "") role = null;
            if (role is not null && role is not ("pdf" or "step" or "cad" or "drawing" or "image" or "mesh"))
                return Results.BadRequest("Field 'role' must be 'pdf', 'step', 'cad', 'drawing', 'image', 'mesh' or empty.");

            // The 3D view reads GLB only. An STL is turned into one below (StlToGlb.cs), for CAD
            // programs that can save STL but not glTF; anything else would be stored and never shown.
            if (role == "mesh" && !IsGlb(FilenameSanitizing.Leaf(file.FileName)) && !StlToGlb.LooksLikeStl(FilenameSanitizing.Leaf(file.FileName)))
                return Results.BadRequest("A 'mesh' attachment must be a .glb or .stl file.");

            // Which EasyPDM sheet a drawing PDF was exported from (sent by the CAD macros); the
            // release stamp needs it to find the APPROVED BY field (DrawingStamp.cs). Anything
            // else -- another value, or on a non-PDF -- is simply not recorded.
            var sheetLayout = form["sheetLayout"].ToString();
            if (role != "pdf" || !DrawingStamp.IsKnownLayout(sheetLayout))
                sheetLayout = null;

            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, itemId);
            if (info is null)
                return Results.NotFound("The item does not exist.");

            // The file the item is about: the model, or of a drawing that is an item the drawing itself.
            // Its versions are recorded, with the stamp a CAD client wrote into the file
            // (CadVersionEndpoints.cs); the stamp is kept only in a plain form.
            var isMainFile = role == "cad" || (role == "drawing" && info.Value.ItemType == "drawing");
            var contentVersion = isMainFile ? CadVersionEndpoints.CleanContentVersion("cad", form["contentVersion"].ToString()) : null;

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            if (!AcceptsAttachments(info.Value.ItemType))
                return Results.BadRequest("This item type does not take attachments.");
            if (ItemEndpoints.IsLocked(info.Value.ItemType, info.Value.Status))
                return AddOnlyInProgress();
            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!ItemEndpoints.CanEditOwnerLocked(user.Id, info.Value.OwnerId, info.Value.OwnerLocked))
                return ItemEndpoints.OwnerLockedForbidden();

            var attachmentId = Guid.NewGuid();
            var storedFileName = FilenameSanitizing.Leaf(file.FileName);
            var extension = FilenameSanitizing.StoredExtension(file.FileName);
            var attachmentDir = Path.Combine(storage.Path, "attachments", itemId.ToString());
            var storedPath = Path.Combine(attachmentDir, $"{attachmentId}{extension}");

            using var incoming = await IncomingFile.ReceiveAsync(storage, file);

            if (role == "mesh")
            {
                if (await PrepareMeshAsync(incoming, storedFileName) is not { } meshName)
                    return Results.BadRequest("The STL file holds no triangles that could be read.");
                storedFileName = meshName;
                storedPath = Path.ChangeExtension(storedPath, ".glb");
            }
            var storedSize = incoming.Length;
            var hash = await incoming.HashAsync();

            const string insertSql = """
                INSERT INTO item_attachments (id, item_id, file_name, file_path, file_hash, file_size, uploaded_at, uploaded_by, preview_role, revision_number, sheet_layout, content_version)
                VALUES (@id, @itemId, @fileName, @filePath, @hash, @size, now(), @uploadedBy, @role, @revisionNumber, @sheetLayout, @contentVersion);
                """;
            List<string> replaced;
            try
            {
                await using var tx = await conn.BeginTransactionAsync();
                // A long upload may end after the item went to review.
                var (refusedNow, revisionNumber) = await ItemEndpoints.LockForEditAsync(conn, tx, itemId, user.Id, AddOnlyInProgress);
                if (refusedNow is not null)
                    return refusedNow;
                // A plain attachment the item has already.
                // With a role the new file replaces the old one anyway.
                if (role is null && await SameAttachmentAsync(conn, tx, itemId, storedFileName, hash, revisionNumber, incoming, storage) is { } same)
                    return Results.Ok(new { id = same, fileName = storedFileName, role });
                await incoming.MoveToAsync(storedPath);
                replaced = await ReplaceExistingRoleAttachmentAsync(conn, tx, itemId, role, storedFileName, revisionNumber, user.Id, hash, storedPath);

                await using var insertCmd = new NpgsqlCommand(insertSql, conn, tx);
                insertCmd.Parameters.AddWithValue("id", attachmentId);
                insertCmd.Parameters.AddWithValue("itemId", itemId);
                insertCmd.Parameters.AddWithValue("fileName", storedFileName);
                insertCmd.Parameters.AddWithValue("filePath", storedPath);
                insertCmd.Parameters.AddWithValue("hash", hash);
                insertCmd.Parameters.AddWithValue("uploadedBy", user.Id);
                insertCmd.Parameters.AddWithValue("size", storedSize);
                insertCmd.Parameters.AddWithValue("role", (object?)role ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("revisionNumber", (object?)revisionNumber ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("sheetLayout", (object?)sheetLayout ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("contentVersion", (object?)contentVersion ?? DBNull.Value);
                await insertCmd.ExecuteNonQueryAsync();
                if (isMainFile)
                    await CadVersionEndpoints.RecordAsync(conn, tx, itemId, attachmentId, FilenameSanitizing.Leaf(file.FileName), contentVersion, hash, revisionNumber, user.Id);
                await LogAttachmentHistoryAsync(conn, tx, itemId, storedFileName, "added", user.Id);
                await tx.CommitAsync();
            }
            catch (Exception e)
            {
                StoredFiles.Undo(storedPath, e);
                throw;
            }
            DeleteStoredFiles(replaced, storedPath);

            return Results.Created($"/api/attachments/{attachmentId}", new { id = attachmentId, fileName = storedFileName, role });
        });

        // POST /api/items/{itemId}/attachments/register   body: { "filePath": "..." }
        // Rejestruje JUŻ ISTNIEJĄCY plik w magazynie jako załącznik, BEZ kopiowania —
        // używane, gdy klient (np. makro FreeCAD) i serwer współdzielą ten sam dysk/magazyn:
        // plik już fizycznie leży w storageRoot, więc nie ma sensu przesyłać go drugi raz
        // przez HTTP. Ze względu na brak autoryzacji w API akceptowane są WYŁĄCZNIE ścieżki
        // leżące wewnątrz skonfigurowanego StorageRoot — inaczej dowolny wywołujący mógłby
        // "podpiąć" jako załącznik dowolny plik z dysku serwera.
        app.MapPost("/api/items/{itemId:guid}/attachments/register", async (Guid itemId, RegisterAttachmentRequest body, HttpContext ctx) =>
        {
            if (body.Role is not null && body.Role is not ("pdf" or "step" or "cad" or "drawing" or "image" or "mesh"))
                return Results.BadRequest("Field 'role' must be 'pdf', 'step', 'cad', 'drawing', 'image', 'mesh' or empty.");

            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, itemId);
            if (info is null)
                return Results.NotFound("The item does not exist.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();

            if (!AcceptsAttachments(info.Value.ItemType))
                return Results.BadRequest("This item type does not take attachments.");
            if (ItemEndpoints.IsLocked(info.Value.ItemType, info.Value.Status))
                return AddOnlyInProgress();
            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!ItemEndpoints.CanEditOwnerLocked(user.Id, info.Value.OwnerId, info.Value.OwnerLocked))
                return ItemEndpoints.OwnerLockedForbidden();

            string fullPath;
            string storageRootFull;
            try
            {
                fullPath = Path.GetFullPath(body.FilePath);
                storageRootFull = Path.GetFullPath(storage.Path);
            }
            catch (ArgumentException)
            {
                return Results.BadRequest("Invalid file path.");
            }

            if (!fullPath.StartsWith(storageRootFull + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return Results.BadRequest("The path must be inside the server's file storage.");

            await storage.EnsureAvailableAsync();
            // By the names on the disk: Windows finds the same file under several (another case,
            // "MODEL~1.STE", "model.step::$DATA"), and each would pass for a file nobody has yet.
            if (StoragePaths.AsOnDisk(storageRootFull, fullPath) is not { } onDisk)
                return Results.NotFound("No file exists at the given path.");
            fullPath = onDisk;
            if (StoredFiles.IsInternal(storageRootFull, fullPath))
                return Results.BadRequest("This file belongs to the storage itself.");

            if (body.Role == "mesh" && !IsGlb(fullPath))
                return Results.BadRequest("A 'mesh' attachment must be a .glb file.");

            var attachmentId = Guid.NewGuid();
            var fileName = Path.GetFileName(fullPath);
            var fileSize = new FileInfo(fullPath).Length;

            string hash;
            using (var sha256 = SHA256.Create())
            await using (var readStream = File.OpenRead(fullPath))
            {
                hash = Convert.ToHexString(await sha256.ComputeHashAsync(readStream));
            }

            await using var tx = await conn.BeginTransactionAsync();
            var (refused, revisionNumber) = await ItemEndpoints.LockForEditAsync(conn, tx, itemId, user.Id, AddOnlyInProgress);
            if (refused is not null)
                return refused;
            var replaced = await ReplaceExistingRoleAttachmentAsync(conn, tx, itemId, body.Role, fileName, revisionNumber, user.Id, hash, fullPath);
            await FileVersions.ForgetOverwrittenAsync(conn, tx, itemId, fullPath);
            // After the replacing, so that a macro can register its file again. Deleting an
            // attachment deletes its file, so one that is something else's must not become one.
            if (await StoragePaths.IsNamedAsync(conn, tx, fullPath))
                return Results.Conflict("This file already belongs to something else in EasyPDM.");

            const string insertSql = """
                INSERT INTO item_attachments (id, item_id, file_name, file_path, file_hash, file_size, uploaded_at, uploaded_by, preview_role, revision_number)
                VALUES (@id, @itemId, @fileName, @filePath, @hash, @size, now(), @uploadedBy, @role, @revisionNumber);
                """;
            await using var insertCmd = new NpgsqlCommand(insertSql, conn, tx);
            insertCmd.Parameters.AddWithValue("id", attachmentId);
            insertCmd.Parameters.AddWithValue("itemId", itemId);
            insertCmd.Parameters.AddWithValue("fileName", fileName);
            insertCmd.Parameters.AddWithValue("filePath", fullPath);
            insertCmd.Parameters.AddWithValue("hash", hash);
            insertCmd.Parameters.AddWithValue("uploadedBy", user.Id);
            insertCmd.Parameters.AddWithValue("size", fileSize);
            insertCmd.Parameters.AddWithValue("role", (object?)body.Role ?? DBNull.Value);
            insertCmd.Parameters.AddWithValue("revisionNumber", (object?)revisionNumber ?? DBNull.Value);
            await insertCmd.ExecuteNonQueryAsync();
            if (body.Role == "cad")
                await CadVersionEndpoints.RecordAsync(conn, tx, itemId, attachmentId, fileName,
                    CadVersionEndpoints.CleanContentVersion(body.Role, body.ContentVersion), hash, revisionNumber, user.Id);

            await LogAttachmentHistoryAsync(conn, tx, itemId, fileName, "added", user.Id);
            await tx.CommitAsync();
            DeleteStoredFiles(replaced, fullPath);

            return Results.Created($"/api/attachments/{attachmentId}", new { id = attachmentId, fileName, role = body.Role });
        });

        // GET /api/attachments/{id}/file — pobranie załącznika, świadomie otwarte dla
        // KAŻDEGO zalogowanego użytkownika (zob. GET /api/items), bez sprawdzenia dostępu
        // do projektu.
        app.MapGet("/api/attachments/{id:guid}/file", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (await RecordedFile.AttachmentAsync(conn, id) is not { } attachment)
                return Results.NotFound();
            if (await StoredFiles.RefuseAsync(storage, attachment.State) is { } refused)
                return refused;

            // The same URL can serve another file: an upload of the same revision replaces it, and
            // the drawing stamp rewrites the PDF on review and release. Browsers may otherwise keep
            // the old copy on their own heuristics; "no-cache" makes them ask first, and the file's
            // modification time answers with a 304 when nothing changed.
            ctx.Response.Headers.CacheControl = "no-cache";
            if (attachment.Role == "mesh" && AcceptsGzip(ctx.Request))
                return await SendGzippedAsync(ctx, attachment.File.Path, attachment.File.Name);
            return StoredFiles.Send(attachment.File);
        });

        // DELETE /api/attachments/{id}
        app.MapDelete("/api/attachments/{id:guid}", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            string filePath;
            Guid itemId;
            string fileName;
            string itemType;
            string? status;
            Guid? ownerId;
            bool ownerLocked;
            Guid? projectId;   // null: an item in no project
            string? role;
            await using (var selectCmd = new NpgsqlCommand(
                """
                SELECT ia.file_path, ia.item_id, ia.file_name, i.item_type, i.status, i.owner_id, i.owner_locked, i.project_id, ia.preview_role
                FROM item_attachments ia JOIN items i ON i.id = ia.item_id WHERE ia.id = @id;
                """, conn))
            {
                selectCmd.Parameters.AddWithValue("id", id);
                await using var reader = await selectCmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return Results.NotFound();

                filePath = reader.GetString(0);
                itemId = reader.GetGuid(1);
                fileName = reader.GetString(2);
                itemType = reader.GetString(3);
                status = reader.IsDBNull(4) ? null : reader.GetString(4);
                ownerId = reader.IsDBNull(5) ? (Guid?)null : reader.GetGuid(5);
                ownerLocked = reader.GetBoolean(6);
                projectId = reader.IsDBNull(7) ? null : reader.GetGuid(7);
                role = reader.IsDBNull(8) ? null : reader.GetString(8);
            }

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, projectId))
                return ItemEndpoints.ProjectAccessForbidden();

            if (ItemEndpoints.IsLocked(itemType, status))
                return RemoveOnlyInProgress();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!ItemEndpoints.CanEditOwnerLocked(user.Id, ownerId, ownerLocked))
                return ItemEndpoints.OwnerLockedForbidden();
            var userId = user.Id;

            var files = new List<string> { filePath };
            await using var tx = await conn.BeginTransactionAsync();
            if ((await ItemEndpoints.LockForEditAsync(conn, tx, itemId, user.Id, RemoveOnlyInProgress)).Refused is { } refusedNow)
                return refusedNow;
            var (kept, dropped) = await FileVersions.KeepAsync(conn, tx, [id], null, null, user.Id);
            files.RemoveAll(kept.Contains);
            files.AddRange(dropped);
            await using (var deleteCmd = new NpgsqlCommand("DELETE FROM item_attachments WHERE id = @id;", conn, tx))
            {
                deleteCmd.Parameters.AddWithValue("id", id);
                // Replaced or deleted since: what stands there now -- a new STEP, with its picture and
                // its mesh -- is not what this request is about.
                if (await deleteCmd.ExecuteNonQueryAsync() == 0)
                    return Results.NotFound();
            }

            await LogAttachmentHistoryAsync(conn, tx, itemId, fileName, "removed", userId);

            // Zrzut modelu (rola "image") istnieje WYŁĄCZNIE po to, żeby pokazać ten model —
            // powstaje razem ze STEP-em przy wysyłce z CAD-a i bez niego nie ma czego
            // przedstawiać. Usuwany razem, inaczej zostawałby w bazie i w magazynie obrazek,
            // którego nic już nie wyświetla ani nie da się z niczym powiązać.
            // The same goes for the mesh of the 3D view ("mesh"): made from the same model at the
            // same upload, and nothing to show without it.
            if (role == "step")
            {
                files.AddRange(await DeleteAttachmentsAsync(conn, tx, itemId, "image", null, userId));
                files.AddRange(await DeleteAttachmentsAsync(conn, tx, itemId, "mesh", null, userId));
            }
            await tx.CommitAsync();
            DeleteStoredFiles(files, keepPath: null);

            return Results.Ok();
        });
    }

    // "pdf"/"step" to sloty JEDEN-załącznik-na-rolę (w odróżnieniu od "cad", które się
    // kumuluje — patrz komentarz w attachments-panel.tsx) — nowy zastępuje poprzedni.
    // Do niedawna to zastępowanie robił WYŁĄCZNIE frontend webowy (usuwał stary przed
    // wysłaniem nowego), więc każdy inny wywołujący tego endpointu (makra FreeCAD/
    // SolidWorks, wysyłające PDF/STEP bezpośrednio przez API) omijał to całkowicie —
    // stary załącznik zostawał w bazie I na dysku, niewidoczny w UI (RoleSlot pokazuje
    // tylko jeden, znaleziony przez .find()), ale zajmujący miejsce na zawsze. Wymuszone
    // tutaj, więc działa identycznie niezależnie od tego, kto woła ten endpoint.
    //
    // "cad"/"drawing" się kumulują, ale tylko między REWIZJAMI: makra nazywają plik
    // "numer (nazwa).REWIZJA.rozszerzenie", więc ta sama nazwa to ta sama rewizja wysłana
    // jeszcze raz -- i ona ma zastąpić poprzedni wpis, nie dołożyć kolejny. Bez tego każda
    // ponowna wysyłka rewizji A dokładała wiersz "…A.FCStd" (zgłoszone z praktyki: trzy
    // takie same w panelu), a przy wspólnym magazynie wszystkie wskazywały TEN SAM plik na
    // dysku, więc usunięcie jednego z nich kasowało plik spod pozostałych.
    //
    // An item whose CAD files have no revision in their name (migration 106) sends revision B as
    // "C0005.SLDPRT" again, so the name alone does not say that it is the same revision: the file
    // of a released one must stay. Rows from before revisions were recorded (NULL) go by the name.
    //
    // The names are compared without case: on Windows "…A.sldprt" and "…A.SLDPRT" are the same
    // file, and SolidWorks reports one or the other depending on where the path came from (the
    // part itself, or the assembly it was sent with), which left two copies of revision A.
    //
    // Only the rows go here, in the caller's transaction together with the new row. The files are
    // returned, to be deleted once that is committed: when saving the new attachment failed, the
    // old one used to be gone already, row and file. The caller holds the item (LockForEditAsync),
    // so two uploads to one slot take turns and the second replaces the first.
    private static async Task<List<string>> ReplaceExistingRoleAttachmentAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, string? role, string fileName, int? revision, Guid userId, string newHash, string newPath)
    {
        // "image" dochodzi do jednoslotowych: zrzut przedstawia BIEŻĄCĄ postać modelu, więc
        // kolejna wysyłka ma go zastąpić, a nie odkładać obok (inaczej każdy upload zostawiałby
        // nieosiągalny plik na dysku -- RoleSlot i podgląd biorą pierwszy znaleziony).
        // "mesh" likewise: the GLB of the 3D view depicts the current model.
        if (role is "pdf" or "step" or "image" or "mesh")
            return await DeleteAttachmentsAsync(conn, tx, itemId, role, null, userId);
        if (role is "cad" or "drawing")
            return await DeleteAttachmentsAsync(conn, tx, itemId, role, fileName, userId, newHash, newPath, revision: revision);
        // An ordinary attachment replaces its namesake only where that one is kept as a version.
        if (role is null && (await FileVersions.GetSettingAsync(conn, tx)).Keep)
            return await DeleteAttachmentsAsync(conn, tx, itemId, null, fileName, userId, newHash, newPath, revision: revision);
        return [];
    }

    // The 3D view's mesh goes out gzipped: its quantized integers shrink by about half again, and
    // the browser unpacks it before the viewer sees a byte. Compressed on each download with the
    // fastest level -- a few MB take milliseconds -- rather than kept as a second file that every
    // way of deleting an attachment would have to remember. A browser that has the current copy
    // gets a 304 first, as Results.File gives every other attachment.
    private static bool AcceptsGzip(HttpRequest request) =>
        request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase);

    private static async Task<IResult> SendGzippedAsync(HttpContext ctx, string path, string fileName)
    {
        var modified = File.GetLastWriteTimeUtc(path);
        var lastModified = new DateTimeOffset(modified.Ticks - modified.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        if (ctx.Request.GetTypedHeaders().IfModifiedSince is DateTimeOffset since && lastModified <= since)
            return Results.StatusCode(StatusCodes.Status304NotModified);

        var response = ctx.Response;
        response.ContentType = "model/gltf-binary";
        response.Headers.ContentEncoding = "gzip";
        response.Headers.Vary = "Accept-Encoding";
        response.GetTypedHeaders().LastModified = lastModified;
        response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { FileName = fileName }.ToString();
        await using (var gzip = new System.IO.Compression.GZipStream(response.Body, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        await using (var source = File.OpenRead(path))
            await source.CopyToAsync(gzip);
        return Results.Empty;
    }

    private static IResult AddOnlyInProgress() => Results.BadRequest("Attachments can only be added while the item is In progress.");
    private static IResult RemoveOnlyInProgress() => Results.BadRequest("Attachments can only be removed while the item is In progress.");

    // An STL mesh becomes a GLB of the same name. The mesh of the 3D view is also made smaller once,
    // here, rather than by every add-on (GlbQuantizer.cs); a file it cannot improve is kept as sent.
    // Returns the name to store it under, null when the STL cannot be read.
    internal static async Task<string?> PrepareMeshAsync(IncomingFile incoming, string fileName)
    {
        if (StlToGlb.LooksLikeStl(fileName))
        {
            if (StlToGlb.Convert(await incoming.ReadAllBytesAsync()) is not { } glb)
                return null;
            await incoming.ReplaceAsync(glb);
        }
        if (GlbQuantizer.TryQuantize(await incoming.ReadAllBytesAsync()) is { } smaller)
            await incoming.ReplaceAsync(smaller);
        return Path.ChangeExtension(fileName, ".glb");
    }

    internal static bool IsGlb(string fileName) =>
        string.Equals(Path.GetExtension(fileName), ".glb", StringComparison.OrdinalIgnoreCase);

    // Removes the item's attachments of one role -- those of one name when `fileName` is given, and of
    // one revision when `revision` is --
    // and says so in the history. Of ordinary attachments (no role) only the newest: those of one name
    // may be different documents, put side by side while versions were not kept.
    // Returns where their files are (see ReplaceExistingRole...).
    // Used for replacing, and for the picture and the mesh that go with a deleted STEP. CAD files kept
    // as earlier versions (FileVersions.cs) are not among the returned ones.
    internal static async Task<List<string>> DeleteAttachmentsAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, string? role, string? fileName, Guid userId,
        string? newHash = null, string? newPath = null, bool keepAlways = false, int? revision = null)
    {
        var ids = new List<Guid>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT id FROM item_attachments
            WHERE item_id = @itemId AND preview_role IS NOT DISTINCT FROM @role::text
              AND (@fileName::text IS NULL OR fold_case(file_name) = fold_case(@fileName))
              AND (@revision::int IS NULL OR revision_number IS NULL OR revision_number = @revision)
            ORDER BY uploaded_at DESC, id
            LIMIT CASE WHEN @role::text IS NULL THEN 1 END;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("itemId", itemId);
            cmd.Parameters.Add(new NpgsqlParameter("role", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)role ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("fileName", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)fileName ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("revision", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)revision ?? DBNull.Value });
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                ids.Add(reader.GetGuid(0));
        }
        var (kept, dropped) = await FileVersions.KeepAsync(conn, tx, ids.ToArray(), newHash, newPath, userId, keepAlways);

        var removed = new List<(string FileName, string FilePath)>();
        await using (var cmd = new NpgsqlCommand("""
            DELETE FROM item_attachments WHERE id = ANY(@ids) RETURNING file_name, file_path;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("ids", ids.ToArray());
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                removed.Add((reader.GetString(0), reader.GetString(1)));
        }
        // Several rows of one name are one entry: they were the same file sent again.
        foreach (var name in fileName is not null && removed.Count > 0 ? [fileName] : removed.Select(r => r.FileName))
            await LogAttachmentHistoryAsync(conn, tx, itemId, name, "removed", userId);
        return removed.Select(r => r.FilePath).Where(path => !kept.Contains(path)).Concat(dropped).Distinct().ToList();
    }

    // After the commit. keepPath is where the NEW file lies: with /register the macro copies it
    // over the old one, so the old row goes but the file must stay.
    internal static void DeleteStoredFiles(List<string> paths, string? keepPath)
    {
        foreach (var path in paths)
        {
            if (keepPath is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(keepPath), StringComparison.Ordinal))
                continue;
            StoredFiles.Delete(path);
        }
    }

    // Wpis do panelu "Historia" Części/Złożenia — osobna tabela, bo usunięty załącznik
    // znika z item_attachments, więc samo to nie wystarczy do zachowania śladu kto/kiedy.
    internal static async Task LogAttachmentHistoryAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, string fileName, string action, Guid userId)
    {
        const string sql = """
            INSERT INTO item_attachment_history (item_id, file_name, action, user_id)
            VALUES (@itemId, @fileName, @action, @userId);
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("itemId", itemId);
        cmd.Parameters.AddWithValue("fileName", fileName);
        cmd.Parameters.AddWithValue("action", action);
        cmd.Parameters.AddWithValue("userId", userId);
        await cmd.ExecuteNonQueryAsync();
    }
}

// ContentVersion: the version stamp the SolidWorks macro writes into the file (see
// CadVersionEndpoints), as the "contentVersion" form field of a plain upload.
record RegisterAttachmentRequest(string FilePath, string? Role = null, string? ContentVersion = null);
