using Npgsql;

// Milestones per project (migrations 090, 091). A project's list is the company's milestones
// (Settings -> Milestones) it has not switched off and milestones of its own, in an order the
// project can drag (own ones between the company's); any of them can have a due date. That list is what the project's assemblies report progress on in My work,
// and what the project view sums up: per milestone across the project's assemblies, and per
// assembly with its sub-assemblies below it. The project's lead or an administrator changes the
// list; everyone with access to the project sees it.
static class ProjectMilestones
{
    public sealed record Item(int Id, Dictionary<int, string> Names, bool Own, bool Disabled, DateOnly? DueDate);

    // Every milestone of the project, switched-off ones included, in the project's order: the one
    // it was dragged into (migration 091), else the company's in their order, then the project's
    // own in theirs. A milestone without a position in a reordered project comes last.
    public static async Task<List<Item>> AllAsync(NpgsqlConnection conn, Guid projectId)
    {
        var list = new List<Item>();
        var byId = new Dictionary<int, Item>();
        var positions = new Dictionary<int, int>();
        await using var cmd = new NpgsqlCommand("""
            SELECT m.id, m.project_id IS NOT NULL, COALESCE(pm.disabled, false), pm.due_date, t.language_id, t.name, pm.position
            FROM milestones m
            LEFT JOIN project_milestones pm ON pm.milestone_id = m.id AND pm.project_id = @p
            LEFT JOIN milestone_texts t ON t.milestone_id = m.id
            WHERE m.project_id IS NULL OR m.project_id = @p
            ORDER BY m.project_id IS NOT NULL, m.position, m.id, t.language_id;
            """, conn);
        cmd.Parameters.AddWithValue("p", projectId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var id = reader.GetInt32(0);
            if (!byId.TryGetValue(id, out var item))
            {
                byId[id] = item = new Item(id, [], reader.GetBoolean(1), reader.GetBoolean(2),
                    reader.IsDBNull(3) ? null : reader.GetFieldValue<DateOnly>(3));
                list.Add(item);
                if (!reader.IsDBNull(6)) positions[id] = reader.GetInt32(6);
            }
            if (!reader.IsDBNull(4)) item.Names[reader.GetInt32(4)] = reader.GetString(5);
        }
        // Stable: equal keys (no position) keep the default order.
        return list.OrderBy(m => positions.TryGetValue(m.Id, out var p) ? p : int.MaxValue).ToList();
    }

    // The milestones the project's assemblies work through: those not switched off.
    public static List<MilestoneEndpoints.Milestone> Effective(List<Item> all) =>
        all.Where(m => !m.Disabled).Select(m => new MilestoneEndpoints.Milestone(m.Id, m.Names)).ToList();

    // Whether milestones apply in a project: on in Settings and in the project (migration 092).
    // An assembly of no project follows Settings alone.
    public static async Task<bool> EnabledForAsync(NpgsqlConnection conn, Guid? projectId)
    {
        if (!await MilestoneEndpoints.EnabledAsync(conn)) return false;
        if (projectId is not Guid p) return true;
        await using var cmd = new NpgsqlCommand("SELECT milestones_enabled FROM projects WHERE id = @p;", conn);
        cmd.Parameters.AddWithValue("p", p);
        return await cmd.ExecuteScalarAsync() is not bool on || on;
    }

    // What applies to an assembly of this project, or of no project (the company's list).
    public static async Task<List<MilestoneEndpoints.Milestone>> ForProjectAsync(NpgsqlConnection conn, Guid? projectId) =>
        projectId is Guid p ? Effective(await AllAsync(conn, p)) : await MilestoneEndpoints.ListAsync(conn);
}

// An assembly's progress from its entries, computed in one place for My work and the project view
// (the rules are described at the top of MyWorkEndpoints.cs).
static class ProgressCalc
{
    public sealed record Report(int? MilestoneId, int Percent, string? ReviewStatus);
    public sealed record MilestoneState(int Id, int Percent, bool Accepted, bool Skipped);
    public sealed record State(int OverallPercent, bool Done, int? CurrentMilestoneId, List<MilestoneState> Milestones);

