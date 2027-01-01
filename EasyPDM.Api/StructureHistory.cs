using Npgsql;

// Writes who changed the structure into the history of the item concerned (item_change_history,
// migration 103), always in the transaction of the change itself. A line of a BOM goes to the
// assembly. A folder has no history, so what is put in it or taken out says so in its own.
// Only real changes: a CAD add-on sends the whole BOM on every save, mostly unchanged.
// The order of the lines (L.p.) is not recorded.
static class StructureHistory
{
    // The component as it is called now, written as in the tree; a later change of its name does not
    // reach old entries.
    private const string Label =
        "COALESCE(item_number_label(c.item_number_prefix, c.item_number, c.item_number_digits) || '(' || c.file_name || ')', c.file_name)";

    // before/after: the quantity, null where there is no link.
    public static async Task LinkAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid parentId, Guid childId,
        decimal? before, decimal? after, Guid? userId)
    {
        if (before == after)
            return;
        await using var cmd = new NpgsqlCommand($"""
            INSERT INTO item_change_history (item_id, change, prop_key, old_value, new_value, user_id)
            SELECT p.id, CASE WHEN @before IS NULL THEN 'bom_added' WHEN @after IS NULL THEN 'bom_removed' ELSE 'bom_quantity' END,
                   {Label}, trim_scale(@before)::text, trim_scale(@after)::text, @user
            FROM items_all p, items_all c
            WHERE p.id = @parent AND c.id = @child AND p.item_type = 'assembly'
            UNION ALL
            SELECT c.id, CASE WHEN @before IS NULL THEN 'folder_added' ELSE 'folder_removed' END,
                   NULL, CASE WHEN @after IS NULL THEN p.file_name END, CASE WHEN @before IS NULL THEN p.file_name END, @user
            FROM items_all p, items_all c
            WHERE p.id = @parent AND c.id = @child AND p.item_type = 'folder' AND c.item_type IN ('part', 'assembly', 'drawing')
              AND (@before IS NULL OR @after IS NULL);
            """, conn, tx);
        cmd.Parameters.AddWithValue("parent", parentId);
        cmd.Parameters.AddWithValue("child", childId);
        cmd.Parameters.Add(new NpgsqlParameter("before", NpgsqlTypes.NpgsqlDbType.Numeric) { Value = (object?)before ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("after", NpgsqlTypes.NpgsqlDbType.Numeric) { Value = (object?)after ?? DBNull.Value });
        AddUser(cmd, userId);
        await cmd.ExecuteNonQueryAsync();
    }

    // The whole BOMs of assemblies that have just been created with them.
    public static async Task NewBomsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IEnumerable<Guid> assemblies, Guid? userId)
    {
        await using var cmd = new NpgsqlCommand($"""
            INSERT INTO item_change_history (item_id, change, prop_key, new_value, user_id)
            SELECT r.parent_id, 'bom_added', {Label}, trim_scale(r.quantity)::text, @user
            FROM item_relations r JOIN items_all c ON c.id = r.child_id
            WHERE r.parent_id = ANY(@ids) ORDER BY r.parent_id, r.position;
            """, conn, tx);
        cmd.Parameters.AddWithValue("ids", assemblies.ToArray());
        AddUser(cmd, userId);
        await cmd.ExecuteNonQueryAsync();
    }

    // The links that deleting `ids` is about to break, for the items that stay.
    public static async Task DeletionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, List<Guid> ids, Guid? userId)
    {
        await using var cmd = new NpgsqlCommand($"""
            INSERT INTO item_change_history (item_id, change, prop_key, old_value, user_id)
            SELECT CASE p.item_type WHEN 'assembly' THEN p.id ELSE c.id END,
                   CASE p.item_type WHEN 'assembly' THEN 'bom_removed' ELSE 'folder_removed' END,
                   CASE p.item_type WHEN 'assembly' THEN {Label} END,
                   CASE p.item_type WHEN 'assembly' THEN trim_scale(r.quantity)::text ELSE p.file_name END, @user
            FROM item_relations r
            JOIN items_all p ON p.id = r.parent_id
            JOIN items_all c ON c.id = r.child_id
            WHERE {BrokenLink};
            """, conn, tx);
        cmd.Parameters.AddWithValue("ids", ids.ToArray());
        AddUser(cmd, userId);
        await cmd.ExecuteNonQueryAsync();
    }

    // Of relations r between p and c: those whose loss DeletionAsync records.
    public const string BrokenLink = """
        ((p.item_type = 'assembly' AND r.child_id = ANY(@ids) AND NOT r.parent_id = ANY(@ids))
          OR (p.item_type = 'folder' AND r.parent_id = ANY(@ids) AND NOT r.child_id = ANY(@ids)
              AND c.item_type IN ('part', 'assembly', 'drawing')))
        """;

    // Called before the change, with the items about to be moved.
    public static async Task ProjectAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IEnumerable<Guid> ids, Guid? projectId, Guid? userId)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO item_change_history (item_id, change, old_value, new_value, user_id)
            SELECT i.id, 'project', o.name, n.name, @user
            FROM items_all i
            LEFT JOIN projects o ON o.id = i.project_id
            LEFT JOIN projects n ON n.id = @project
            WHERE i.id = ANY(@ids) AND i.item_type IN ('part', 'assembly', 'drawing') AND i.project_id IS DISTINCT FROM @project;
            """, conn, tx);
        cmd.Parameters.AddWithValue("ids", ids.ToArray());
        cmd.Parameters.Add(new NpgsqlParameter("project", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)projectId ?? DBNull.Value });
        AddUser(cmd, userId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static void AddUser(NpgsqlCommand cmd, Guid? userId) =>
        cmd.Parameters.Add(new NpgsqlParameter("user", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)userId ?? DBNull.Value });
}
