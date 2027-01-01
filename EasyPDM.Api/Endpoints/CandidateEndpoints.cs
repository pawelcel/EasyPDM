using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

// Candidates: somebody's own version of an item's CAD file, kept beside the valid one
// (item_candidates, migration 107). It is sent with the "Candidate" switch of a CAD add-on, also
// while another person holds the item or the item is released, because nothing on the item changes.
// The project's lead picks one, and only then does it become the item's file, with its BOM, mass
// and material. Two candidates are never merged: one is taken whole.
//
// An add-on sends it in three steps, so that an upload that broke off is never offered for picking:
//   POST /api/items/{id}/candidates        -> the candidate's id
//   POST /api/candidates/{id}/files        once per file, as POST /api/items/{id}/attachments
//   POST /api/candidates/{id}/submit       with the BOM, the mass, the material and what it is based on
// A person has one candidate per item: submitting a new one replaces their earlier one.
static class CandidateEndpoints
{
    private const int MaxBomLines = 5000;

    private static readonly string[] Roles = ["cad", "drawing", "pdf", "step", "image", "mesh"];

    public static void MapCandidateEndpoints(this WebApplication app, string connectionString, StorageSettings storage, UploadPolicy uploads)
    {
        app.MapPost("/api/items/{itemId:guid}/candidates", async (Guid itemId, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await ItemEndpoints.GetItemTypeAndStatus(conn, null, itemId) is not { } info)
                return Results.NotFound("The item does not exist.");
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, info.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();
            if (info.ItemType is not ("part" or "assembly"))
                return Results.BadRequest("Only parts and assemblies can have candidates.");
            if (info.Status == "anulowana")
                return Results.BadRequest("The item is cancelled.");

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            // What an earlier attempt of the same person left unfinished.
            var leftovers = await DeleteAsync(conn, null, "c.item_id = @item AND c.created_by = @user AND c.submitted_at IS NULL",
                ("item", itemId), ("user", user.Id));
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO item_candidates (item_id, created_by, revision_number) VALUES (@item, @user, @revision) RETURNING id;", conn);
            cmd.Parameters.AddWithValue("item", itemId);
            cmd.Parameters.AddWithValue("user", user.Id);
            cmd.Parameters.AddWithValue("revision", (object?)info.RevisionNumber ?? DBNull.Value);
            var id = (Guid)(await cmd.ExecuteScalarAsync())!;
            foreach (var path in leftovers)
                StoredFiles.Delete(path);
            return Results.Created($"/api/candidates/{id}", new { id });
        });

