using Npgsql;

// "Report a problem" on a Part or Assembly (migration 094). Anyone signed in can report one, with
// photos or files, whatever the item's status: reading items is open to every user, and the
// person who finds the mistake is often not on the project. Whoever holds the item, its author or
// an administrator decides; the person who reported it can take it back. A report never changes
// the item's status -- starting a new revision stays the designer's decision -- and an unresolved
// one only makes the web app warn before a release.
static class ProblemEndpoints
{
    private const int MaxTextLength = 4000;
    private const string Unresolved = "('open', 'to_fix')";

    private static string FullName(string alias) =>
        $"COALESCE(NULLIF(btrim(concat_ws(' ', {alias}.first_name, {alias}.last_name)), ''), {alias}.display_name)";

    public static void MapProblemEndpoints(
        this WebApplication app, string connectionString, StorageSettings storage, UploadPolicy uploads)
    {
        // GET /api/items/{itemId}/problems -- newest first, the unresolved ones before the closed.
        app.MapGet("/api/items/{itemId:guid}/problems", async (Guid itemId, HttpContext ctx) =>
        {
            var me = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            var problems = new List<(Guid Id, Func<List<object>, object> Build)>();
            await using (var cmd = new NpgsqlCommand($"""
                SELECT p.id, p.description, p.status, p.revision_number, p.created_at, p.created_by, {FullName("r")},
                       p.decision_comment, p.decided_at, {FullName("d")}, p.fixed_revision_number,
                       i.owner_id, i.created_by
                FROM item_problems p
                JOIN items i ON i.id = p.item_id
                LEFT JOIN users r ON r.id = p.created_by
                LEFT JOIN users d ON d.id = p.decided_by
                WHERE p.item_id = @itemId
                ORDER BY p.status IN {Unresolved} DESC, p.created_at DESC;
                """, conn))
            {
                cmd.Parameters.AddWithValue("itemId", itemId);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var id = r.GetGuid(0);
                    var description = r.GetString(1);
                    var status = r.GetString(2);
                    var revision = r.IsDBNull(3) ? (int?)null : r.GetInt32(3);
                    var createdAt = r.GetDateTime(4);
                    var reporter = r.IsDBNull(5) ? (Guid?)null : r.GetGuid(5);
                    var createdBy = r.IsDBNull(6) ? null : r.GetString(6);
                    var comment = r.IsDBNull(7) ? null : r.GetString(7);
                    var decidedAt = r.IsDBNull(8) ? (DateTime?)null : r.GetDateTime(8);
                    var decidedBy = r.IsDBNull(9) ? null : r.GetString(9);
                    var fixedRevision = r.IsDBNull(10) ? (int?)null : r.GetInt32(10);
                    var unresolved = status is "open" or "to_fix";
                    var canDecide = unresolved && CanDecide(me,
                        r.IsDBNull(11) ? null : r.GetGuid(11), r.IsDBNull(12) ? null : r.GetGuid(12));
                    problems.Add((id, attachments => new
                    {
                        id, description, status, revisionNumber = revision, createdAt, createdBy,
                        decisionComment = comment, decidedAt, decidedBy, fixedRevisionNumber = fixedRevision,
                        canDecide, canWithdraw = unresolved && reporter == me.Id, attachments,
                    }));
                }
            }

            var files = problems.ToDictionary(p => p.Id, _ => new List<object>());
            if (problems.Count > 0)
            {
                await using var cmd = new NpgsqlCommand("""
                    SELECT problem_id, id, file_name, file_size FROM item_problem_attachments
                    WHERE problem_id = ANY(@ids) ORDER BY uploaded_at;
                    """, conn);
                cmd.Parameters.AddWithValue("ids", files.Keys.ToArray());
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    files[r.GetGuid(0)].Add(new
                    {
                        id = r.GetGuid(1), fileName = r.GetString(2),
                        fileSize = r.IsDBNull(3) ? (long?)null : r.GetInt64(3),
                    });
            }
            return Results.Ok(problems.Select(p => p.Build(files[p.Id])));
        });

