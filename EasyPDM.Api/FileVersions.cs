using Npgsql;

// Earlier versions of CAD files, drawings and ordinary attachments (Word, Excel...).
//
// Files of different revisions always stay side by side. A file sent
// again for the SAME revision replaces the one before it, which is then deleted -- unless this is
// turned on (Settings -> File storage, off by default). Then the replaced file stays where it is in
// the storage and its entry moves from item_attachments to item_file_versions, so it can be
// downloaded, and put back while the item is in progress.
//
// Ordinary attachments have no role. While this is off, two of one name lie side by side, as they always
// did; while it is on, the newer one replaces the older.
//
// Not kept are the STEP, PDF and pictures made from the CAD file, and only files are: the BOM and the
// properties always show the current state.
static class FileVersions
{
    public static async Task<(bool Keep, int? Limit)> GetSettingAsync(NpgsqlConnection conn, NpgsqlTransaction? tx = null)
    {
        await using var cmd = new NpgsqlCommand("SELECT keep_file_versions, file_versions_limit FROM system_state WHERE id;", conn, tx);
        await using var reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetBoolean(0), reader.IsDBNull(1) ? null : reader.GetInt32(1)) : (false, null);
    }

    // Before these attachments are deleted, in the same transaction: enters those worth keeping as
    // versions. Returns the paths whose files must stay, and the paths of versions over the limit,
    // whose rows are gone and whose files go after the commit.
    //
    // Not kept: a file with the same content as the new one, one the new one was written over (a
    // macro that shares the disk with the server), and one that is not there.
    // `always`: restoring a version must never lose the file it replaces, whatever the setting is.
    public static async Task<(HashSet<string> Kept, List<string> Dropped)> KeepAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid[] attachmentIds, string? newHash, string? newPath, Guid userId, bool always = false)
    {
        var kept = new HashSet<string>(StringComparer.Ordinal);
        var dropped = new List<string>();
        var (keep, limit) = await GetSettingAsync(conn, tx);
        if (!keep && !always)
            return (kept, dropped);

        var found = new List<(Guid Id, Guid ItemId, string Name, string Path)>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT id, item_id, file_name, file_path FROM item_attachments
            WHERE id = ANY(@ids) AND (preview_role IS NULL OR preview_role IN ('cad', 'drawing'))
              AND (@hash::text IS NULL OR file_hash IS NULL OR upper(file_hash) <> upper(@hash))
              AND (@path::text IS NULL OR fold_case(file_path) <> fold_case(@path));
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("ids", attachmentIds);
            cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)newHash ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("path", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)newPath ?? DBNull.Value });
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                found.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3)));
        }

        foreach (var (id, itemId, name, path) in found.Where(f => File.Exists(f.Path)))
        {
            // The stamp of a file registered from the shared disk is only in item_cad_versions.
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO item_file_versions (item_id, preview_role, file_name, file_path, file_hash, file_size,
                                                revision_number, content_version, uploaded_at, uploaded_by, replaced_by)
                SELECT a.item_id, a.preview_role, a.file_name, a.file_path, a.file_hash, a.file_size, a.revision_number,
                       COALESCE(a.content_version, (SELECT v.content_version FROM item_cad_versions v
                                                    WHERE v.attachment_id = a.id ORDER BY v.uploaded_at DESC LIMIT 1)),
                       a.uploaded_at, a.uploaded_by, @userId
                FROM item_attachments a WHERE a.id = @id
                ON CONFLICT (file_path) DO NOTHING;
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("userId", userId);
                await cmd.ExecuteNonQueryAsync();
            }
            kept.Add(path);

            if (limit is null)
                continue;
            await using (var cmd = new NpgsqlCommand("""
                DELETE FROM item_file_versions WHERE id IN (
                    SELECT id FROM item_file_versions
                    WHERE item_id = @itemId AND fold_case(file_name) = fold_case(@name)
                      AND revision_number IS NOT DISTINCT FROM (SELECT revision_number FROM item_attachments WHERE id = @id)
                      AND preview_role IS NOT DISTINCT FROM (SELECT preview_role FROM item_attachments WHERE id = @id)
                    ORDER BY replaced_at DESC, uploaded_at DESC NULLS LAST, id OFFSET @limit)
                RETURNING file_path;
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("itemId", itemId);
                cmd.Parameters.AddWithValue("name", name);
                cmd.Parameters.AddWithValue("limit", limit.Value);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    dropped.Add(reader.GetString(0));
            }
        }
        kept.ExceptWith(dropped);
        return (kept, dropped);
    }

    // A macro that shares the disk wrote its file over a version kept earlier: what the entry
    // describes is gone.
    public static async Task ForgetOverwrittenAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, string path)
    {
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM item_file_versions WHERE item_id = @itemId AND fold_case(file_path) = fold_case(@path);", conn, tx);
        cmd.Parameters.AddWithValue("itemId", itemId);
        cmd.Parameters.AddWithValue("path", path);
        await cmd.ExecuteNonQueryAsync();
    }
}
