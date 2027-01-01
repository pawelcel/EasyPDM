using System.Collections.Concurrent;
using System.Security.Cryptography;
using Npgsql;

public enum StoredState { Intact, Missing, Damaged, Unreadable }

// What the database says a stored file is: its size and, where one is kept, its SHA-256. A disk that
// goes bad, or something writing into the storage past the program, changes the file and not this,
// so comparing the two is the only way to find out. A ZIP does not help: it guards the bytes it
// was given.
public sealed record RecordedFile(string Path, string Name, string? Hash, long? Size)
{
    // Every file the database names. Tables without a hash of their own have at least the size.
    public static async Task<List<RecordedFile>> AllAsync(NpgsqlConnection conn)
    {
        const string sql = """
            SELECT file_path, file_name, file_hash, file_size FROM items_all WHERE file_path IS NOT NULL
            UNION ALL SELECT file_path, file_name, file_hash, file_size FROM item_attachments
            UNION ALL SELECT file_path, file_name, file_hash, file_size FROM item_file_versions
            UNION ALL SELECT file_path, file_name, file_hash, file_size FROM item_candidate_files
            UNION ALL SELECT file_path, name, file_hash, file_size FROM client_nodes WHERE file_path IS NOT NULL
            UNION ALL SELECT file_path, file_name, NULL, file_size FROM project_attachments
            UNION ALL SELECT file_path, file_name, NULL, file_size FROM item_client_verification_attachments
            UNION ALL SELECT file_path, file_name, NULL, file_size FROM item_problem_attachments;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var files = new List<RecordedFile>();
        while (await reader.ReadAsync())
            files.Add(From(reader));
        return files;
    }

    public bool Is(string hash, long size) =>
        Hash is null ? Size is null || Size == size : string.Equals(Hash, hash, StringComparison.OrdinalIgnoreCase);

    // Whether the file at `path` is the recorded one. One that cannot be read is not.
    public async Task<bool> IsAtAsync(string path)
    {
        try
        {
            if (Hash is null)
                return Is("", new FileInfo(path).Length);
            await using var stream = File.OpenRead(path);
            return Is(Convert.ToHexString(await SHA256.HashDataAsync(stream)), stream.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // For handing the file out. A download is often followed by others of the same file -- the rest of
    // one that broke off, a retry after a client gave up waiting for a large one -- so the hash is
    // kept for a while, for as long as the file's size and time stay the same. `fresh`: read the file
    // now whatever is kept. A disk that goes bad changes neither its size nor its time.
    public async Task<StoredState> StateAsync(bool fresh = false)
    {
        try
        {
            var info = new FileInfo(Path);
            if (!info.Exists)
                return StoredState.Missing;
            if (Hash is null)
                return Is("", info.Length) ? StoredState.Intact : StoredState.Damaged;
            var key = (Path, info.Length, info.LastWriteTimeUtc);
            foreach (var (old, entry) in Hashes)
                if (entry.Value.IsCompleted && DateTime.UtcNow - entry.Value.Result.At > KeepHash)
                    Hashes.TryRemove(old, out _);
            if (fresh)
                Hashes.TryRemove(key, out _);
            var hash = (await Hashes.GetOrAdd(key, k => new(() => HashAsync(k.Item1))).Value).Hash;
            if (hash is not null && Is(hash, info.Length))
                return StoredState.Intact;
            Hashes.TryRemove(key, out _);
            return hash is null ? StoredState.Unreadable : StoredState.Damaged;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return StoredState.Unreadable;
        }
    }

    private static readonly TimeSpan KeepHash = TimeSpan.FromMinutes(10);
    private static readonly ConcurrentDictionary<(string, long, DateTime), Lazy<Task<(string? Hash, DateTime At)>>> Hashes = new();

    // Null: the file could not be read to its end.
    private static async Task<(string?, DateTime)> HashAsync(string path)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            return (Convert.ToHexString(await SHA256.HashDataAsync(stream)), DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, DateTime.UtcNow);
        }
    }

    // An item's attachment and the state of its file; null when there is no such attachment. The
    // stamp on a drawing changes the PDF and its entry together, but not in one instant, so a file
    // that differs is looked at once more with the entry read again.
    public static async Task<(RecordedFile File, string? Role, StoredState State)?> AttachmentAsync(NpgsqlConnection conn, Guid id, bool fresh = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            RecordedFile file;
            string? role;
            await using (var cmd = new NpgsqlCommand(
                "SELECT file_path, file_name, file_hash, file_size, preview_role FROM item_attachments WHERE id = @id;", conn))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return null;
                file = From(reader);
                role = reader.IsDBNull(4) ? null : reader.GetString(4);
            }
            var state = await file.StateAsync(fresh);
            if (state != StoredState.Damaged || attempt == 2)
                return (file, role, state);
            await Task.Delay(300);
        }
    }

    // The first four columns: path, name, hash, size.
    public static RecordedFile From(NpgsqlDataReader reader) => new(reader.GetString(0), reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt64(3));

    // An upload that is already here: the entries it matches, told apart by what is on the disk. One
    // with its file intact is the answer. Otherwise the upload mends the first of them -- the file is
    // gone or damaged, and these are the bytes it should have. Null: it is a new file.
    internal static async Task<T?> TakeAsync<T>(IReadOnlyList<(T Entry, RecordedFile File)> matches, IncomingFile incoming, StorageSettings storage)
        where T : class
    {
        foreach (var (entry, file) in matches)
            if (await file.IsAtAsync(file.Path))
                return entry;
        foreach (var (entry, file) in matches)
            if (StoragePaths.IsUnder(file.Path, System.IO.Path.GetFullPath(storage.Path)))
            {
                await incoming.MoveToAsync(file.Path, overwrite: true);
                return entry;
            }
        return null;
    }
}
