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
    // Files to delete later: after the backup, or when the storage is within reach again.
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
        DeleteOrWait(path);
    }

    // The row that was to name the file could not be saved. When the connection broke, that is not
    // certain: the row may be there and only the confirmation lost. The file then waits until the
    // database can be asked.
    public static void Undo(string path, Exception e)
    {
        if (!DatabaseUnavailable.Is(e))
        {
            Delete(path);
            return;
        }
        lock (Sync)
            Waiting.Add(path);
    }

    private static void DeleteOrWait(string path)
    {
        TempFiles.TryDelete(path);
        // Still there: the storage refused. Not there, but neither is the storage: the file is
        // behind a share that is gone for now, and would be left on it for good.
        if (File.Exists(path) || !InMarkedStorage(path))
            lock (Sync)
                Waiting.Add(path);
    }

    private static bool InMarkedStorage(string path)
    {
        for (var dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, StorageSettings.MarkFile)))
                return true;
        return false;
    }

    // Sends a stored file, also from the middle: a large download that broke off goes on from
    // where it stopped (Range). A file that is not there because the storage is not is another
    // matter than one that is lost, and the answer says which. One that is not what was saved is
    // not sent: a damaged STEP opens in many programs, and would be made as it is.
    public static async Task<IResult> SendAsync(StorageSettings storage, RecordedFile file) =>
        await RefuseAsync(storage, await file.StateAsync()) ?? Send(file);

    public static IResult Send(RecordedFile file) =>
        Results.File(file.Path, "application/octet-stream", file.Name,
            lastModified: File.GetLastWriteTimeUtc(file.Path), enableRangeProcessing: true);

    public static async Task<IResult?> RefuseAsync(StorageSettings storage, StoredState state)
    {
        if (state == StoredState.Intact)
            return null;
        if (state == StoredState.Damaged)
            return Results.Conflict("The file in the server's storage is damaged: its size or checksum is not the one recorded when it was saved.");
        await storage.EnsureAvailableAsync();
        // On Windows a program that has a file open can keep everybody else from reading it.
        if (state == StoredState.Unreadable)
            return Results.Json("The file is in the server's storage but could not be read: another program may have it open. Try again in a moment.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        return Results.NotFound("The file is missing from the server's storage.");
    }

    // At the start and every hour: what waits to be deleted, a restore that was interrupted, and the
    // remains of uploads that never finished. Those a day old at least, so that no upload still
    // under way is taken for one.
    public static async Task RunCleanUpAsync(string connectionString, StorageSettings storage, ILogger logger)
    {
        while (true)
        {
            TempFiles.DeleteAbandoned(Path.GetTempPath(), TimeSpan.FromDays(1));
            try { await CleanUpAsync(connectionString, storage, TimeSpan.FromDays(1), logger); }
            catch (Exception e) { logger.LogWarning(e, "File storage: clearing up failed."); }
            await Task.Delay(TimeSpan.FromHours(1));
        }
    }

    internal static async Task CleanUpAsync(string connectionString, StorageSettings storage, TimeSpan unfinishedFor, ILogger? logger = null)
    {
        if (!await storage.IsAvailableAsync())
            return;
        // Not during a backup, which needs the files that wait, nor during a restore.
        if (TryTakeWhole() is { } whole)
            using (whole)
            {
                await RestoredFiles.FinishInterruptedAsync(connectionString, storage, logger);
                await DeleteWaitingAsync(connectionString, backupEnded: false);
            }

        var incoming = Path.Combine(storage.Path, IncomingFile.Folder);
        if (!Directory.Exists(incoming) || !Directory.EnumerateFiles(incoming).Any())
            return;
        // A network disk dates files by its own clock, which may be wrong by years: an upload in
        // progress would look abandoned. So "now" is what that disk gives a file made this moment.
        var probe = Path.Combine(incoming, Guid.NewGuid().ToString("N"));
        DateTime now;
        try
        {
            File.WriteAllBytes(probe, [0]);
            now = File.GetLastWriteTimeUtc(probe);
        }
        finally { TempFiles.TryDelete(probe); }
        foreach (var file in Directory.EnumerateFiles(incoming).ToList())
            if (now - File.GetLastWriteTimeUtc(file) >= unfinishedFor)
                TempFiles.TryDelete(file);
    }

    // The storage's own files, which are nobody's data: not counted, backed up or cleared.
    public static bool IsInternal(string root, string path)
    {
        var first = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)[0];
        return first is StorageSettings.MarkFile or IncomingFile.Folder;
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
            try { await DeleteWaitingAsync(connectionString, backupEnded: true); }
            finally { WholeStorage.Release(); }
        }
    }

    internal static async Task DeleteWaitingAsync(string connectionString, bool backupEnded)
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
            if (backupEnded)
                _backups--;
            paths = [.. Waiting];
            if (named is not null)
                Waiting.Clear();
        }
        if (named is not null)
            foreach (var path in paths.Where(p => !named.Contains(p)))
                DeleteOrWait(path);
    }

    private sealed class Release(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
