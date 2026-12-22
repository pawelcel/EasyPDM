using Npgsql;

// Deleting files from the storage, and what must not happen there at the same time.
//
// A backup is a dump of the database and a copy of the files, and copying takes a while. A file
// replaced meanwhile was in the dump under its old name and in the ZIP under its new one, so
// after a restore it was in neither. The files the dump names therefore stay until the backup is
// finished: while one is being made, deletions only wait here (Delete), and are done at the end.
static class StoredFiles
{
    private static readonly Lock Sync = new();
    private static int _backups;
    private static readonly HashSet<string> Waiting = new(StringComparer.Ordinal);

    // One at a time: a backup, a restore, moving the storage, clearing it.
    private static readonly SemaphoreSlim WholeStorage = new(1, 1);

    // Called after the row that named the file is gone and committed. A file left behind is not
    // worth failing the request for: what the person asked for is saved.
    public static void Delete(string path)
    {
        lock (Sync)
            if (_backups > 0)
            {
                Waiting.Add(path);
                return;
            }
        TempFiles.TryDelete(path);
    }

    // For restoring, moving and clearing the storage. Null while another of these or a backup is
    // under way; whoever asked says so (Busy).
    public static IDisposable? TryTakeWhole() => WholeStorage.Wait(0) ? new Release(() => WholeStorage.Release()) : null;

    public static IResult Busy() => Results.Conflict("The file storage is in use by a backup or a restore — try again when it has finished.");

    // Runs a backup: nothing it needs is deleted while it runs.
    public static async Task<T> DuringBackupAsync<T>(string connectionString, Func<Task<T>> backup)
    {
        await WholeStorage.WaitAsync();
        lock (Sync)
            _backups++;
        try
        {
            return await backup();
        }
        finally
        {
            try { await DeleteWaitingAsync(connectionString); }
            finally { WholeStorage.Release(); }
        }
    }

    private static async Task DeleteWaitingAsync(string connectionString)
    {
        // A CAD program may have put a new file under a name that waits here (shared storage), so
        // only what the database still does not name goes. Without an answer everything stays: a
        // file too many does no harm.
        HashSet<string>? named = null;
        try
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            named = (await StoragePaths.AllAsync(conn)).ToHashSet(StringComparer.Ordinal);
        }
        catch (NpgsqlException) { }

        List<string> paths;
        lock (Sync)
        {
            _backups--;
            paths = [.. Waiting];
            Waiting.Clear();
        }
        if (named is not null)
            foreach (var path in paths.Where(p => !named.Contains(p)))
                TempFiles.TryDelete(path);
    }

    private sealed class Release(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