    // `reports` oldest first.
    public static State Compute(IReadOnlyList<Report> reports, IReadOnlySet<int> skipped, IReadOnlyList<MilestoneEndpoints.Milestone> milestones)
    {
        if (milestones.Count == 0)
        {
            var last = reports.LastOrDefault();
            return new State(last?.Percent ?? 0, last is { Percent: 100, ReviewStatus: "accepted" }, null, []);
        }
        var states = milestones.Select(m =>
        {
            var last = reports.LastOrDefault(e => e.MilestoneId == m.Id);
            return new MilestoneState(m.Id, last?.Percent ?? 0, last?.ReviewStatus == "accepted", skipped.Contains(m.Id));
        }).ToList();
        var applicable = states.Where(x => !x.Skipped).ToList();
        return new State(
            applicable.Count == 0 ? 0 : (int)Math.Round(applicable.Average(x => (double)x.Percent)),
            applicable.Count > 0 && applicable.All(x => x.Percent == 100 && x.Accepted),
            applicable.FirstOrDefault(x => x.Percent < 100)?.Id,
            states);
    }

    public static object Json(State s) => new
    {
        overallPercent = s.OverallPercent,
        done = s.Done,
        currentMilestoneId = s.CurrentMilestoneId,
        milestones = s.Milestones.Select(x => (object)new { id = x.Id, percent = x.Percent, accepted = x.Accepted, skipped = x.Skipped }).ToArray(),
    };
}

