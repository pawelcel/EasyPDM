using Npgsql;

// Trzyma AKTUALNĄ ścieżkę magazynu plików (StorageRoot) — mutowalną, żeby dało się ją
// zmienić w trakcie działania serwera (Ustawienia -> Magazyn plików) bez restartu API.
// Endpointy operujące na plikach dostają tę instancję zamiast sztywnego stringa i czytają
// .Path przy każdym użyciu, więc zmiana lokalizacji obowiązuje natychmiast wszędzie.
//
// It also knows whether the storage is really there. When a network share is unmounted, the empty
// folder under it stays, and usually takes files: uploads were confirmed and saved on the local
// disk, and were out of reach as soon as the share was back. A mark in the storage tells the two
// apart, and the database remembers which folder has been marked (system_state.storage_path).
class StorageSettings
{
    public const string MarkFile = ".easypdm-storage";

    private readonly object _lock = new();
    private readonly string _connectionString;
    private string _path;
    // The folder the database is known to remember, so that it is not written on every upload.
    private string? _remembered;

    public StorageSettings(string initialPath, string connectionString)
    {
        _path = initialPath;
        _connectionString = connectionString;
    }

    public string Path
    {
        get { lock (_lock) return _path; }
        set { lock (_lock) _path = value; }
    }

    // After a restore: the database may remember the folder of another server.
    public void Forget() { lock (_lock) _remembered = null; }

    public async Task EnsureAvailableAsync()
    {
        if (!await IsAvailableAsync())
            throw new StorageUnavailableException();
    }

    public async Task<bool> IsAvailableAsync()
    {
        var root = System.IO.Path.GetFullPath(Path);
        var mark = System.IO.Path.Combine(root, MarkFile);
        lock (_lock)
            if (_remembered == root)
                return File.Exists(mark);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        if (!File.Exists(mark))
        {
            // Marked before, and now it is not: another folder shows in its place.
            await using (var cmd = new NpgsqlCommand("SELECT storage_path FROM system_state;", conn))
                if (await cmd.ExecuteScalarAsync() is string remembered && remembered == root)
                    return false;

            // Never marked: a new installation, or one from before the mark. The latter may be
            // starting with the share unmounted, so of the files the database has here at least
            // one must be found.
            var here = (await StoragePaths.AllAsync(conn)).Where(path => StoragePaths.IsUnder(path, root)).ToList();
            if (here.Count > 0 && !here.Any(File.Exists))
                return false;
            try
            {
                Directory.CreateDirectory(root);
                await File.WriteAllTextAsync(mark,
                    "This file tells EasyPDM that this folder is its file storage. Do not delete it: without it\n" +
                    "EasyPDM takes the storage for disconnected and accepts no files.\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Two first uploads at once: the other one is just writing it.
                if (!File.Exists(mark))
                    return false;
            }
        }

        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO system_state (id, storage_path) VALUES (true, @path)
            ON CONFLICT (id) DO UPDATE SET storage_path = EXCLUDED.storage_path;
            """, conn))
        {
            cmd.Parameters.AddWithValue("path", root);
            await cmd.ExecuteNonQueryAsync();
        }
        lock (_lock)
            _remembered = root;
        return true;
    }
}

// Answered with 503 and this message (Program.cs), wherever in a request it comes up.
class StorageUnavailableException(Exception? cause = null) : Exception(
    cause is null
        ? "The file storage is not available — the server does not see its files (a network disk may be disconnected). Nothing was saved. " +
          $"If the storage was replaced with an empty one on purpose, put an empty file named {StorageSettings.MarkFile} in it."
        : "The file could not be saved in the server's file storage. Nothing was saved.", cause);
