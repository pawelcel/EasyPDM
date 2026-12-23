using System.Text.Json;
using Npgsql;

// The files of a backup on their way into the storage.
//
// They used to be copied straight to their places after the database was restored. When the disk
// filled up or the program stopped in the middle, the database named a file of which only the
// beginning was there, and it was served and backed up as if it were whole. So they are copied
// next to the storage's files first, before the database is touched: what can fail for want of
// space fails while nothing has changed. Afterwards each is only renamed to its place, whole.
//
// restore.json, written when all of them are here, lets a restore that was interrupted between
// the two be finished later (FinishInterruptedAsync).
sealed class RestoredFiles
{
    private const string Prefix = "restore-";
    private const string PlanFile = "restore.json";

    private sealed record Plan(long UsersTable, string? OldRoot, List<string> Files);

    private readonly string _dir;
    private readonly Plan _plan;

    private RestoredFiles(string dir, Plan plan) => (_dir, _plan) = (dir, plan);

    public int Count => _plan.Files.Count;

    // Copies the backup's files into the storage's own folder. One that is already in its place with
    // the same content is left out: files are not changed in place, so that is most of them, and
    // restoring does not need room for the whole storage once more.
    public static async Task<RestoredFiles> StageAsync(string connectionString, StorageSettings storage, string backupDir, string? oldRoot)
    {
        var dir = Path.Combine(storage.Path, IncomingFile.Folder, Prefix + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var files = new List<string>();
            if (Directory.Exists(backupDir))
                foreach (var source in Directory.EnumerateFiles(backupDir, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(backupDir, source);
                    files.Add(relative);
                    if (await SameContentAsync(source, Path.Combine(storage.Path, relative)))
                        continue;
                    var copy = Path.Combine(dir, "files", relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    await using (var from = File.OpenRead(source))
                    await using (var to = File.Create(copy))
                    {
                        await from.CopyToAsync(to);
                        to.Flush(flushToDisk: true);
                    }
                    if (new FileInfo(copy).Length != new FileInfo(source).Length)
                        throw new IOException($"{relative} was not saved whole.");
                }

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            var plan = new Plan(await UsersTableAsync(conn), oldRoot, files);
            await using (var to = File.Create(Path.Combine(dir, PlanFile)))
            {
                await JsonSerializer.SerializeAsync(to, plan);
                to.Flush(flushToDisk: true);
            }
            return new RestoredFiles(dir, plan);
        }
        catch
        {
            TryDelete(dir);
            throw;
        }
    }

    public void PutInPlace(string root)
    {
        var from = Path.Combine(_dir, "files");
        if (!Directory.Exists(from))
            return;
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList())
        {
            var destination = Path.Combine(root, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(file, destination, overwrite: true);
        }
    }

    // The same, but a file that went bad before the backup was made does not replace a good one that
    // is here. The restored database says which is which. Returns how many stayed for that.
    public async Task<int> PutInPlaceAsync(NpgsqlConnection conn, string root)
    {
        var kept = 0;
        var from = Path.Combine(_dir, "files");
        if (Directory.Exists(from))
            foreach (var file in await RecordedFile.AllAsync(conn))
            {
                string Staged(string path) => Path.Combine(from, Path.GetRelativePath(root, path));
                if (StoragePaths.Relocate(file.Path, _plan.OldRoot, root, path => File.Exists(path) || File.Exists(Staged(path))) is not { } here
                    || !File.Exists(Staged(here)) || !File.Exists(here))
                    continue;
                if (!await file.IsAtAsync(Staged(here)) && await file.IsAtAsync(here))
                {
                    File.Delete(Staged(here));
                    kept++;
                }
            }
        PutInPlace(root);
        return kept;
    }

    // The files that are not what the database recorded when they were saved; one that is not there
    // at all is another matter.
    public static async Task<List<string>> DamagedAsync(NpgsqlConnection conn)
    {
        var damaged = new List<string>();
        foreach (var file in await RecordedFile.AllAsync(conn))
            if (File.Exists(file.Path) && !await file.IsAtAsync(file.Path))
                damaged.Add(file.Name);
        return damaged;
    }

    // The paths in the database name the storage of the server the backup is from.
    public async Task<(int Rewritten, int Missing)> RelocateAsync(NpgsqlConnection conn, string root)
    {
        await using var tx = await conn.BeginTransactionAsync();
        var result = await StoragePaths.RelocateAllAsync(conn, tx, _plan.OldRoot, root, File.Exists);
        await tx.CommitAsync();
        return result;
    }

    public HashSet<string> Names() =>
        _plan.Files.ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public void Delete() => TryDelete(_dir);

    // Restores that did not get to their end: the program stopped, or the storage went away. Runs
    // at the start and with the hourly clean-up, never next to a running restore.
    // False when it cannot be told yet: pg_restore of a program that was stopped may go on by itself.
    public static async Task<bool> FinishInterruptedAsync(string connectionString, StorageSettings storage, ILogger? logger)
    {
        var incoming = Path.Combine(storage.Path, IncomingFile.Folder);
        if (!Directory.Exists(incoming))
            return true;
        foreach (var dir in Directory.EnumerateDirectories(incoming, Prefix + "*").ToList())
        {
            var planPath = Path.Combine(dir, PlanFile);
            Plan? plan = null;
            if (File.Exists(planPath))
                try { plan = JsonSerializer.Deserialize<Plan>(await File.ReadAllTextAsync(planPath)); }
                catch (JsonException) { }

            if (plan is not null)
            {
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync();
                await using (var running = new NpgsqlCommand(
                    "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND application_name = 'pg_restore');", conn))
                    if (await running.ExecuteScalarAsync() is true)
                        return false;
                // The same table as before: the database was not restored, so its files are not wanted.
                if (await UsersTableAsync(conn) != plan.UsersTable)
                {
                    var restored = new RestoredFiles(dir, plan);
                    await restored.PutInPlaceAsync(conn, storage.Path);
                    await restored.RelocateAsync(conn, storage.Path);
                    logger?.LogWarning("A restore that was interrupted has been finished: the files of the backup are in their places.");
                }
            }
            TryDelete(dir);
        }
        return true;
    }

    // Restoring drops the tables and makes new ones, which get new numbers. That tells whether the
    // database is the restored one, with nothing written to it.
    private static async Task<long> UsersTableAsync(NpgsqlConnection conn)
    {
        await using var cmd = new NpgsqlCommand("SELECT COALESCE(to_regclass('users')::oid::bigint, 0);", conn);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<bool> SameContentAsync(string a, string b)
    {
        if (!File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length)
            return false;
        await using var first = File.OpenRead(a);
        await using var second = File.OpenRead(b);
        var (left, right) = (new byte[81920], new byte[81920]);
        while (true)
        {
            var read = await first.ReadAtLeastAsync(left, left.Length, throwOnEndOfStream: false);
            if (read != await second.ReadAtLeastAsync(right, right.Length, throwOnEndOfStream: false)
                || !left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, read)))
                return false;
            if (read == 0)
                return true;
        }
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