static class ProjectMilestoneEndpoints
{
    public static void MapProjectMilestoneEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/projects/{id}/milestones -> { enabled, canEdit, milestones: [{ id, name, own, disabled, dueDate }] }
        app.MapGet("/api/projects/{projectId:guid}/milestones", async (Guid projectId, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, projectId))
                return ItemEndpoints.ProjectAccessForbidden();
            return await ReadAsync(conn, ctx, projectId) is { } body ? Results.Ok(body) : Results.NotFound();
        });

        // POST /api/projects/{id}/milestones   body: { name } -- a milestone of the project's own, last
        app.MapPost("/api/projects/{projectId:guid}/milestones", async (Guid projectId, HttpContext ctx, ProjectMilestoneRequest body) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await EditRefusalAsync(conn, ctx, projectId) is { } refused) return refused;
            if (CleanName(body.Name) is not { } name) return InvalidName(body.Name);
            await using var tx = await conn.BeginTransactionAsync();
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", projectId, tx);
            int id;
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO milestones (position, project_id)
                SELECT COALESCE(MAX(position), 0) + 1, @p FROM milestones WHERE project_id = @p
                RETURNING id;
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("p", projectId);
                id = (int)(await cmd.ExecuteScalarAsync())!;
            }
            await MilestoneEndpoints.WriteNamesAsync(conn, tx, id, new() { [await MainLanguageAsync(conn, tx, projectId)] = name });
            // In a project with its own order the new milestone goes last of it, as it does in
            // the default order.
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO project_milestones (project_id, milestone_id, position)
                SELECT @p, @m, MAX(position) + 1 FROM project_milestones WHERE project_id = @p
                HAVING MAX(position) IS NOT NULL;
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("p", projectId);
                cmd.Parameters.AddWithValue("m", id);
                await cmd.ExecuteNonQueryAsync();
            }
            await history.SaveAsync();
            await tx.CommitAsync();
            return Results.Ok(await ReadAsync(conn, ctx, projectId));
        });

        // PUT /api/projects/{id}/milestones/{milestoneId}   body: { name } -- renames one of the project's own
        app.MapPut("/api/projects/{projectId:guid}/milestones/{milestoneId:int}", async (Guid projectId, int milestoneId, HttpContext ctx, ProjectMilestoneRequest body) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await EditRefusalAsync(conn, ctx, projectId) is { } refused) return refused;
            if (CleanName(body.Name) is not { } name) return InvalidName(body.Name);
            await using var tx = await conn.BeginTransactionAsync();
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", projectId, tx);
            await using (var check = new NpgsqlCommand("SELECT 1 FROM milestones WHERE id = @id AND project_id = @p;", conn, tx))
            {
                check.Parameters.AddWithValue("id", milestoneId);
                check.Parameters.AddWithValue("p", projectId);
                if (await check.ExecuteScalarAsync() is null) return Results.NotFound();
            }
            await using (var del = new NpgsqlCommand("DELETE FROM milestone_texts WHERE milestone_id = @id;", conn, tx))
            {
                del.Parameters.AddWithValue("id", milestoneId);
                await del.ExecuteNonQueryAsync();
            }
            await MilestoneEndpoints.WriteNamesAsync(conn, tx, milestoneId, new() { [await MainLanguageAsync(conn, tx, projectId)] = name });
            await history.SaveAsync();
            await tx.CommitAsync();
            return Results.Ok(await ReadAsync(conn, ctx, projectId));
        });

        // DELETE /api/projects/{id}/milestones/{milestoneId} -- one of the project's own; entries
        // written against it stay, counting towards nothing (as for the company's milestones)
        app.MapDelete("/api/projects/{projectId:guid}/milestones/{milestoneId:int}", async (Guid projectId, int milestoneId, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await EditRefusalAsync(conn, ctx, projectId) is { } refused) return refused;
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", projectId);
            await using (var cmd = new NpgsqlCommand("DELETE FROM milestones WHERE id = @id AND project_id = @p;", conn))
            {
                cmd.Parameters.AddWithValue("id", milestoneId);
                cmd.Parameters.AddWithValue("p", projectId);
                if (await cmd.ExecuteNonQueryAsync() == 0) return Results.NotFound();
            }
            await MilestoneEndpoints.RenumberAsync(conn, null);
            await history.SaveAsync();
            return Results.Ok(await ReadAsync(conn, ctx, projectId));
        });

        // PATCH /api/projects/{id}/milestones/{milestoneId}   body: { disabled?, dueDate? }
        // Switches one of the company's milestones off or on for this project, and sets or clears
        // ("" or null with clearDueDate) the due date of any milestone of the project's list.
        app.MapPatch("/api/projects/{projectId:guid}/milestones/{milestoneId:int}", async (Guid projectId, int milestoneId, HttpContext ctx, ProjectMilestonePatch body) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await EditRefusalAsync(conn, ctx, projectId) is { } refused) return refused;

            bool own;
            await using (var check = new NpgsqlCommand("SELECT project_id IS NOT NULL FROM milestones WHERE id = @id AND (project_id IS NULL OR project_id = @p);", conn))
            {
                check.Parameters.AddWithValue("id", milestoneId);
                check.Parameters.AddWithValue("p", projectId);
                if (await check.ExecuteScalarAsync() is not bool o) return Results.NotFound();
                own = o;
            }
            if (body.Disabled == true && own)
                return Results.BadRequest("A milestone of the project's own is deleted, not switched off.");
            DateOnly? due = null;
            var setDue = body.DueDate is not null || body.ClearDueDate == true;
            if (!string.IsNullOrWhiteSpace(body.DueDate))
            {
                if (!DateOnly.TryParseExact(body.DueDate, "yyyy-MM-dd", out var d))
                    return Results.BadRequest("Give the due date as YYYY-MM-DD.");
                due = d;
            }

            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", projectId);
            await using (var cmd = new NpgsqlCommand($"""
                INSERT INTO project_milestones (project_id, milestone_id, disabled, due_date)
                VALUES (@p, @m, COALESCE(@disabled, false), @due)
                ON CONFLICT (project_id, milestone_id) DO UPDATE SET
                    disabled = COALESCE(@disabled, project_milestones.disabled)
                    {(setDue ? ", due_date = @due" : "")};
                """, conn))
            {
                cmd.Parameters.AddWithValue("p", projectId);
                cmd.Parameters.AddWithValue("m", milestoneId);
                cmd.Parameters.Add(new NpgsqlParameter("disabled", NpgsqlTypes.NpgsqlDbType.Boolean) { Value = (object?)body.Disabled ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("due", NpgsqlTypes.NpgsqlDbType.Date) { Value = (object?)due ?? DBNull.Value });
                await cmd.ExecuteNonQueryAsync();
            }
            await history.SaveAsync();
            return Results.Ok(await ReadAsync(conn, ctx, projectId));
        });

        // PUT /api/projects/{id}/milestones/order   body: { ids } -- every milestone of the project
        // (the company's, switched off or not, and its own), in the new order
        app.MapPut("/api/projects/{projectId:guid}/milestones/order", async (Guid projectId, HttpContext ctx, MilestoneOrderRequest body) =>
        {
            var ids = body.Ids ?? [];
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await EditRefusalAsync(conn, ctx, projectId) is { } refused) return refused;
            var existing = (await ProjectMilestones.AllAsync(conn, projectId)).Select(m => m.Id).ToHashSet();
            if (ids.Length != existing.Count || !ids.ToHashSet().SetEquals(existing))
                return Results.BadRequest("Give every milestone of the project exactly once.");
            await using var tx = await conn.BeginTransactionAsync();
            for (var i = 0; i < ids.Length; i++)
            {
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO project_milestones (project_id, milestone_id, position) VALUES (@p, @m, @pos)
                    ON CONFLICT (project_id, milestone_id) DO UPDATE SET position = @pos;
                    """, conn, tx);
                cmd.Parameters.AddWithValue("p", projectId);
                cmd.Parameters.AddWithValue("m", ids[i]);
                cmd.Parameters.AddWithValue("pos", i + 1);
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
            return Results.Ok(await ReadAsync(conn, ctx, projectId));
        });

        // PATCH /api/projects/{id}/milestones-enabled   body: { enabled } -- on or off in this project.
        // Its own endpoint: the switch at the top of the project's milestones saves at once.
        app.MapPatch("/api/projects/{projectId:guid}/milestones-enabled", async (Guid projectId, HttpContext ctx, MilestonesSwitchRequest body) =>
        {
            if (body.Enabled is null) return Results.BadRequest("Say whether milestones are on in this project.");
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await EditRefusalAsync(conn, ctx, projectId) is { } refused) return refused;
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", projectId);
            await using (var cmd = new NpgsqlCommand("UPDATE projects SET milestones_enabled = @on WHERE id = @p;", conn))
            {
                cmd.Parameters.AddWithValue("on", body.Enabled.Value);
                cmd.Parameters.AddWithValue("p", projectId);
                await cmd.ExecuteNonQueryAsync();
            }
            await history.SaveAsync();
            return Results.Ok(await ReadAsync(conn, ctx, projectId));
        });

        // GET /api/projects/{id}/milestone-progress
        //   -> { enabled, milestones: [{ id, name, dueDate, averagePercent, doneCount, applicableCount, late }],
        //        assemblies: [{ itemId, label, progress, children: [...] }] }
        // Every assembly of the project, as a tree of assemblies: one inside another (through the
        // BOM) is shown below it, wherever it is used; the rest are at the top. Per milestone, the
        // mean and the number done are over the assemblies it applies to (not "not applicable").
        app.MapGet("/api/projects/{projectId:guid}/milestone-progress", async (Guid projectId, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, projectId))
                return ItemEndpoints.ProjectAccessForbidden();
            if (await LanguagesAsync(conn, projectId) is not { } languages)
                return Results.NotFound();
            var (languageId, defaultLanguageId) = languages;

            var enabled = await ProjectMilestones.EnabledForAsync(conn, projectId);
            var all = await ProjectMilestones.AllAsync(conn, projectId);
            var milestones = enabled ? ProjectMilestones.Effective(all) : [];
            var due = all.ToDictionary(m => m.Id, m => m.DueDate);

            var assemblies = new List<(Guid Id, string Label)>();
            await using (var cmd = new NpgsqlCommand("""
                SELECT id, item_number, item_number_prefix, item_number_digits, item_number_with_name, file_name
                FROM items WHERE project_id = @p AND item_type = 'assembly'
                ORDER BY item_number NULLS LAST, file_name;
                """, conn))
            {
                cmd.Parameters.AddWithValue("p", projectId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    assemblies.Add((reader.GetGuid(0), ItemNumbering.RecordName(
                        reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetBoolean(4), reader.GetString(5))));
            }
            var ids = assemblies.Select(a => a.Id).ToArray();
            var idSet = ids.ToHashSet();

            var children = new Dictionary<Guid, List<Guid>>();
            var hasParent = new HashSet<Guid>();
            await using (var cmd = new NpgsqlCommand(
                "SELECT parent_id, child_id FROM item_relations WHERE parent_id = ANY(@ids) AND child_id = ANY(@ids) ORDER BY position;", conn))
            {
                cmd.Parameters.AddWithValue("ids", ids);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    if (!children.TryGetValue(reader.GetGuid(0), out var list)) children[reader.GetGuid(0)] = list = [];
                    list.Add(reader.GetGuid(1));
                    hasParent.Add(reader.GetGuid(1));
                }
            }

            var reports = new Dictionary<Guid, List<ProgressCalc.Report>>();
            await using (var cmd = new NpgsqlCommand(
                "SELECT item_id, milestone_id, percent, review_status FROM item_progress WHERE item_id = ANY(@ids) ORDER BY created_at, id;", conn))
            {
                cmd.Parameters.AddWithValue("ids", ids);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    if (!reports.TryGetValue(reader.GetGuid(0), out var list)) reports[reader.GetGuid(0)] = list = [];
                    list.Add(new(reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
                }
            }
            var skips = new Dictionary<Guid, HashSet<int>>();
            await using (var cmd = new NpgsqlCommand("SELECT item_id, milestone_id FROM item_milestone_skips WHERE item_id = ANY(@ids);", conn))
            {
                cmd.Parameters.AddWithValue("ids", ids);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    if (!skips.TryGetValue(reader.GetGuid(0), out var set)) skips[reader.GetGuid(0)] = set = [];
                    set.Add(reader.GetInt32(1));
                }
            }

            var states = assemblies.ToDictionary(a => a.Id, a => ProgressCalc.Compute(
                reports.GetValueOrDefault(a.Id) ?? [], skips.GetValueOrDefault(a.Id) ?? [], milestones));
            var labels = assemblies.ToDictionary(a => a.Id, a => a.Label);
            var today = DateOnly.FromDateTime(DateTime.Now);

            object Node(Guid id, HashSet<Guid> path) => new
            {
                itemId = id,
                label = labels[id],
                progress = ProgressCalc.Json(states[id]),
                children = (children.GetValueOrDefault(id) ?? [])
                    .Where(c => idSet.Contains(c) && !path.Contains(c))   // a cycle cannot happen, but never loop
                    .Select(c => Node(c, [.. path, c])).ToArray(),
            };

            return Results.Ok(new
            {
                enabled,
                milestones = milestones.Select(m =>
                {
                    var applicable = states.Values.Select(s => s.Milestones.First(x => x.Id == m.Id)).Where(x => !x.Skipped).ToList();
                    var doneCount = applicable.Count(x => x.Percent == 100 && x.Accepted);
                    var dueDate = due.GetValueOrDefault(m.Id);
                    return new
                    {
                        id = m.Id,
                        name = MilestoneEndpoints.NameIn(m, languageId, defaultLanguageId),
                        dueDate,
                        averagePercent = applicable.Count == 0 ? 0 : (int)Math.Round(applicable.Average(x => (double)x.Percent)),
                        doneCount,
                        applicableCount = applicable.Count,
                        late = dueDate is DateOnly d && d < today && doneCount < applicable.Count,
                    };
                }),
                assemblies = assemblies.Where(a => !hasParent.Contains(a.Id)).Select(a => Node(a.Id, [a.Id])),
            });
        });
    }

    private const string OnlyLead = "Only the project's lead or an administrator changes the project's milestones.";

    private static async Task<IResult?> EditRefusalAsync(NpgsqlConnection conn, HttpContext ctx, Guid projectId)
    {
        var me = (CurrentUser)ctx.Items["CurrentUser"]!;
        await using var cmd = new NpgsqlCommand("SELECT lead_user_id = @me FROM projects WHERE id = @p;", conn);
        cmd.Parameters.AddWithValue("me", me.Id);
        cmd.Parameters.AddWithValue("p", projectId);
        var lead = await cmd.ExecuteScalarAsync();
        if (lead is null) return Results.NotFound();
        if (me.Role == "admin" || lead is true) return null;
        return Results.Text(OnlyLead, statusCode: StatusCodes.Status403Forbidden);
    }

    private static async Task<bool> ProjectEnabledAsync(NpgsqlConnection conn, Guid projectId)
    {
        await using var cmd = new NpgsqlCommand("SELECT milestones_enabled FROM projects WHERE id = @p;", conn);
        cmd.Parameters.AddWithValue("p", projectId);
        return await cmd.ExecuteScalarAsync() is not bool on || on;
    }

    private static async Task<bool> CanEditAsync(NpgsqlConnection conn, HttpContext ctx, Guid projectId) =>
        await EditRefusalAsync(conn, ctx, projectId) is null;

    private static async Task<(int Language, int? Default)?> LanguagesAsync(NpgsqlConnection conn, Guid projectId)
    {
        await using var cmd = new NpgsqlCommand("SELECT main_language_id, default_project_language_id() FROM projects WHERE id = @p;", conn);
        cmd.Parameters.AddWithValue("p", projectId);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;
        return (reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1));
    }

    private static async Task<int> MainLanguageAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid projectId)
    {
        await using var cmd = new NpgsqlCommand("SELECT main_language_id FROM projects WHERE id = @p;", conn, tx);
        cmd.Parameters.AddWithValue("p", projectId);
        return (int)(await cmd.ExecuteScalarAsync())!;
    }

    private static string? CleanName(string? raw)
    {
        var name = (raw ?? "").Trim();
        return name.Length is 0 or > MilestoneEndpoints.MaxNameLength ? null : name;
    }

    private static IResult InvalidName(string? raw) =>
        (raw ?? "").Trim().Length > MilestoneEndpoints.MaxNameLength
            ? Results.BadRequest($"A milestone's name can be at most {MilestoneEndpoints.MaxNameLength} characters long.")
            : Results.BadRequest("Give the milestone a name.");

    private static async Task<object?> ReadAsync(NpgsqlConnection conn, HttpContext ctx, Guid projectId)
    {
        if (await LanguagesAsync(conn, projectId) is not { } languages)
            return null;
        var (languageId, defaultLanguageId) = languages;
        var all = await ProjectMilestones.AllAsync(conn, projectId);
        return new
        {
            enabled = await ProjectMilestones.EnabledForAsync(conn, projectId),
            companyEnabled = await MilestoneEndpoints.EnabledAsync(conn),
            projectEnabled = await ProjectEnabledAsync(conn, projectId),
            canEdit = await CanEditAsync(conn, ctx, projectId),
            milestones = all.Select(m => new
            {
                id = m.Id,
                name = MilestoneEndpoints.NameIn(new MilestoneEndpoints.Milestone(m.Id, m.Names), languageId, defaultLanguageId),
                own = m.Own,
                disabled = m.Disabled,
                dueDate = m.DueDate,
            }),
        };
    }
}

record ProjectMilestoneRequest(string? Name);
record ProjectMilestonePatch(bool? Disabled, string? DueDate, bool? ClearDueDate);