        // multipart/form-data: file, role, contentVersion?, sheetLayout? -- the fields of an ordinary upload.
        app.MapPost("/api/candidates/{id:guid}/files", async (Guid id, HttpRequest request, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await FindAsync(conn, null, id) is not { } candidate)
                return Results.NotFound();
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, candidate.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();
            if (candidate.CreatedBy != Me(ctx).Id)
                return NotYours();
            if (candidate.Submitted)
                return AlreadySent();

            if (!request.HasFormContentType)
                return Results.BadRequest("Expected multipart/form-data.");
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
                return Results.BadRequest("No file in the 'file' field.");
            if (uploads.Check(file) is { } refused)
                return refused;
            var role = form["role"].ToString();
            if (!Roles.Contains(role))
                return Results.BadRequest("Field 'role' must be 'pdf', 'step', 'cad', 'drawing', 'image' or 'mesh'.");
            var name = FilenameSanitizing.Leaf(file.FileName);
            if (role == "mesh" && !AttachmentEndpoints.IsGlb(name) && !StlToGlb.LooksLikeStl(name))
                return Results.BadRequest("A 'mesh' attachment must be a .glb or .stl file.");
            var sheetLayout = form["sheetLayout"].ToString();
            if (role != "pdf" || !DrawingStamp.IsKnownLayout(sheetLayout))
                sheetLayout = null;

            using var incoming = await IncomingFile.ReceiveAsync(storage, file);
            if (role == "mesh")
            {
                if (await AttachmentEndpoints.PrepareMeshAsync(incoming, name) is not { } meshName)
                    return Results.BadRequest("The STL file holds no triangles that could be read.");
                name = meshName;
            }
            var size = incoming.Length;
            var hash = await incoming.HashAsync();
            var fileId = Guid.NewGuid();
            // Where the item's attachments are: a picked candidate's files stay where they lie.
            var path = Path.Combine(storage.Path, "attachments", candidate.ItemId.ToString(), fileId + FilenameSanitizing.StoredExtension(name));
            try
            {
                await using var tx = await conn.BeginTransactionAsync();
                // Held, so that submitting or deleting it waits for this file.
                if (await FindAsync(conn, tx, id, hold: true) is not { Submitted: false })
                    return AlreadySent();
                await incoming.MoveToAsync(path);
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO item_candidate_files (id, candidate_id, preview_role, file_name, file_path, file_hash, file_size, content_version, sheet_layout)
                    VALUES (@id, @candidate, @role, @name, @path, @hash, @size, @contentVersion, @sheetLayout);
                    """, conn, tx);
                cmd.Parameters.AddWithValue("id", fileId);
                cmd.Parameters.AddWithValue("candidate", id);
                cmd.Parameters.AddWithValue("role", role);
                cmd.Parameters.AddWithValue("name", name);
                cmd.Parameters.AddWithValue("path", path);
                cmd.Parameters.AddWithValue("hash", hash);
                cmd.Parameters.AddWithValue("size", size);
                cmd.Parameters.AddWithValue("contentVersion", (object?)CadVersionEndpoints.CleanContentVersion(role, form["contentVersion"].ToString()) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("sheetLayout", (object?)sheetLayout ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync();
                await tx.CommitAsync();
            }
            catch (Exception e)
            {
                StoredFiles.Undo(path, e);
                throw;
            }
            return Results.Created($"/api/candidate-files/{fileId}", new { id = fileId, fileName = name, role });
        });

        app.MapPost("/api/candidates/{id:guid}/submit", async (Guid id, CandidateSubmission body, HttpContext ctx) =>
        {
            var bom = body.Bom?.OfType<CandidateBomLine>().ToList();
            if (bom is not null && (bom.Count > MaxBomLines || bom.Any(l => l.Quantity <= 0) || bom.DistinctBy(l => l.ItemId).Count() != bom.Count))
                return Results.BadRequest("Each component may be in the BOM once, with a quantity greater than zero.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await FindAsync(conn, null, id) is not { } found)
                return Results.NotFound();
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, found.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();
            var user = Me(ctx);
            if (found.CreatedBy != user.Id)
                return NotYours();
            if (bom is { Count: > 0 })
            {
                if (found.ItemType != "assembly")
                    return Results.BadRequest("Only an assembly has a BOM.");
                foreach (var line in bom)
                {
                    if (await ItemEndpoints.GetItemTypeAndStatus(conn, null, line.ItemId) is not { } child || line.ItemId == found.ItemId
                        || !ItemEndpoints.IsChildTypeAllowed("assembly", child.ItemType))
                        return Results.BadRequest("A component of the BOM does not exist or cannot be in a BOM.");
                    if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, child.ProjectId))
                        return ItemEndpoints.ProjectAccessForbidden();
                }
            }

            var properties = new JsonObject();
            if (!string.IsNullOrWhiteSpace(body.Mass))
            {
                if (!decimal.TryParse(body.Mass, NumberStyles.Float, CultureInfo.InvariantCulture, out var mass) || mass < 0)
                    return Results.BadRequest("The mass must be a number, with a dot.");
                properties["mass"] = body.Mass.Trim();
            }
            if (!string.IsNullOrWhiteSpace(body.Material) && found.ItemType == "part")
                properties["material"] = body.Material.Trim();

            List<string> replaced;
            await using (var tx = await conn.BeginTransactionAsync())
            {
                if (await FindAsync(conn, tx, id, hold: true) is not { } candidate)
                    return Results.NotFound();
                if (candidate.Submitted)
                    return AlreadySent();
                var files = await FilesAsync(conn, tx, id);
                if (!files.Any(f => f.Role == "cad"))
                    return Results.BadRequest("The candidate has no CAD file.");
                var basedOn = await BasedOnAsync(conn, tx, candidate.ItemId, user.Id, body.BaseVersion, body.BaseHash);
                replaced = await DeleteAsync(conn, tx, "c.item_id = @item AND c.created_by = @user AND c.id <> @id",
                    ("item", candidate.ItemId), ("user", user.Id), ("id", id));
                await using var cmd = new NpgsqlCommand("""
                    UPDATE item_candidates SET submitted_at = now(), based_on = @basedOn, comment = @comment, bom = @bom::jsonb, properties = @properties::jsonb
                    WHERE id = @id;
                    """, conn, tx);
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("basedOn", (object?)basedOn ?? DBNull.Value);
                cmd.Parameters.AddWithValue("comment", string.IsNullOrWhiteSpace(body.Comment) ? DBNull.Value : body.Comment.Trim());
                cmd.Parameters.AddWithValue("bom", bom is null || candidate.ItemType != "assembly" ? DBNull.Value : JsonSerializer.Serialize(bom, JsonSerializerOptions.Web));
                cmd.Parameters.AddWithValue("properties", properties.ToJsonString());
                await cmd.ExecuteNonQueryAsync();
                await tx.CommitAsync();
            }
            foreach (var path in replaced)
                StoredFiles.Delete(path);

            var lead = await LeadAsync(conn, null, found.ProjectId);
            var sentBy = await PropertyEndpoints.FullNameAsync(conn, user.Id);
            foreach (var recipient in lead is { } one ? [one] : await Notifications.AdminIdsAsync(conn))
                if (recipient != user.Id)
                    await Notifications.NotifyAsync(conn, app.Logger, recipient, "candidate_sent",
                        new { itemLabel = found.Label, sentBy }, itemId: found.ItemId);
            return Results.Ok(new { id });
        });

        // GET /api/items/{id}/candidates -- open to every signed-in user, as the attachments are.
        app.MapGet("/api/items/{itemId:guid}/candidates", async (Guid itemId, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await ItemEndpoints.GetItemTypeAndStatus(conn, null, itemId) is not { } info)
                return Results.NotFound();
            var user = Me(ctx);
            var canPick = await CanPickAsync(conn, null, ctx, info.ProjectId);
            var current = await CurrentVersionAsync(conn, null, itemId);
            var relations = await RelationsAsync(conn, null, itemId);

            var rows = new List<(Guid Id, Guid? By, string? Name, DateTime At, int? Revision, Guid? BasedOn, string? Comment, string? Bom, string Properties)>();
            await using (var cmd = new NpgsqlCommand($"""
                SELECT c.id, c.created_by, {UserNames.FullNameSql("u")}, c.submitted_at, c.revision_number, c.based_on, c.comment, c.bom::text, c.properties::text
                FROM item_candidates c LEFT JOIN users u ON u.id = c.created_by
                WHERE c.item_id = @item AND c.submitted_at IS NOT NULL ORDER BY c.submitted_at DESC, c.id;
                """, conn))
            {
                cmd.Parameters.AddWithValue("item", itemId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    rows.Add((reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.GetDateTime(3), reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetGuid(5),
                        reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetString(8)));
            }

            var candidates = new List<object>();
            foreach (var c in rows)
            {
                var files = await FilesAsync(conn, null, c.Id);
                candidates.Add(new
                {
                    id = c.Id,
                    createdBy = c.Name,
                    submittedAt = c.At,
                    revisionLabel = RevisionLabeling.Label(c.Revision),
                    comment = c.Comment,
                    // Against the item's present CAD file: "current", "older" (it has changed since the
                    // author took it) or "unknown". An item without a file has nothing to be behind of.
                    basedOn = current is null ? "current" : c.BasedOn is null ? "unknown" : c.BasedOn == current ? "current" : "older",
                    properties = JsonNode.Parse(c.Properties),
                    files = files.Select(f => new { id = f.Id, role = f.Role, fileName = f.File.Name, fileSize = f.File.Size }),
                    bom = await BomChangesAsync(conn, null, c.Bom, relations),
                    canDelete = canPick || c.By == user.Id,
                });
            }
            return Results.Ok(new { canPick, candidates });
        });

        // Where somebody waits for my decision ("My work").
        app.MapGet("/api/my-work/candidates", async (HttpContext ctx) =>
        {
            var user = Me(ctx);
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"""
                SELECT i.id, {LabelSql}, p.name, count(*), max(c.submitted_at)
                FROM item_candidates c JOIN items i ON i.id = c.item_id LEFT JOIN projects p ON p.id = i.project_id
                WHERE c.submitted_at IS NOT NULL AND (p.lead_user_id = @me OR (p.lead_user_id IS NULL AND @admin))
                GROUP BY i.id, i.item_number_prefix, i.item_number, i.item_number_digits, i.file_name, p.name
                ORDER BY max(c.submitted_at) DESC;
                """, conn);
            cmd.Parameters.AddWithValue("me", user.Id);
            cmd.Parameters.AddWithValue("admin", user.Role == "admin");
            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                result.Add(new
                {
                    itemId = reader.GetGuid(0),
                    itemLabel = reader.GetString(1),
                    projectName = reader.IsDBNull(2) ? null : reader.GetString(2),
                    count = reader.GetInt64(3),
                    lastAt = reader.GetDateTime(4),
                });
            return Results.Ok(result);
        });

        app.MapGet("/api/candidate-files/{id:guid}/file", async (Guid id) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                SELECT f.file_path, f.file_name, f.file_hash, f.file_size
                FROM item_candidate_files f JOIN item_candidates c ON c.id = f.candidate_id JOIN items i ON i.id = c.item_id
                WHERE f.id = @id AND c.submitted_at IS NOT NULL;
                """, conn);
            cmd.Parameters.AddWithValue("id", id);
            RecordedFile? file;
            await using (var reader = await cmd.ExecuteReaderAsync())
                file = await reader.ReadAsync() ? RecordedFile.From(reader) : null;
            return file is null ? Results.NotFound() : await StoredFiles.SendAsync(storage, file);
        });

        // Withdrawn by its author, or turned down by whoever picks.
        app.MapDelete("/api/candidates/{id:guid}", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await FindAsync(conn, null, id) is not { } candidate)
                return Results.NotFound();
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, candidate.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();
            var user = Me(ctx);
            var mine = candidate.CreatedBy == user.Id;
            if (!mine && !await CanPickAsync(conn, null, ctx, candidate.ProjectId))
                return OnlyTheLead();
            List<string> paths;
            await using (var tx = await conn.BeginTransactionAsync())
            {
                if (await FindAsync(conn, tx, id, hold: true) is null)
                    return Results.NotFound();
                paths = await DeleteAsync(conn, tx, "c.id = @id", ("id", id));
                await tx.CommitAsync();
            }
            foreach (var path in paths)
                StoredFiles.Delete(path);
            if (!mine && candidate.Submitted)
                await TellAuthorAsync(app, conn, candidate, user, "declined");
            return Results.Ok();
        });

        // POST /api/candidates/{id}/accept   { "removeMissing": true }
        // removeMissing: also take out of the BOM what the candidate does not have. The page lists those
        // lines and asks, as the add-ons do: a BOM may hold things no CAD model shows, such as glue.
        app.MapPost("/api/candidates/{id:guid}/accept", async (Guid id, CandidateAcceptance body, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await FindAsync(conn, null, id) is not { Submitted: true } found)
                return Results.NotFound();
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, found.ProjectId))
                return ItemEndpoints.ProjectAccessForbidden();
            if (!await CanPickAsync(conn, null, ctx, found.ProjectId))
                return OnlyTheLead();
            // A file that is gone or damaged must not become the item's.
            foreach (var file in await FilesAsync(conn, null, id))
                if (await StoredFiles.RefuseAsync(storage, await file.File.StateAsync(fresh: true)) is { } unusable)
                    return unusable;

            var user = Me(ctx);
            List<string> toDelete = [];
            string? revisionLabel;
            await using (var tx = await conn.BeginTransactionAsync())
            {
                await StructureEndpoints.LockStructureAsync(conn, tx);
                await ItemEndpoints.LockItemAsync(conn, tx, found.ItemId);
                if (await ItemEndpoints.GetItemTypeAndStatus(conn, tx, found.ItemId) is not { } item
                    || await FindAsync(conn, tx, id, hold: true) is not { } candidate)
                    return Results.NotFound();
                // Asked again with the item held: it may have moved to another project meanwhile.
                if (!await CanPickAsync(conn, tx, ctx, item.ProjectId))
                    return OnlyTheLead();
                // The holder's unsent work would silently replace the picked file, so it has to be
                // settled with them first. Their own candidate is no such case.
                if (!ItemEndpoints.CanEditOwnerLocked(user.Id, item.OwnerId, item.OwnerLocked) && item.OwnerId != candidate.CreatedBy)
                    return ItemEndpoints.OwnerLockedForbidden();
                if (item.Status is "sprawdzany" or "anulowana")
                    return Results.BadRequest(item.Status == "anulowana"
                        ? "The item is cancelled." : "The item is In review. Set it back to In progress to pick a candidate.");

                var revision = item.RevisionNumber;
                if (item.Status == "wydany")
                    revision = await StartRevisionAsync(conn, tx, found.ItemId, user.Id, candidate.Comment);
                revisionLabel = RevisionLabeling.Label(revision);

                var files = await FilesAsync(conn, tx, id);
                // The picture and the 3D view show the file being replaced.
                foreach (var role in new[] { "image", "mesh" })
                    toDelete.AddRange(await AttachmentEndpoints.DeleteAttachmentsAsync(conn, tx, found.ItemId, role, null, user.Id));
                foreach (var file in files)
                    toDelete.AddRange(await AttachAsync(conn, tx, found.ItemId, file, candidate, revision, user.Id));
                if (candidate.Bom is not null)
                    await ApplyBomAsync(conn, tx, found.ItemId, item.ProjectId, candidate.Bom, body.RemoveMissing ?? false, user.Id);
                await ApplyPropertiesAsync(conn, tx, found.ItemId, candidate.Properties, user.Id);

                await using (var cmd = new NpgsqlCommand($"""
                    INSERT INTO item_change_history (item_id, change, new_value, user_id)
                    SELECT @item, 'candidate_accepted', (SELECT {UserNames.FullNameSql("u")} FROM users u WHERE u.id = @author), @user;
                    """, conn, tx))
                {
                    cmd.Parameters.AddWithValue("item", found.ItemId);
                    cmd.Parameters.Add(new NpgsqlParameter("author", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)candidate.CreatedBy ?? DBNull.Value });
                    cmd.Parameters.AddWithValue("user", user.Id);
                    await cmd.ExecuteNonQueryAsync();
                }
                // The entries only: the files are the item's now.
                await DeleteAsync(conn, tx, "c.id = @id", ("id", id));
                await tx.CommitAsync();
            }
            foreach (var path in toDelete)
                StoredFiles.Delete(path);
            if (found.CreatedBy != user.Id)
                await TellAuthorAsync(app, conn, found, user, "accepted");
            return Results.Ok(new { revisionLabel });
        });
    }

    private sealed record Candidate(Guid Id, Guid ItemId, string ItemType, Guid? ProjectId, string Label, Guid? CreatedBy, bool Submitted,
        int? Revision, string? Comment, string? Bom, string Properties);

    private sealed record CandidateFile(Guid Id, string Role, string? ContentVersion, string? SheetLayout, RecordedFile File);

    private const string LabelSql =
        "COALESCE(item_number_label(i.item_number_prefix, i.item_number, i.item_number_digits) || '(' || i.file_name || ')', i.file_name)";

    private static CurrentUser Me(HttpContext ctx) => (CurrentUser)ctx.Items["CurrentUser"]!;
    private static IResult NotYours() => Results.Text("This candidate belongs to somebody else.", statusCode: StatusCodes.Status403Forbidden);
    private static IResult AlreadySent() => Results.Conflict("This candidate has already been sent.");
    private static IResult OnlyTheLead() => Results.Text(
        "Only the project's lead decides about candidates, or an administrator when the project has none.", statusCode: StatusCodes.Status403Forbidden);

    // Through `items`: a candidate of an item in the recycle bin is out of reach until the item is back.
    private static async Task<Candidate?> FindAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, bool hold = false)
    {
        await using var cmd = new NpgsqlCommand($"""
            SELECT c.id, c.item_id, i.item_type, i.project_id, {LabelSql}, c.created_by, c.submitted_at IS NOT NULL,
                   c.revision_number, c.comment, c.bom::text, c.properties::text
            FROM item_candidates c JOIN items i ON i.id = c.item_id WHERE c.id = @id {(hold ? "FOR UPDATE OF c" : "")};
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync()
            ? new Candidate(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetGuid(5), r.GetBoolean(6), r.IsDBNull(7) ? null : r.GetInt32(7),
                r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetString(9), r.GetString(10))
            : null;
    }

    private static async Task<List<CandidateFile>> FilesAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT file_path, file_name, file_hash, file_size, id, preview_role, content_version, sheet_layout
            FROM item_candidate_files WHERE candidate_id = @id
            ORDER BY array_position(ARRAY['cad', 'drawing', 'pdf', 'step', 'mesh', 'image'], preview_role), file_name;
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        var files = new List<CandidateFile>();
        while (await r.ReadAsync())
            files.Add(new CandidateFile(r.GetGuid(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), RecordedFile.From(r)));
        return files;
    }

    // Deletes the candidates `where` names and returns where their files are, for the caller to delete
    // once the change is committed.
    private static async Task<List<string>> DeleteAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string where, params (string Name, Guid Value)[] values)
    {
        // The files are read by the same statement, which sees them as they were before the cascade.
        await using var cmd = new NpgsqlCommand($"""
            WITH gone AS (DELETE FROM item_candidates c WHERE {where} RETURNING c.id)
            SELECT f.file_path FROM item_candidate_files f JOIN gone ON gone.id = f.candidate_id;
            """, conn, tx);
        foreach (var (name, value) in values)
            cmd.Parameters.AddWithValue(name, value);
        var paths = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            paths.Add(reader.GetString(0));
        return paths;
    }

    private static async Task<Guid?> LeadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid? projectId)
    {
        if (projectId is null)
            return null;
        await using var cmd = new NpgsqlCommand("SELECT lead_user_id FROM projects WHERE id = @id;", conn, tx);
        cmd.Parameters.AddWithValue("id", projectId.Value);
        return await cmd.ExecuteScalarAsync() as Guid?;
    }

    private static async Task<bool> CanPickAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, HttpContext ctx, Guid? projectId) =>
        await LeadAsync(conn, tx, projectId) is { } lead ? lead == Me(ctx).Id : AuthEndpoints.IsAdmin(ctx);

    private static async Task<Guid?> CurrentVersionAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid itemId)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT v.id FROM item_cad_versions v JOIN item_attachments a ON a.id = v.attachment_id
            WHERE v.item_id = @item ORDER BY v.uploaded_at DESC, v.id LIMIT 1;
            """, conn, tx);
        cmd.Parameters.AddWithValue("item", itemId);
        return await cmd.ExecuteScalarAsync() as Guid?;
    }

    // The item's CAD file the author's copy came from, by its stamp, else by its hash (as
    // CadVersionEndpoints tells copies apart). Somebody sending a second candidate has the stamp of
    // their first one in the file: it is based on what the first was.
    private static async Task<Guid?> BasedOnAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, Guid userId, string? stamp, string? hash)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT COALESCE(
                (SELECT id FROM item_cad_versions WHERE item_id = @item
                   AND CASE WHEN @stamp <> '' THEN content_version = @stamp ELSE @hash <> '' AND lower(file_hash) = lower(@hash) END
                 ORDER BY uploaded_at DESC, id LIMIT 1),
                (SELECT c.based_on FROM item_candidates c JOIN item_candidate_files f ON f.candidate_id = c.id
                 WHERE c.item_id = @item AND c.created_by = @user AND c.submitted_at IS NOT NULL AND f.preview_role = 'cad'
                   AND CASE WHEN @stamp <> '' THEN f.content_version = @stamp ELSE @hash <> '' AND lower(f.file_hash) = lower(@hash) END
                 LIMIT 1));
            """, conn, tx);
        cmd.Parameters.AddWithValue("item", itemId);
        cmd.Parameters.AddWithValue("user", userId);
        cmd.Parameters.AddWithValue("stamp", stamp ?? "");
        cmd.Parameters.AddWithValue("hash", hash ?? "");
        return await cmd.ExecuteScalarAsync() as Guid?;
    }

    private static async Task<Dictionary<Guid, (string Label, decimal Quantity)>> RelationsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid itemId)
    {
        await using var cmd = new NpgsqlCommand(
            $"SELECT i.id, {LabelSql}, r.quantity FROM item_relations r JOIN items i ON i.id = r.child_id WHERE r.parent_id = @item ORDER BY r.position;", conn, tx);
        cmd.Parameters.AddWithValue("item", itemId);
        var result = new Dictionary<Guid, (string, decimal)>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result[reader.GetGuid(0)] = (reader.GetString(1), reader.GetDecimal(2));
        return result;
    }

    private static List<CandidateBomLine> Lines(string bom) => JsonSerializer.Deserialize<List<CandidateBomLine>>(bom, JsonSerializerOptions.Web) ?? [];

    // What picking the candidate would do to the item's BOM; null when it says nothing about it.
    private static async Task<object?> BomChangesAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string? bom,
        Dictionary<Guid, (string Label, decimal Quantity)> now)
    {
        if (bom is null)
            return null;
        var lines = Lines(bom);
        var labels = new Dictionary<Guid, string>();
        await using (var cmd = new NpgsqlCommand($"SELECT i.id, {LabelSql} FROM items i WHERE i.id = ANY(@ids);", conn, tx))
        {
            cmd.Parameters.AddWithValue("ids", lines.Select(l => l.ItemId).ToArray());
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                labels[reader.GetGuid(0)] = reader.GetString(1);
        }
        return new
        {
            added = lines.Where(l => labels.ContainsKey(l.ItemId) && !now.ContainsKey(l.ItemId)).Select(l => new { item = labels[l.ItemId], quantity = l.Quantity }),
            changed = lines.Where(l => now.TryGetValue(l.ItemId, out var was) && was.Quantity != l.Quantity)
                .Select(l => new { item = now[l.ItemId].Label, from = now[l.ItemId].Quantity, to = l.Quantity }),
            missing = now.Where(n => lines.All(l => l.ItemId != n.Key)).Select(n => new { item = n.Value.Label, quantity = n.Value.Quantity }),
            // Counted, so that a list of changes does not read as a BOM with lines missing.
            unchanged = lines.Count(l => now.TryGetValue(l.ItemId, out var was) && was.Quantity == l.Quantity),
            // Deleted from EasyPDM since; picking leaves them out.
            gone = lines.Count(l => !labels.ContainsKey(l.ItemId)),
        };
    }

    // Released -> In progress with the next revision, as PATCH /api/items/{id}/status does it.
    private static async Task<int?> StartRevisionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, Guid userId, string? comment)
    {
        await using var cmd = new NpgsqlCommand("""
            WITH bumped AS (UPDATE items SET status = 'w_pracy', revision_number = COALESCE(revision_number, 0) + 1 WHERE id = @item RETURNING id, revision_number),
            history AS (INSERT INTO item_status_history (item_id, from_status, to_status, changed_by) SELECT id, 'wydany', 'w_pracy', @user FROM bumped),
            comments AS (
                INSERT INTO item_revision_comments (item_id, revision_number, comment, created_by)
                SELECT id, revision_number, @comment, @user FROM bumped WHERE @comment <> ''
                ON CONFLICT (item_id, revision_number) DO UPDATE SET comment = EXCLUDED.comment, created_at = now(), created_by = EXCLUDED.created_by)
            SELECT revision_number FROM bumped;
            """, conn, tx);
        cmd.Parameters.AddWithValue("item", itemId);
        cmd.Parameters.AddWithValue("user", userId);
        cmd.Parameters.AddWithValue("comment", comment ?? "");
        return await cmd.ExecuteScalarAsync() as int?;
    }

    // The candidate's file becomes an attachment of the item, where it lies. The CAD file it takes the
    // place of is always kept as an earlier version, whatever the setting says: it was the valid one.
    private static async Task<List<string>> AttachAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, CandidateFile file,
        Candidate candidate, int? revision, Guid userId)
    {
        var name = NameFor(file.File.Name, candidate.Revision, revision);
        var drops = file.Role is "cad" or "drawing"
            ? await AttachmentEndpoints.DeleteAttachmentsAsync(conn, tx, itemId, file.Role, name, userId, file.File.Hash, file.File.Path, keepAlways: true, revision: revision)
            : await AttachmentEndpoints.DeleteAttachmentsAsync(conn, tx, itemId, file.Role, null, userId);
        var attachmentId = Guid.NewGuid();
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO item_attachments (id, item_id, file_name, file_path, file_hash, file_size, uploaded_at, uploaded_by, preview_role, revision_number, sheet_layout, content_version)
            VALUES (@id, @item, @name, @path, @hash, @size, now(), @author, @role, @revision, @sheetLayout, @contentVersion);
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("id", attachmentId);
            cmd.Parameters.AddWithValue("item", itemId);
            cmd.Parameters.AddWithValue("name", name);
            cmd.Parameters.AddWithValue("path", file.File.Path);
            cmd.Parameters.AddWithValue("hash", (object?)file.File.Hash ?? DBNull.Value);
            cmd.Parameters.AddWithValue("size", (object?)file.File.Size ?? DBNull.Value);
            // Whose work it is; that the lead picked it is in the history.
            cmd.Parameters.Add(new NpgsqlParameter("author", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)candidate.CreatedBy ?? DBNull.Value });
            cmd.Parameters.AddWithValue("role", file.Role);
            cmd.Parameters.AddWithValue("revision", (object?)revision ?? DBNull.Value);
            cmd.Parameters.AddWithValue("sheetLayout", (object?)file.SheetLayout ?? DBNull.Value);
            cmd.Parameters.AddWithValue("contentVersion", (object?)file.ContentVersion ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }
        if (file.Role == "cad")
            await CadVersionEndpoints.RecordAsync(conn, tx, itemId, attachmentId, name, file.ContentVersion, file.File.Hash, revision, candidate.CreatedBy ?? userId);
        await AttachmentEndpoints.LogAttachmentHistoryAsync(conn, tx, itemId, name, "added", userId);
        return drops;
    }

    // The file under the item's present revision: a released item gets a new one when a candidate is
    // picked, and the file still says the old one.
    // C0005(Bracket).A.SLDPRT sent while the item was at A is C0005(Bracket).B.SLDPRT at B.
    internal static string NameFor(string fileName, int? sentAt, int? now)
    {
        if (sentAt == now || RevisionLabeling.Label(sentAt) is not { } old || RevisionLabeling.Label(now) is not { } current)
            return fileName;
        var extension = Path.GetExtension(fileName);
        var stem = fileName[..^extension.Length];
        return stem.EndsWith("." + old, StringComparison.Ordinal) ? stem[..^old.Length] + current + extension : fileName;
    }

    private static async Task ApplyBomAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, Guid? projectId, string bom, bool removeMissing, Guid userId)
    {
        var now = await RelationsAsync(conn, tx, itemId);
        var lines = Lines(bom);
        if (removeMissing)
            foreach (var (childId, was) in now.Where(n => lines.All(l => l.ItemId != n.Key)))
            {
                await using var cmd = new NpgsqlCommand("DELETE FROM item_relations WHERE parent_id = @parent AND child_id = @child;", conn, tx);
                cmd.Parameters.AddWithValue("parent", itemId);
                cmd.Parameters.AddWithValue("child", childId);
                await cmd.ExecuteNonQueryAsync();
                await StructureHistory.LinkAsync(conn, tx, itemId, childId, was.Quantity, null, userId);
            }
        foreach (var line in lines)
        {
            // Deleted since it was sent, or by now holding this assembly itself.
            if (await ItemEndpoints.GetItemTypeAndStatus(conn, tx, line.ItemId) is null
                || await StructureEndpoints.WouldCloseLoopAsync(conn, tx, itemId, line.ItemId))
                continue;
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO item_relations (parent_id, child_id, quantity, position)
                VALUES (@parent, @child, @quantity, COALESCE((SELECT MAX(position) FROM item_relations WHERE parent_id = @parent), 0) + 1)
                ON CONFLICT (parent_id, child_id) DO UPDATE SET quantity = EXCLUDED.quantity;
                """, conn, tx);
            cmd.Parameters.AddWithValue("parent", itemId);
            cmd.Parameters.AddWithValue("child", line.ItemId);
            cmd.Parameters.AddWithValue("quantity", line.Quantity);
            await cmd.ExecuteNonQueryAsync();
            await StructureHistory.LinkAsync(conn, tx, itemId, line.ItemId, now.TryGetValue(line.ItemId, out var was) ? was.Quantity : null, line.Quantity, userId);
            if (projectId is { } project)
                await StructureEndpoints.AdoptSubtreeAsync(conn, tx, line.ItemId, project, userId);
        }
    }

    private static async Task ApplyPropertiesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, string properties, Guid userId)
    {
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO item_change_history (item_id, change, prop_key, old_value, new_value, user_id)
            SELECT i.id, 'property_set', n.key, i.properties ->> n.key, n.value #>> '{}', @user
            FROM items i, jsonb_each(@props::jsonb) n
            WHERE i.id = @item AND (i.properties -> n.key) IS DISTINCT FROM n.value;
            UPDATE items SET properties = properties || @props::jsonb WHERE id = @item;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("item", itemId);
            cmd.Parameters.AddWithValue("props", properties);
            cmd.Parameters.AddWithValue("user", userId);
            await cmd.ExecuteNonQueryAsync();
        }
        using var parsed = JsonDocument.Parse(properties);
        await MaterialCatalog.EnsureFromPropertiesAsync(parsed.RootElement, conn, tx, userId);
    }

    private static async Task TellAuthorAsync(WebApplication app, NpgsqlConnection conn, Candidate candidate, CurrentUser by, string decision)
    {
        if (candidate.CreatedBy is { } author)
            await Notifications.NotifyAsync(conn, app.Logger, author, "candidate_decided",
                new { itemLabel = candidate.Label, decidedBy = await PropertyEndpoints.FullNameAsync(conn, by.Id), status = decision }, itemId: candidate.ItemId);
    }
}

record CandidateBomLine(Guid ItemId, decimal Quantity);
// baseVersion/baseHash: the stamp, or for a file without one the SHA-256, the author's file had before
// the add-on prepared it for sending.
record CandidateSubmission(List<CandidateBomLine>? Bom = null, string? Mass = null, string? Material = null, string? Comment = null,
    string? BaseVersion = null, string? BaseHash = null);
record CandidateAcceptance(bool? RemoveMissing = null);
