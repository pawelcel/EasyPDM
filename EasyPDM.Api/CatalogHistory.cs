using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

// Who changed what in a project, client, manufacturer, process or material (catalog_history,
// migration 104). It looks at the whole entry before and after the change and writes down the
// difference, so a save that changed nothing leaves no trace, and what a change brings with it
// (a person without access leaves the team as well) is told too.
//
//     await using var history = await CatalogHistory.BeginAsync(conn, ctx, "client", id);
//     ... the change ...
//     await history.SaveAsync();
//
// The change and its history are one transaction: without SaveAsync nothing is saved at all.
// Not recorded: the order of milestones, and what a change elsewhere does to an entry (deleting a
// client clears it in its projects; a language or milestone of the company in Settings).
sealed class CatalogHistory : IAsyncDisposable
{
    private sealed record Row(string Part, string Key, string? Parent, string Label, Dictionary<string, string?> Fields);
    private sealed record Entry(string Change, string Part, string? Label, string? Field, string? Old, string? New);

    private readonly NpgsqlConnection _conn;
    private readonly NpgsqlTransaction? _own;
    private readonly Guid? _userId;
    private readonly string _kind;
    private readonly string? _id;
    private readonly List<Row> _before;

    private CatalogHistory(NpgsqlConnection conn, NpgsqlTransaction? own, Guid? userId, string kind, string? id, List<Row> before) =>
        (_conn, _own, _userId, _kind, _id, _before) = (conn, own, userId, kind, id, before);

