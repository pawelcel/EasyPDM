using Npgsql;

// The recycle bin (migration 089). `items` is a view of the items not in the bin, over the table
// items_all; this class is the code that deliberately works on items_all.
//
// Moving to the bin marks the rows (deleted_at/deleted_by/deleted_batch) and moves their structure
// links out of item_relations into recycle_bin_relations, so every other query -- trees, BOMs,
// "where used", roots -- behaves as if the items were gone. Nothing else is touched: attachments,
// history, tags, assignees and files stay where they are, which is what makes restoring exact.
// Deleting for good (Purge) is the old immediate delete: the rows go, their cascades with them,
// and the files are removed from the storage.
static class RecycleBin
{
    // How many days deleted items wait in the bin; 0 = the bin is off.
    public static async Task<int> GetDaysAsync(NpgsqlConnection conn, NpgsqlTransaction? tx = null)
    {
        await using var cmd = new NpgsqlCommand("SELECT recycle_bin_days FROM system_state LIMIT 1;", conn, tx);
        return await cmd.ExecuteScalarAsync() is int days ? days : 30;
    }

    // What deleting `id` takes with it. A folder OWNS its contents, so they go too -- except
    // anything that is also in a folder or assembly outside the deleted subtree, which survives
    // (and so does everything below a survivor). An assembly only USES its components: deleting it
    // takes only itself, its components lose that one link.
    //
    // "descendants" = wszystko osiągalne z @id, ale schodzimy w dół WYŁĄCZNIE przez
    // FOLDERY. To rozróżnienie wynika wprost z modelu struktury: Folder to kontener,
    // który swoją zawartość POSIADA (usunięcie folderu bez zawartości zostawiałoby ją
    // bez żadnego miejsca w strukturze), natomiast Złożenie swoich komponentów tylko
    // UŻYWA -- relacja BOM mówi "wchodzi w skład", nie "należy do". Część/Złożenie to
    // samodzielny byt katalogowy: ma własny numer z globalnej sekwencji, rewizje,
    // historię, właściciela i załączniki, i może wejść w skład dowolnego innego
    // złożenia (także dopiero w przyszłości). Kasowanie go tylko dlatego, że akurat
    // ktoś usunął jedno ze złożeń, w których był użyty, kasowało dane, których admin
    // nigdy nie chciał ruszyć (zgłoszone w praktyce: usunięcie Szuflady zabierało ze
    // sobą Płyty). Usunięcie Złożenia kasuje więc TYLKO je samo -- jego komponenty
    // zostają, tracąc jedynie tę jedną relację (kaskada ON DELETE na item_relations),
    // dokładnie tak jak przy "Usuń ze struktury".
    //
    // "survivors" chroni dodatkowo zawartość kasowanych FOLDERÓW: element ma zostać
    // skasowany TYLKO jeśli WSZYSCY jego rodzice też zostaną skasowani (żaden rodzic
    // nie "przeżywa") -- to wymaga fixpointu, bo przeżycie jest zaraźliwe w dół:
    // jeśli rodzic X przeżywa, to każde jego dziecko w tym poddrzewie też przeżywa
    // (relacja (X, dziecko) zostaje, bo X nie jest kasowany). Liczone jako rosnący
    // fixpoint: baza -- element ma rodzica SPOZA descendants (współdzielenie z
    // zupełnie inną gałęzią) -- krok rekurencyjny -- dziecko elementu, który już
    // wiadomo, że przeżywa, też przeżywa. @id sam nigdy nie trafia do survivors
    // (jest kasowany bezwarunkowo, to jawny cel operacji).
    public static async Task<List<Guid>> DeletionSetAsync(NpgsqlConnection conn, Guid id, NpgsqlTransaction? tx = null)
    {
        const string sql = """
            WITH RECURSIVE descendants AS (
                SELECT @id::uuid AS item_id
                UNION
                SELECT ir.child_id FROM item_relations ir
                JOIN descendants d ON ir.parent_id = d.item_id
                JOIN items parent ON parent.id = ir.parent_id
                WHERE parent.item_type = 'folder'
            ),
            survivors AS (
                SELECT ir.child_id AS item_id
                FROM item_relations ir
                WHERE ir.child_id IN (SELECT item_id FROM descendants WHERE item_id <> @id)
                  AND ir.parent_id NOT IN (SELECT item_id FROM descendants)
                UNION
                SELECT ir.child_id
                FROM item_relations ir
                JOIN survivors s ON ir.parent_id = s.item_id
                WHERE ir.child_id IN (SELECT item_id FROM descendants WHERE item_id <> @id)
            )
            SELECT i.id FROM items i
            JOIN descendants d ON d.item_id = i.id
            WHERE d.item_id = @id OR d.item_id NOT IN (SELECT item_id FROM survivors);
            """;
        var ids = new List<Guid>();
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            ids.Add(reader.GetGuid(0));
        return ids;
    }

