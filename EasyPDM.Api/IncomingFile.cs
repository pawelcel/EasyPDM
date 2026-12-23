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
    public long Length { get; private set; }

    private IncomingFile(StorageSettings storage, string path) => (_storage, Path) = (storage, path);

    public static async Task<IncomingFile> ReceiveAsync(StorageSettings storage, IFormFile file)
    {
        await storage.EnsureAvailableAsync();
        var dir = System.IO.Path.Combine(storage.Path, Folder);
        var incoming = new IncomingFile(storage, System.IO.Path.Combine(dir, Guid.NewGuid().ToString("N")));
        try
        {
            await StorageAsync(async () =>
            {
                Directory.CreateDirectory(dir);
                await incoming.WriteAsync(file.CopyToAsync, file.Length);
                return true;
            });
        }
        catch
        {
            incoming.Dispose();
            throw;
        }
        return incoming;
    }

    // A network disk may take every write and only then turn out to be gone: the error comes when
    // the file is sent to the disk, or is not reported at all and the file is short. Both are
    // looked at here, before anything is said to be saved.
    private async Task WriteAsync(Func<Stream, CancellationToken, Task> write, long length)
    {
        await using (var stream = File.Create(Path))
        {
            await write(stream, CancellationToken.None);
            stream.Flush(flushToDisk: true);
        }
        Length = new FileInfo(Path).Length;
        if (Length != length)
            throw new IOException($"Only {Length} of {length} bytes were saved.");
    }

    public Task<byte[]> ReadAllBytesAsync() => StorageAsync(() => File.ReadAllBytesAsync(Path));

    public Task ReplaceAsync(byte[] content) => StorageAsync(async () =>
    {
        await WriteAsync((stream, stop) => stream.WriteAsync(content, stop).AsTask(), content.Length);
        return true;
    });

    // What fails here is the storage, and the person is told so (503).
    private static async Task<T> StorageAsync<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(e);
        }
    }

    public Task<string> HashAsync() => StorageAsync(async () =>
    {
        await using var stream = File.OpenRead(Path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream));
    });

    // Puts the file in its place. Asked once more whether the storage is there: it may have gone
    // away after the first look, with the whole upload landing in the folder under it.
    public async Task MoveToAsync(string destination, bool overwrite = false)
    {
        await StorageAsync(() =>
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
            File.Move(Path, destination, overwrite);
            return Task.FromResult(true);
        });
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