    // id: null for an entry about to be created, then given to SaveAsync.
    // tx: the caller's transaction, which the caller also commits; without it one is opened here.
    public static async Task<CatalogHistory> BeginAsync(NpgsqlConnection conn, HttpContext ctx, string kind, object? id, NpgsqlTransaction? tx = null)
    {
        var own = tx is null ? await conn.BeginTransactionAsync() : null;
        try
        {
            var key = id?.ToString();
            if (key is not null)
            {
                // One change of an entry at a time, or the difference would contain somebody else's.
                // Not a lock of the row itself: that one would hold up saving the project's items.
                await using var hold = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('catalog_history/' || @kind || '/' || @id, 0));", conn);
                hold.Parameters.AddWithValue("kind", kind);
                hold.Parameters.AddWithValue("id", key);
                await hold.ExecuteNonQueryAsync();
            }
            return new(conn, own, (ctx.Items["CurrentUser"] as CurrentUser)?.Id, kind, key, await ReadAsync(conn, kind, key));
        }
        catch
        {
            if (own is not null)
                await own.DisposeAsync();
            throw;
        }
    }

    public async Task SaveAsync(object? newId = null)
    {
        var id = newId?.ToString() ?? _id ?? throw new InvalidOperationException("The history needs the id of what was created.");
        var after = await ReadAsync(_conn, _kind, id);
        var entries = Difference(_before, after);
        if (entries.Count > 0)
        {
            var name = (after.Find(r => r.Part == "") ?? _before.Find(r => r.Part == ""))?.Label ?? "";
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO catalog_history (kind, entity_id, entity_name, change, part, label, field, old_value, new_value, user_id)
                SELECT @kind, @id, @name, e.change, e.part, e.label, e.field, e.old, e.new, @user
                FROM unnest(@change, @part, @label, @field, @old, @new) WITH ORDINALITY AS e(change, part, label, field, old, new, n)
                ORDER BY e.n;
                """, _conn);
            cmd.Parameters.AddWithValue("kind", _kind);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("name", name);
            void Column(string column, Func<Entry, string?> value) =>
                cmd.Parameters.Add(new NpgsqlParameter(column, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = entries.Select(value).ToArray() });
            Column("change", e => e.Change);
            Column("part", e => e.Part);
            Column("label", e => e.Label);
            Column("field", e => e.Field);
            Column("old", e => e.Old);
            Column("new", e => e.New);
            cmd.Parameters.Add(new NpgsqlParameter("user", NpgsqlDbType.Uuid) { Value = (object?)_userId ?? DBNull.Value });
            await cmd.ExecuteNonQueryAsync();
        }
        if (_own is not null)
            await _own.CommitAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_own is not null)
            await _own.DisposeAsync();
    }

    private static List<Entry> Difference(List<Row> before, List<Row> after)
    {
        var was = before.Find(r => r.Part == "");
        var now = after.Find(r => r.Part == "");
        if (was is null)
            return now is null ? [] : [new("created", "", null, null, null, null)];
        if (now is null)
            return [new("deleted", "", null, null, null, null)];

        var result = new List<Entry>();
        var old = before.ToDictionary(r => r.Key);
        var current = after.ToDictionary(r => r.Key);
        foreach (var row in after)
        {
            if (!old.TryGetValue(row.Key, out var previous))
            {
                result.Add(new("added", row.Part, row.Label, null, null, null));
                continue;
            }
            foreach (var (field, value) in row.Fields)
            {
                var earlier = previous.Fields.GetValueOrDefault(field);
                if (earlier == value)
                    continue;
                var silent = row.Part == "contact" && field is "phone" or "email" or "address" or "position";
                result.Add(new("changed", row.Part, row.Part == "" ? null : previous.Label, field, silent ? null : earlier, silent ? null : value));
            }
        }
        // What went with its folder, branch or product type is not listed one by one.
        foreach (var row in before)
            if (!current.ContainsKey(row.Key) && (row.Parent is null || !old.ContainsKey(row.Parent) || current.ContainsKey(row.Parent)))
                result.Add(new("removed", row.Part, row.Label, null, null, null));
        return result;
    }

    private static async Task<List<Row>> ReadAsync(NpgsqlConnection conn, string kind, string? id)
    {
        var rows = new List<Row>();
        if (id is null)
            return rows;
        await using var cmd = new NpgsqlCommand(Sql[kind], conn);
        cmd.Parameters.AddWithValue("id", kind == "project" ? Guid.Parse(id) : int.Parse(id));
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            using var json = JsonDocument.Parse(reader.GetString(4));
            var fields = json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => p.Value.GetString() is { Length: > 0 } text ? text : null,
                _ => p.Value.GetRawText(),
            });
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3), fields));
        }
        return rows;
    }

    private const string ContactName = "COALESCE(NULLIF(btrim(concat_ws(' ', c.first_name, c.last_name)), ''), '-')";
    private const string ContactFields = $"jsonb_build_object('name', {ContactName}, 'position', c.position, 'phone', c.phone, 'email', c.email, 'address', c.address)";

    // Each row: what part of the entry it is ('' = the entry itself), its key, the key of what it lies
    // in, its name, and its fields.
    private static readonly Dictionary<string, string> Sql = new()
    {
        ["client"] = $"""
            SELECT '', '', NULL::text, name, jsonb_build_object('name', name, 'location', location)::text FROM clients WHERE id = @id
            UNION ALL
            SELECT 'name2', 'n' || id, NULL, name2, jsonb_build_object('name', name2, 'location', location)::text FROM client_name2 WHERE client_id = @id
            UNION ALL
            SELECT 'contact', 'c' || c.id, 'n' || c.name2_id, {ContactName}, {ContactFields}::text FROM client_contacts c WHERE c.client_id = @id
            UNION ALL
            SELECT node_type, 'f' || id, COALESCE('f' || parent_id, 'n' || name2_id), name, jsonb_build_object('name', name)::text FROM client_nodes WHERE client_id = @id;
            """,
        ["manufacturer"] = $"""
            SELECT '', '', NULL::text, name, jsonb_build_object('name', name)::text FROM manufacturers WHERE id = @id
            UNION ALL
            SELECT 'contact', 'c' || c.id, NULL, {ContactName}, {ContactFields}::text FROM manufacturer_contacts c WHERE c.manufacturer_id = @id
            UNION ALL
            SELECT 'product_type', 't' || id, NULL, name, jsonb_build_object('name', name)::text FROM manufacturer_product_types WHERE manufacturer_id = @id
            UNION ALL
            SELECT 'product_subtype', 's' || s.id, 't' || t.id, t.name || ' / ' || s.name, jsonb_build_object('name', s.name)::text
            FROM manufacturer_product_subtypes s JOIN manufacturer_product_types t ON t.id = s.product_type_id WHERE t.manufacturer_id = @id;
            """,
        // A process is called by its text in the default language, else in any; every text is a part.
        ["process"] = """
            SELECT '', '', NULL::text,
                   COALESCE((SELECT t.name FROM process_texts t WHERE t.process_id = p.id
                             ORDER BY t.language_id = default_project_language_id() DESC, t.language_id LIMIT 1), ''),
                   jsonb_build_object('for_parts', p.for_parts, 'for_assemblies', p.for_assemblies)::text
            FROM processes p WHERE p.id = @id
            UNION ALL
            SELECT 'text', 'l' || l.id, NULL, l.code || ': ' || t.name, jsonb_build_object('name', t.name, 'description', t.description)::text
            FROM process_texts t JOIN project_languages l ON l.id = t.language_id WHERE t.process_id = @id;
            """,
        ["material"] = """
            SELECT '', '', NULL::text, name, jsonb_build_object('name', name, 'group', group_name, 'subgroup', subgroup_name)::text FROM materials WHERE id = @id;
            """,
        ["project"] = $"""
            SELECT '', '', NULL::text, p.name, jsonb_build_object(
                'name', p.name, 'description', p.description, 'client', cl.name, 'client_name2', n.name2,
                'start_date', p.start_date, 'end_date', p.end_date, 'closed', p.closed,
                'lead_contact', CASE WHEN c.id IS NOT NULL THEN {ContactName} END,
                'lead_user', {UserNames.FullNameSql("u")},
                'main_language', l.name, 'multilingual', p.multilingual, 'milestones_enabled', p.milestones_enabled)::text
            FROM projects p
            LEFT JOIN clients cl ON cl.id = p.client_id
            LEFT JOIN client_name2 n ON n.id = p.client_name2_id
            LEFT JOIN client_contacts c ON c.id = p.lead_contact_id
            LEFT JOIN users u ON u.id = p.lead_user_id
            LEFT JOIN project_languages l ON l.id = p.main_language_id
            WHERE p.id = @id
            UNION ALL
            SELECT 'user', 'u' || u.id, NULL, {UserNames.FullNameSql("u")}, '{"{}"}'
            FROM project_users pu JOIN users u ON u.id = pu.user_id WHERE pu.project_id = @id
            UNION ALL
            SELECT 'team', 't' || t.id, NULL, {UserNames.FullNameSql("u")} || COALESCE(' (' || NULLIF(t.role, '') || ')', ''), jsonb_build_object('role', t.role)::text
            FROM project_team t JOIN users u ON u.id = t.user_id WHERE t.project_id = @id
            UNION ALL
            SELECT 'client_person', 'c' || pc.id, NULL, {ContactName} || COALESCE(' (' || NULLIF(pc.role, '') || ')', ''), jsonb_build_object('role', pc.role)::text
            FROM project_contacts pc JOIN client_contacts c ON c.id = pc.contact_id WHERE pc.project_id = @id
            UNION ALL
            SELECT 'language', 'l' || l.id, NULL, l.name, '{"{}"}'
            FROM project_language_links ll JOIN project_languages l ON l.id = ll.language_id WHERE ll.project_id = @id
            UNION ALL
            SELECT 'attachment', 'a' || id, NULL, file_name, '{"{}"}' FROM project_attachments WHERE project_id = @id
            UNION ALL
            SELECT 'milestone', 'm' || m.id, NULL, COALESCE(x.name, ''), jsonb_build_object(
                'name', x.name, 'disabled', COALESCE(pm.disabled, false), 'due_date', pm.due_date)::text
            FROM milestones m
            LEFT JOIN project_milestones pm ON pm.milestone_id = m.id AND pm.project_id = @id
            LEFT JOIN LATERAL (SELECT t.name FROM milestone_texts t WHERE t.milestone_id = m.id
                ORDER BY t.language_id = (SELECT main_language_id FROM projects WHERE id = @id) DESC NULLS LAST,
                         t.language_id = default_project_language_id() DESC, t.language_id LIMIT 1) x ON true
            WHERE m.project_id = @id OR (m.project_id IS NULL AND EXISTS (SELECT 1 FROM projects WHERE id = @id));
            """,
    };

    // The newest entries: of one entry of the catalog, or without an id of the whole catalog, where
    // also the deleted ones are found.
    public static async Task<List<object>> ListAsync(NpgsqlConnection conn, string kind, object? id = null)
    {
        await using var cmd = new NpgsqlCommand($"""
            SELECT h.id, h.entity_name, h.change, h.part, h.label, h.field, h.old_value, h.new_value, {UserNames.FullNameSql("u")}, h.at
            FROM catalog_history h LEFT JOIN users u ON u.id = h.user_id
            WHERE h.kind = @kind {(id is null ? "" : "AND h.entity_id = @id")}
            ORDER BY h.id DESC LIMIT 500;
            """, conn);
        cmd.Parameters.AddWithValue("kind", kind);
        if (id is not null)
            cmd.Parameters.AddWithValue("id", id.ToString()!);
        var result = new List<object>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            string? S(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            result.Add(new
            {
                id = reader.GetInt64(0), entityName = reader.GetString(1), change = reader.GetString(2), part = reader.GetString(3),
                label = S(4), field = S(5), oldValue = S(6), newValue = S(7), userName = S(8), at = reader.GetDateTime(9),
            });
        }
        return result;
    }

    // "Clear database" in Settings clears the history with the catalog.
    public static async Task ClearAsync(NpgsqlConnection conn, string kind)
    {
        await using var cmd = new NpgsqlCommand("DELETE FROM catalog_history WHERE kind = @kind;", conn);
        cmd.Parameters.AddWithValue("kind", kind);
        await cmd.ExecuteNonQueryAsync();
    }
}

static class CatalogHistoryEndpoints
{
    public static void MapCatalogHistoryEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/projects/{id}/history -> newest first:
        //   [{ id, entityName, change, part, label, field, oldValue, newValue, userName, at }]
        app.MapGet("/api/projects/{id:guid}/history", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, id))
                return ItemEndpoints.ProjectAccessForbidden();
            return Results.Ok(await CatalogHistory.ListAsync(conn, "project", id));
        });

        // GET /api/{catalog}/{id}/history -> the same, of one entry
        foreach (var (path, kind) in new[] { ("clients", "client"), ("manufacturers", "manufacturer"), ("processes", "process"), ("materials", "material") })
            app.MapGet($"/api/{path}/{{id:int}}/history", async (int id) =>
            {
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync();
                return Results.Ok(await CatalogHistory.ListAsync(conn, kind, id));
            });

        // GET /api/{catalog}/history -> the same, of the whole catalog, the deleted entries included
        foreach (var (path, kind) in new[] { ("manufacturers", "manufacturer"), ("processes", "process"), ("materials", "material") })
            app.MapGet($"/api/{path}/history", async () =>
            {
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync();
                return Results.Ok(await CatalogHistory.ListAsync(conn, kind));
            });
    }
}