    // The assemblies in review or released that would lose a component with `ids`: names with the
    // revision. One that is deleted along with them does not count.
    public static async Task<List<string>> ApprovedAssembliesUsingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, List<Guid> ids)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT p.item_number, p.item_number_prefix, p.item_number_digits, p.item_number_with_name, p.file_name, p.revision_number
            FROM items p
            WHERE p.item_type = 'assembly' AND p.status IN ('sprawdzany', 'wydany') AND NOT (p.id = ANY(@ids))
              AND p.id IN (SELECT parent_id FROM item_relations WHERE child_id = ANY(@ids))
            ORDER BY p.item_number NULLS LAST, p.file_name;
            """, conn, tx);
        cmd.Parameters.AddWithValue("ids", ids.ToArray());
        var names = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var name = ItemNumbering.RecordName(
                reader.IsDBNull(0) ? null : reader.GetInt32(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetBoolean(3),
                reader.GetString(4));
            names.Add(reader.IsDBNull(5) ? name : $"{name}.{RevisionLabeling.Label(reader.GetInt32(5))}");
        }
        return names;
    }

    // Puts `ids` (a deletion set, rootId first among them) in the bin as one deletion. Returns the
    // batch id. Runs in the caller's transaction.
    public static async Task<Guid> MoveToBinAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid rootId, List<Guid> ids, Guid? userId)
    {
        var batchId = Guid.NewGuid();
        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO recycle_bin_batches (id, root_item_id, deleted_by) VALUES (@b, @root, @u);", conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            cmd.Parameters.AddWithValue("root", rootId);
            cmd.Parameters.AddWithValue("u", (object?)userId ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = new NpgsqlCommand(
            """
            UPDATE items_all SET deleted_at = now(), deleted_by = @u, deleted_batch = @b
            WHERE id = ANY(@ids) AND deleted_at IS NULL;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            cmd.Parameters.AddWithValue("u", (object?)userId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ids", ids.ToArray());
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = new NpgsqlCommand(
            $"""
            INSERT INTO recycle_bin_relations (batch_id, parent_id, child_id, quantity, position, in_history)
            SELECT @b, r.parent_id, r.child_id, r.quantity, r.position, {StructureHistory.BrokenLink}
            FROM item_relations r
            JOIN items_all p ON p.id = r.parent_id
            JOIN items_all c ON c.id = r.child_id
            WHERE r.parent_id = ANY(@ids) OR r.child_id = ANY(@ids);
            DELETE FROM item_relations WHERE parent_id = ANY(@ids) OR child_id = ANY(@ids);
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            cmd.Parameters.AddWithValue("ids", ids.ToArray());
            await cmd.ExecuteNonQueryAsync();
        }
        return batchId;
    }

    // Takes one deletion out of the bin. Null when there is no such deletion, otherwise how many
    // structure links were left out, for two reasons; the items come back either way:
    //   Loops     the link would have closed a loop: while B (in A, holding C) was in the bin, A
    //             may have been put under C.
    //   Released  the assembly was reviewed or released without the item since, and is not in
    //             progress now: its approved BOM would change without a new revision. One that was
    //             released already when the item was deleted gets it back, as it was approved.
    //
    // Its items become visible again, and its structure links go back where both ends now exist.
    // A link whose other end sits in the bin from ANOTHER deletion is handed over to that deletion,
    // so it comes back with it (delete a part, then its folder, restore the part, then the folder:
    // the part ends up in the folder again). A link whose other end was deleted for good is
    // dropped. A position the parent has given to something else meanwhile becomes the next free one.
    public static async Task<(int Loops, int Released)?> RestoreAsync(NpgsqlConnection conn, Guid batchId, Guid? userId)
    {
        await using var tx = await conn.BeginTransactionAsync();

        await using (var cmd = new NpgsqlCommand("SELECT 1 FROM recycle_bin_batches WHERE id = @b FOR UPDATE;", conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            if (await cmd.ExecuteScalarAsync() is null)
                return null;
        }
        await StructureEndpoints.LockStructureAsync(conn, tx);

        await using (var cmd = new NpgsqlCommand(
            "UPDATE items_all SET deleted_at = NULL, deleted_by = NULL, deleted_batch = NULL WHERE deleted_batch = @b;", conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            await cmd.ExecuteNonQueryAsync();
        }

        // Held as by every other change of a BOM (ItemEndpoints.LockForEditAsync): none of these
        // assemblies is approved between the question below and the links put back after it.
        await using (var cmd = new NpgsqlCommand(
            """
            SELECT 1 FROM items_all WHERE id IN (SELECT parent_id FROM recycle_bin_relations WHERE batch_id = @b)
            ORDER BY id FOR NO KEY UPDATE;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            await cmd.ExecuteNonQueryAsync();
        }

        // Before the hand-over below, so that a link given to another deletion was checked as well.
        int released;
        await using (var cmd = new NpgsqlCommand(
            """
            DELETE FROM recycle_bin_relations r
            USING recycle_bin_batches b, items_all p
            WHERE r.batch_id = @b AND b.id = r.batch_id AND p.id = r.parent_id
              AND p.item_type = 'assembly' AND p.status <> 'w_pracy'
              AND EXISTS (SELECT 1 FROM item_status_history h
                          WHERE h.item_id = p.id AND h.changed_at > b.deleted_at
                            AND h.to_status IN ('sprawdzany', 'wydany'));
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            released = await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO recycle_bin_relations (batch_id, parent_id, child_id, quantity, position, in_history)
            SELECT COALESCE(p.deleted_batch, c.deleted_batch), r.parent_id, r.child_id, r.quantity, r.position, r.in_history
            FROM recycle_bin_relations r
            JOIN items_all p ON p.id = r.parent_id
            JOIN items_all c ON c.id = r.child_id
            WHERE r.batch_id = @b AND (p.deleted_at IS NOT NULL OR c.deleted_at IS NOT NULL)
            ON CONFLICT DO NOTHING;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            await cmd.ExecuteNonQueryAsync();
        }

        var links = new List<(Guid Parent, Guid Child, decimal? Quantity, int Position, bool InHistory)>();
        await using (var cmd = new NpgsqlCommand(
            """
            SELECT r.parent_id, r.child_id, r.quantity, r.position, r.in_history
            FROM recycle_bin_relations r
            JOIN items p ON p.id = r.parent_id
            JOIN items c ON c.id = r.child_id
            WHERE r.batch_id = @b
            ORDER BY r.parent_id, r.position;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                links.Add((reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetDecimal(2), reader.GetInt32(3), reader.GetBoolean(4)));
        }

        var loops = 0;
        foreach (var (parent, child, quantity, position, inHistory) in links)
        {
            if (await StructureEndpoints.WouldCloseLoopAsync(conn, tx, parent, child))
            {
                loops++;
                continue;
            }
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO item_relations (parent_id, child_id, quantity, position)
                SELECT @p, @c, @q,
                       CASE WHEN EXISTS (SELECT 1 FROM item_relations WHERE parent_id = @p AND position = @pos)
                            THEN (SELECT COALESCE(MAX(position), 0) + 1 FROM item_relations WHERE parent_id = @p)
                            ELSE @pos END
                ON CONFLICT (parent_id, child_id) DO NOTHING;
                """, conn, tx);
            cmd.Parameters.AddWithValue("p", parent);
            cmd.Parameters.AddWithValue("c", child);
            cmd.Parameters.AddWithValue("q", (object?)quantity ?? DBNull.Value);
            cmd.Parameters.AddWithValue("pos", position);
            if (await cmd.ExecuteNonQueryAsync() == 1 && inHistory)
                await StructureHistory.LinkAsync(conn, tx, parent, child, null, quantity ?? 1, userId);
        }

        await using (var cmd = new NpgsqlCommand("DELETE FROM recycle_bin_batches WHERE id = @b;", conn, tx))
        {
            cmd.Parameters.AddWithValue("b", batchId);
            await cmd.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return (loops, released);
    }

    // Deletes the given items for good -- rows and their cascades -- whether in the bin or not.
    // The rows only; the files go after the commit (DeleteFiles), when nothing can bring the rows back.
    internal static async Task<(int Deleted, List<string> Files)> DeleteRowsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, List<Guid> ids)
    {
        if (ids.Count == 0)
            return (0, []);

        // A part's or assembly's CAD file (and its STEP/PDF/model previews) lives in
        // item_attachments, not items_all.file_path (that is only for Files), and client
        // verification and reported problems have attachments of their own; the cascades remove those rows but not the
        // files, so all paths are collected before the delete.
        var filePaths = new List<string>();
        await using (var cmd = new NpgsqlCommand(
            """
            SELECT file_path FROM items_all WHERE id = ANY(@ids) AND file_path IS NOT NULL
            UNION ALL
            SELECT file_path FROM item_attachments WHERE item_id = ANY(@ids)
            UNION ALL
            SELECT file_path FROM item_file_versions WHERE item_id = ANY(@ids)
            UNION ALL
            SELECT f.file_path FROM item_candidate_files f JOIN item_candidates c ON c.id = f.candidate_id WHERE c.item_id = ANY(@ids)
            UNION ALL
            SELECT a.file_path
            FROM item_client_verification_attachments a
            JOIN item_client_verifications v ON v.id = a.verification_id
            WHERE v.item_id = ANY(@ids)
            UNION ALL
            SELECT a.file_path
            FROM item_problem_attachments a
            JOIN item_problems p ON p.id = a.problem_id
            WHERE p.item_id = ANY(@ids);
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("ids", ids.ToArray());
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                filePaths.Add(reader.GetString(0));
        }

        int deleted;
        await using (var cmd = new NpgsqlCommand("DELETE FROM items_all WHERE id = ANY(@ids);", conn, tx))
        {
            cmd.Parameters.AddWithValue("ids", ids.ToArray());
            deleted = await cmd.ExecuteNonQueryAsync();
        }
        return (deleted, filePaths);
    }

    internal static void DeleteFiles(List<string> paths)
    {
        foreach (var path in paths)
        {
            StoredFiles.Delete(path);
        }
    }

    // Deletes for good the items of the given deletions (null = every deletion in the bin).
    //
    // The deletions are locked before their items are read, as RestoreAsync locks the one it
    // restores: whichever comes second waits, and then finds what the first one left. Reading the
    // items first and deleting them afterwards used to delete an item restored in between.
    public static async Task<int> PurgeBatchesAsync(NpgsqlConnection conn, Guid[]? batchIds)
    {
        await using var tx = await conn.BeginTransactionAsync();
        async Task<List<Guid>> IdsAsync(string sql, Guid[]? batches)
        {
            var found = new List<Guid>();
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            if (batches is not null)
                cmd.Parameters.AddWithValue("b", batches);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                found.Add(reader.GetGuid(0));
            return found;
        }

        var locked = await IdsAsync(
            $"SELECT id FROM recycle_bin_batches {(batchIds is null ? "" : "WHERE id = ANY(@b)")} ORDER BY id FOR UPDATE;", batchIds);
        var ids = await IdsAsync("SELECT id FROM items_all WHERE deleted_batch = ANY(@b);", locked.ToArray());
        var (deleted, files) = await DeleteRowsAsync(conn, tx, ids);

        // A deletion whose items are all gone has nothing left to restore. Its row normally goes
        // with its root item (ON DELETE CASCADE); this covers one whose items were removed some
        // other way, so the bin never lists an empty entry.
        await using (var cmd = new NpgsqlCommand(
            """
            DELETE FROM recycle_bin_batches b
            WHERE b.id = ANY(@b) AND NOT EXISTS (SELECT 1 FROM items_all i WHERE i.deleted_batch = b.id);
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("b", locked.ToArray());
            await cmd.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
        DeleteFiles(files);
        return deleted;
    }

    // Deletes for good what has been in the bin longer than the set number of days. Nothing
    // happens while the bin is off (0 days): switching it off does not empty it -- an
    // administrator does that, or restores what is there.
    public static async Task<int> PurgeExpiredAsync(NpgsqlConnection conn)
    {
        var days = await GetDaysAsync(conn);
        if (days <= 0)
            return 0;
        var expired = new List<Guid>();
        await using (var cmd = new NpgsqlCommand(
            "SELECT id FROM recycle_bin_batches WHERE deleted_at < now() - make_interval(days => @d);", conn))
        {
            cmd.Parameters.AddWithValue("d", days);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                expired.Add(reader.GetGuid(0));
        }
        return expired.Count == 0 ? 0 : await PurgeBatchesAsync(conn, expired.ToArray());
    }
}

// Every hour, deletes for good what has outstayed the bin's days. Started by hand from
// Program.cs, like ScheduledBackupService and DiskSpaceMonitorService.
class RecycleBinPurgeService(string connectionString, ILogger logger)
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync(stoppingToken);
                var deleted = await RecycleBin.PurgeExpiredAsync(conn);
                if (deleted > 0)
                    logger.LogInformation("Recycle bin: deleted {Count} item(s) for good after their time in the bin.", deleted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Recycle bin: emptying expired items failed.");
            }

            try { await Task.Delay(CheckInterval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
