using System.Security.Cryptography;
using Npgsql;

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
            UNION ALL SELECT file_path, name, file_hash, file_size FROM client_nodes WHERE file_path IS NOT NULL
            UNION ALL SELECT file_path, file_name, NULL, file_size FROM project_attachments
            UNION ALL SELECT file_path, file_name, NULL, file_size FROM item_client_verification_attachments
            UNION ALL SELECT file_path, file_name, NULL, file_size FROM item_problem_attachments;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var files = new List<RecordedFile>();
        while (await reader.ReadAsync())
            files.Add(new(reader.GetString(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt64(3)));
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
