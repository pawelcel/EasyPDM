using System.Security.Cryptography;

// A file being uploaded. It is written in a folder of its own in the storage and moved to its
// place when it is whole. A transfer the server did not live to finish, or a share that broke off,
// therefore leaves its remains only there, where they cannot be taken for a stored file: backups
// skip the folder and StoredFiles.CleanUpAsync empties it. Same disk, so moving is only a rename.
sealed class IncomingFile : IDisposable
{
    public const string Folder = ".incoming";

    private readonly StorageSettings _storage;
    private bool _kept;

    public string Path { get; private set; }

    private IncomingFile(StorageSettings storage, string path) => (_storage, Path) = (storage, path);

    public static async Task<IncomingFile> ReceiveAsync(StorageSettings storage, IFormFile file)
    {
        await storage.EnsureAvailableAsync();
        var dir = System.IO.Path.Combine(storage.Path, Folder);
        var incoming = new IncomingFile(storage, System.IO.Path.Combine(dir, Guid.NewGuid().ToString("N")));
        try
        {
            Directory.CreateDirectory(dir);
            await using var stream = File.Create(incoming.Path);
            await file.CopyToAsync(stream);
        }
        catch (Exception e)
        {
            incoming.Dispose();
            if (e is IOException or UnauthorizedAccessException)
                throw new StorageUnavailableException(e);
            throw;
        }
        return incoming;
    }

    public async Task<string> HashAsync()
    {
        try
        {
            await using var stream = File.OpenRead(Path);
            return Convert.ToHexString(await SHA256.HashDataAsync(stream));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(e);
        }
    }

    // Puts the file in its place. Asked once more whether the storage is there: it may have gone
    // away after the first look, with the whole upload landing in the folder under it.
    public async Task MoveToAsync(string destination)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
            File.Move(Path, destination);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(e);
        }
        _kept = true;
        if (await _storage.IsAvailableAsync())
            return;
        TempFiles.TryDelete(destination);
        throw new StorageUnavailableException();
    }

    public void Dispose()
    {
        if (!_kept)
            TempFiles.TryDelete(Path);
    }
}