        // GET /api/problems/open-counts -- how many unresolved problems each item has: the marks in
        // the lists and the warning before a release, in one request instead of one per item.
        app.MapGet("/api/problems/open-counts", async () =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"""
                SELECT p.item_id, count(*)::int FROM item_problems p JOIN items i ON i.id = p.item_id
                WHERE p.status IN {Unresolved} GROUP BY p.item_id;
                """, conn);
            var counts = new List<object>();
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                counts.Add(new { itemId = r.GetGuid(0), count = r.GetInt32(1) });
            return Results.Ok(counts);
        });

        // GET /api/my-work/problems -- unresolved problems waiting for the caller: on items they
        // hold, and on their own items nobody holds. The same person the notification goes to.
        app.MapGet("/api/my-work/problems", async (HttpContext ctx) =>
        {
            var me = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"""
                SELECT p.id, p.item_id, p.description, p.status, p.revision_number, p.created_at, {FullName("u")},
                       i.file_name, i.item_number, i.item_number_prefix, i.item_number_digits, i.item_number_with_name
                FROM item_problems p
                JOIN items i ON i.id = p.item_id
                LEFT JOIN users u ON u.id = p.created_by
                WHERE p.status IN {Unresolved} AND COALESCE(i.owner_id, i.created_by) = @me
                ORDER BY p.status = 'open' DESC, p.created_at;
                """, conn);
            cmd.Parameters.AddWithValue("me", me.Id);
            var result = new List<object>();
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                result.Add(new
                {
                    id = r.GetGuid(0), itemId = r.GetGuid(1), description = r.GetString(2), status = r.GetString(3),
                    revisionNumber = r.IsDBNull(4) ? (int?)null : r.GetInt32(4), createdAt = r.GetDateTime(5),
                    createdBy = r.IsDBNull(6) ? null : r.GetString(6),
                    itemLabel = ItemEndpoints.ItemLabel(r.GetString(7),
                        r.IsDBNull(8) ? null : r.GetInt32(8), r.IsDBNull(9) ? null : r.GetString(9),
                        r.IsDBNull(10) ? null : r.GetInt32(10), r.IsDBNull(11) ? null : r.GetBoolean(11)),
                });
            return Results.Ok(result);
        });

        // POST /api/items/{itemId}/problems -- multipart/form-data: description, files (optional).
        app.MapPost("/api/items/{itemId:guid}/problems", async (Guid itemId, HttpRequest request, HttpContext ctx) =>
        {
            if (!request.HasFormContentType)
                return Results.BadRequest("Expected multipart/form-data.");
            var form = await request.ReadFormAsync();
            var description = form["description"].ToString().Trim();
            if (description.Length == 0)
                return Results.BadRequest("Describe the problem.");
            if (description.Length > MaxTextLength)
                return Results.BadRequest($"The description can have at most {MaxTextLength} characters.");

            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, itemId);
            if (info is null)
                return Results.NotFound("The item does not exist.");
            if (info.Value.ItemType is not ("part" or "assembly"))
                return Results.BadRequest("Problems can only be reported on parts and assemblies.");

            var files = form.Files.GetFiles("files").Where(f => f.Length > 0).ToList();
            foreach (var file in files)
                if (uploads.Check(file) is { } refused)
                    return refused;

            var me = (CurrentUser)ctx.Items["CurrentUser"]!;
            var problemId = Guid.NewGuid();
            var dir = Path.Combine(storage.Path, "problems", problemId.ToString());
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            try
            {
                // One transaction: a report without the photo it speaks of would mislead.
                await using var tx = await conn.BeginTransactionAsync();
                await using (var cmd = new NpgsqlCommand("""
                    INSERT INTO item_problems (id, item_id, revision_number, description, created_by)
                    VALUES (@id, @itemId, @revision, @description, @me);
                    """, conn, tx))
                {
                    cmd.Parameters.AddWithValue("id", problemId);
                    cmd.Parameters.AddWithValue("itemId", itemId);
                    cmd.Parameters.AddWithValue("revision", (object?)info.Value.RevisionNumber ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("description", description);
                    cmd.Parameters.AddWithValue("me", me.Id);
                    await cmd.ExecuteNonQueryAsync();
                }
                foreach (var file in files)
                {
                    var fileName = FilenameSanitizing.Leaf(file.FileName);
                    var attachmentId = Guid.NewGuid();
                    Directory.CreateDirectory(dir);
                    var path = Path.Combine(dir, $"{attachmentId}{Path.GetExtension(fileName)}");
                    await using (var stream = File.Create(path))
                        await file.CopyToAsync(stream);
                    await using var cmd = new NpgsqlCommand("""
                        INSERT INTO item_problem_attachments (id, problem_id, file_name, file_path, file_size)
                        VALUES (@id, @problemId, @fileName, @path, @size);
                        """, conn, tx);
                    cmd.Parameters.AddWithValue("id", attachmentId);
                    cmd.Parameters.AddWithValue("problemId", problemId);
                    cmd.Parameters.AddWithValue("fileName", fileName);
                    cmd.Parameters.AddWithValue("path", path);
                    cmd.Parameters.AddWithValue("size", file.Length);
                    await cmd.ExecuteNonQueryAsync();
                }
                await tx.CommitAsync();
            }
            catch
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch (IOException) { }
                throw;
            }

            // Whoever holds the item, else its author -- as for the other notifications on items.
            var recipient = info.Value.OwnerId ?? info.Value.CreatedBy;
            if (recipient is not null && recipient != me.Id)
                await Notifications.NotifyAsync(conn, app.Logger, recipient.Value, "problem_reported",
                    new { itemLabel = LabelOf(info.Value), reportedBy = await NameOfAsync(conn, me.Id) }, itemId: itemId);
            return Results.Created($"/api/problems/{problemId}", new { id = problemId });
        });

        // PATCH /api/problems/{id}   body: { "status": "to_fix|fixed|rejected|withdrawn", "comment": "..." }
        app.MapPatch("/api/problems/{id:guid}", async (Guid id, ProblemStatusRequest body, HttpContext ctx) =>
        {
            if (body.Status is not ("to_fix" or "fixed" or "rejected" or "withdrawn"))
                return Results.BadRequest("Invalid status — allowed: 'to_fix', 'fixed', 'rejected', 'withdrawn'.");
            var comment = string.IsNullOrWhiteSpace(body.Comment) ? null : body.Comment.Trim();
            if (body.Status == "rejected" && comment is null)
                return Results.BadRequest("Say why the problem is rejected.");
            if (comment?.Length > MaxTextLength)
                return Results.BadRequest($"The comment can have at most {MaxTextLength} characters.");

            var me = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            Guid itemId;
            Guid? reporter;
            string current;
            await using (var cmd = new NpgsqlCommand("""
                SELECT p.item_id, p.created_by, p.status FROM item_problems p JOIN items i ON i.id = p.item_id
                WHERE p.id = @id;
                """, conn))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using var r = await cmd.ExecuteReaderAsync();
                if (!await r.ReadAsync())
                    return Results.NotFound();
                itemId = r.GetGuid(0);
                reporter = r.IsDBNull(1) ? null : r.GetGuid(1);
                current = r.GetString(2);
            }
            var info = await ItemEndpoints.GetItemTypeAndStatus(connectionString, itemId);
            if (info is null)
                return Results.NotFound();

            // Only the person who reported a problem takes it back; anyone else rejects it, under
            // their own name and with a reason.
            var allowed = body.Status == "withdrawn"
                ? reporter == me.Id
                : CanDecide(me, info.Value.OwnerId, info.Value.CreatedBy);
            if (!allowed)
                return Results.Text(body.Status == "withdrawn"
                        ? "Only the person who reported the problem can withdraw it."
                        : "Only the person holding the item, its author or an administrator can decide.",
                    statusCode: StatusCodes.Status403Forbidden);

            // The status read above is part of the condition: of two people deciding at once, the
            // second is told instead of silently overwriting the first.
            await using (var cmd = new NpgsqlCommand($"""
                UPDATE item_problems
                SET status = @status,
                    -- The comment is shown under the name of whoever decided last: an earlier
                    -- one stays only when that is the same person, never under someone else's.
                    decision_comment = CASE WHEN @comment IS NOT NULL THEN @comment
                                            WHEN decided_by = @me THEN decision_comment END,
                    decided_by = @me, decided_at = now(), fixed_revision_number = @fixedRevision
                WHERE id = @id AND status = @current AND status IN {Unresolved} AND status <> @status;
                """, conn))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("status", body.Status);
                cmd.Parameters.AddWithValue("current", current);
                cmd.Parameters.Add(new NpgsqlParameter("comment", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)comment ?? DBNull.Value });
                cmd.Parameters.AddWithValue("me", me.Id);
                cmd.Parameters.Add(new NpgsqlParameter("fixedRevision", NpgsqlTypes.NpgsqlDbType.Integer)
                    { Value = body.Status == "fixed" ? (object?)info.Value.RevisionNumber ?? DBNull.Value : DBNull.Value });
                if (await cmd.ExecuteNonQueryAsync() == 0)
                    return Results.Conflict("This problem has been decided in the meantime.");
            }

            if (body.Status != "withdrawn" && reporter is not null && reporter != me.Id)
                await Notifications.NotifyAsync(conn, app.Logger, reporter.Value, "problem_decided",
                    new { itemLabel = LabelOf(info.Value), status = body.Status, decidedBy = await NameOfAsync(conn, me.Id) },
                    itemId: itemId);
            return Results.Ok();
        });

        // GET /api/problem-attachments/{id}/download -- always a download, never shown in the page.
        app.MapGet("/api/problem-attachments/{id:guid}/download", async (Guid id) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            string fileName, path;
            await using (var cmd = new NpgsqlCommand("""
                SELECT a.file_name, a.file_path FROM item_problem_attachments a
                JOIN item_problems p ON p.id = a.problem_id JOIN items i ON i.id = p.item_id
                WHERE a.id = @id;
                """, conn))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using var r = await cmd.ExecuteReaderAsync();
                if (!await r.ReadAsync())
                    return Results.NotFound();
                (fileName, path) = (r.GetString(0), r.GetString(1));
            }
            return File.Exists(path)
                ? Results.File(path, "application/octet-stream", fileName)
                : Results.NotFound("The file does not exist in storage.");
        });
    }

    private static bool CanDecide(CurrentUser user, Guid? ownerId, Guid? authorId) =>
        user.Role == "admin" || user.Id == ownerId || user.Id == authorId;

    private static string LabelOf((string ItemType, string? Status, Guid? OwnerId, bool OwnerLocked, Guid? ProjectId, string FileName, int? ItemNumber, string? ItemNumberPrefix, Guid? CreatedBy, int? RevisionNumber, int? ItemNumberDigits, bool? ItemNumberWithName) i) =>
        ItemEndpoints.ItemLabel(i.FileName, i.ItemNumber, i.ItemNumberPrefix, i.ItemNumberDigits, i.ItemNumberWithName);

    private static async Task<string> NameOfAsync(NpgsqlConnection conn, Guid userId)
    {
        await using var cmd = new NpgsqlCommand($"SELECT {FullName("u")} FROM users u WHERE u.id = @id;", conn);
        cmd.Parameters.AddWithValue("id", userId);
        return await cmd.ExecuteScalarAsync() as string ?? "";
    }
}

record ProblemStatusRequest(string? Status, string? Comment);
