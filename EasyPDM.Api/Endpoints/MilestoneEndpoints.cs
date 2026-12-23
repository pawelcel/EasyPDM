using Npgsql;

// Settings -> Milestones: the company's list of milestones of an assembly's work, in the order
// they are done (migration 088). Everyone reads it -- My work shows it -- and an administrator
// switches it on or off, adds, renames, reorders and deletes milestones. Names are per documentation
// language, as processes' are: the default language's is the name, the others are translations,
// and a project shows its milestones in its main language (NameIn). A milestone needs a name in
// the default language.
static class MilestoneEndpoints
{
    internal const int MaxNameLength = 100;

    public static void MapMilestoneEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/settings/milestones -> { enabled, milestones: [{ id, texts: [{ languageId, name }] }] }
        app.MapGet("/api/settings/milestones", async () =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return Results.Ok(await ReadAsync(conn));
        });

        // PATCH /api/settings/milestones   body: { enabled }
        app.MapPatch("/api/settings/milestones", async (HttpContext ctx, MilestonesSwitchRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx)) return AdminRequired();
            if (body.Enabled is null) return Results.BadRequest("Say whether milestones are on.");
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO system_state (id, milestones_enabled) VALUES (true, @on)
                ON CONFLICT (id) DO UPDATE SET milestones_enabled = @on;
                """, conn))
            {
                cmd.Parameters.AddWithValue("on", body.Enabled.Value);
                await cmd.ExecuteNonQueryAsync();
            }
            return Results.Ok(await ReadAsync(conn));
        });

        // POST /api/settings/milestones   body: { texts: [{ languageId, name }] } -- added as the last one
        app.MapPost("/api/settings/milestones", async (HttpContext ctx, MilestoneRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx)) return AdminRequired();
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await CleanTextsAsync(conn, body.Texts) is not { } names) return InvalidTexts(body.Texts);
            await using var tx = await conn.BeginTransactionAsync();
            int id;
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO milestones (position) SELECT COALESCE(MAX(position), 0) + 1 FROM milestones WHERE project_id IS NULL RETURNING id;", conn, tx))
                id = (int)(await cmd.ExecuteScalarAsync())!;
            await WriteNamesAsync(conn, tx, id, names);
            await tx.CommitAsync();
            return Results.Ok(await ReadAsync(conn));
        });

        // PUT /api/settings/milestones/{id}   body: { texts } -- replaces all its names
        app.MapPut("/api/settings/milestones/{id:int}", async (int id, HttpContext ctx, MilestoneRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx)) return AdminRequired();
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await CleanTextsAsync(conn, body.Texts) is not { } names) return InvalidTexts(body.Texts);
            await using var tx = await conn.BeginTransactionAsync();
            await using (var check = new NpgsqlCommand("SELECT 1 FROM milestones WHERE id = @id AND project_id IS NULL;", conn, tx))
            {
                check.Parameters.AddWithValue("id", id);
                if (await check.ExecuteScalarAsync() is null) return Results.NotFound();
            }
            await using (var del = new NpgsqlCommand("DELETE FROM milestone_texts WHERE milestone_id = @id;", conn, tx))
            {
                del.Parameters.AddWithValue("id", id);
                await del.ExecuteNonQueryAsync();
            }
            await WriteNamesAsync(conn, tx, id, names);
            await tx.CommitAsync();
            return Results.Ok(await ReadAsync(conn));
        });

        // DELETE /api/settings/milestones/{id} -- entries written against it stay, counting towards nothing
        app.MapDelete("/api/settings/milestones/{id:int}", async (int id, HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx)) return AdminRequired();
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using (var cmd = new NpgsqlCommand("DELETE FROM milestones WHERE id = @id AND project_id IS NULL;", conn))
            {
                cmd.Parameters.AddWithValue("id", id);
                if (await cmd.ExecuteNonQueryAsync() == 0) return Results.NotFound();
            }
            await RenumberAsync(conn, null);
            return Results.Ok(await ReadAsync(conn));
        });

        // PUT /api/settings/milestones/order   body: { ids: [...] } -- every milestone, in the new order
        app.MapPut("/api/settings/milestones/order", async (HttpContext ctx, MilestoneOrderRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx)) return AdminRequired();
            var ids = body.Ids ?? [];
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            var existing = new HashSet<int>();
            await using (var cmd = new NpgsqlCommand("SELECT id FROM milestones WHERE project_id IS NULL;", conn, tx))
            await using (var reader = await cmd.ExecuteReaderAsync())
                while (await reader.ReadAsync()) existing.Add(reader.GetInt32(0));
            if (ids.Length != existing.Count || !ids.ToHashSet().SetEquals(existing))
                return Results.BadRequest("Give every milestone exactly once.");
            for (var i = 0; i < ids.Length; i++)
            {
                await using var cmd = new NpgsqlCommand("UPDATE milestones SET position = @p WHERE id = @id;", conn, tx);
                cmd.Parameters.AddWithValue("p", i + 1);
                cmd.Parameters.AddWithValue("id", ids[i]);
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
            return Results.Ok(await ReadAsync(conn));
        });
    }

    private static IResult AdminRequired() =>
        Results.Text("Administrator rights required.", statusCode: StatusCodes.Status403Forbidden);

    // The names to keep: trimmed, empty ones dropped (no translation), only known languages, and
    // one in the default language. Null when they cannot be used; InvalidTexts says why.
    private static async Task<Dictionary<int, string>?> CleanTextsAsync(NpgsqlConnection conn, MilestoneText[]? input)
    {
        var languages = new Dictionary<int, bool>();
        await using (var cmd = new NpgsqlCommand("SELECT id, is_default FROM project_languages;", conn))
        await using (var reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync()) languages[reader.GetInt32(0)] = reader.GetBoolean(1);
        var names = new Dictionary<int, string>();
        foreach (var text in (input ?? []).OfType<MilestoneText>())
        {
            var name = (text.Name ?? "").Trim();
            if (name.Length == 0) continue;
            if (text.LanguageId is not int id || !languages.ContainsKey(id) || name.Length > MaxNameLength) return null;
            names[id] = name;
        }
        return names.Keys.Any(id => languages[id]) ? names : null;
    }

    private static IResult InvalidTexts(MilestoneText[]? input) =>
        (input ?? []).OfType<MilestoneText>().Any(t => (t.Name ?? "").Trim().Length > MaxNameLength)
            ? Results.BadRequest($"A milestone's name can be at most {MaxNameLength} characters long.")
            : Results.BadRequest("Give the milestone a name in the default documentation language.");

    internal static async Task WriteNamesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int id, Dictionary<int, string> names)
    {
        foreach (var (language, name) in names)
        {
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO milestone_texts (milestone_id, language_id, name) VALUES (@id, @lang, @name);", conn, tx);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("lang", language);
            cmd.Parameters.AddWithValue("name", name);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    // Positions 1..n without gaps, after a deletion.
    internal static async Task RenumberAsync(NpgsqlConnection conn, NpgsqlTransaction? tx)
    {
        await using var cmd = new NpgsqlCommand("""
            UPDATE milestones m SET position = r.n
            FROM (SELECT id, row_number() OVER (PARTITION BY project_id ORDER BY position, id) AS n FROM milestones) r
            WHERE r.id = m.id;
            """, conn, tx);
        await cmd.ExecuteNonQueryAsync();
    }

    public sealed record Milestone(int Id, Dictionary<int, string> Names);

    // A milestone's name in a language: that language's text, else the default language's, else any.
    public static string NameIn(Milestone m, int? languageId, int? defaultLanguageId) =>
        (languageId is int l && m.Names.TryGetValue(l, out var a)) ? a
        : (defaultLanguageId is int d && m.Names.TryGetValue(d, out var b)) ? b
        : m.Names.Values.FirstOrDefault() ?? "";

    public static async Task<bool> EnabledAsync(NpgsqlConnection conn)
    {
        await using var cmd = new NpgsqlCommand("SELECT milestones_enabled FROM system_state WHERE id = true;", conn);
        return await cmd.ExecuteScalarAsync() is not bool on || on;
    }

    // The company's milestones (Settings -> Milestones), without any project's own.
    public static async Task<List<Milestone>> ListAsync(NpgsqlConnection conn)
    {
        var list = new List<Milestone>();
        var byId = new Dictionary<int, Milestone>();
        await using var cmd = new NpgsqlCommand("""
            SELECT m.id, t.language_id, t.name
            FROM milestones m LEFT JOIN milestone_texts t ON t.milestone_id = m.id
            WHERE m.project_id IS NULL
            ORDER BY m.position, m.id, t.language_id;
            """, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var id = reader.GetInt32(0);
            if (!byId.TryGetValue(id, out var m))
            {
                byId[id] = m = new Milestone(id, []);
                list.Add(m);
            }
            if (!reader.IsDBNull(1)) m.Names[reader.GetInt32(1)] = reader.GetString(2);
        }
        return list;
    }

    private static async Task<object> ReadAsync(NpgsqlConnection conn) => new
    {
        enabled = await EnabledAsync(conn),
        milestones = (await ListAsync(conn)).Select(m => new
        {
            id = m.Id,
            texts = m.Names.Select(n => new { languageId = n.Key, name = n.Value }),
        }),
    };
}

record MilestonesSwitchRequest(bool? Enabled);
record MilestoneText(int? LanguageId, string? Name);
record MilestoneRequest(MilestoneText[]? Texts);
record MilestoneOrderRequest(int[]? Ids);
