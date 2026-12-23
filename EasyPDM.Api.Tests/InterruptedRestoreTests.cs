using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Findings of the emergency tests of 2026-12-23: a restore cut short, the database going away.
public partial class BackupRestoreTests
{
    private static async Task<HttpResponseMessage> TryRestoreAsync(HttpClient admin, byte[] zip)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(zip), "file", "backup.zip" } };
        return await admin.PostAsync("/api/settings/restore", form);
    }

    // The database is restored and the files cannot be put in place (here: something is in the way
    // of their folder). They are kept and put in place later, instead of being lost.
    [Fact]
    public async Task Files_that_could_not_be_put_in_place_are_put_there_later()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var bytes = RandomNumberGenerator.GetBytes(3000);
            var (_, attachment) = await ItemWithFileAsync(admin, "Plate", bytes);
            var zip = await admin.GetByteArrayAsync("/api/settings/backup");

            var folder = Path.GetDirectoryName(factory.FilesInStorage().Single())!;
            Directory.Delete(folder, recursive: true);
            await File.WriteAllTextAsync(folder, "in the way");
            var answer = await TryRestoreAsync(admin, zip);
            Assert.Equal(HttpStatusCode.InternalServerError, answer.StatusCode);
            Assert.Contains("kept", await answer.Content.ReadAsStringAsync());

            File.Delete(folder);
            await StoredFiles.CleanUpAsync(connection, new StorageSettings(factory.StorageRoot, connection), TimeSpan.FromDays(1));
            await admin.LoginAsync("admin", "admin");
            Assert.Equal(bytes, await admin.GetByteArrayAsync($"/api/attachments/{attachment}/file"));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(factory.StorageRoot, ".incoming")));
        }
        finally { await DropDatabaseAsync(); }
    }

    // No room for the backup's files is found out before the database is touched.
    [Fact]
    public async Task A_restore_without_room_for_its_files_changes_nothing()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            await ItemWithFileAsync(admin, "Plate", RandomNumberGenerator.GetBytes(3000));
            var zip = await admin.GetByteArrayAsync("/api/settings/backup");
            var bytes = RandomNumberGenerator.GetBytes(4000);
            var (later, attachment) = await ItemWithFileAsync(admin, "Later", bytes);

            var incoming = Path.Combine(factory.StorageRoot, ".incoming");
            Directory.Delete(incoming, recursive: true);
            await File.WriteAllTextAsync(incoming, "no folder can be made here");
            var answer = await TryRestoreAsync(admin, zip);
            Assert.Equal(HttpStatusCode.InternalServerError, answer.StatusCode);
            Assert.Contains("Nothing was changed", await answer.Content.ReadAsStringAsync());

            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/items/{later}")).StatusCode);
            Assert.Equal(bytes, await admin.GetByteArrayAsync($"/api/attachments/{attachment}/file"));
        }
        finally { await DropDatabaseAsync(); }
    }

    // Stopped before the database was restored: its files are not wanted.
    [Fact]
    public async Task A_restore_cut_short_before_the_database_leaves_the_files_alone()
    {
        var connection = await FreshDatabaseAsync();
        var backup = Directory.CreateTempSubdirectory("easypdm-tests-").FullName;
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var bytes = RandomNumberGenerator.GetBytes(3000);
            var (_, attachment) = await ItemWithFileAsync(admin, "Plate", bytes);
            var file = factory.FilesInStorage().Single();
            var copy = Path.Combine(backup, Path.GetRelativePath(factory.StorageRoot, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            await File.WriteAllTextAsync(copy, "from the backup");

            var storage = new StorageSettings(factory.StorageRoot, connection);
            await RestoredFiles.StageAsync(connection, storage, backup, factory.StorageRoot);
            await StoredFiles.CleanUpAsync(connection, storage, TimeSpan.FromDays(1));

            Assert.Equal(bytes, await admin.GetByteArrayAsync($"/api/attachments/{attachment}/file"));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(factory.StorageRoot, ".incoming")));
        }
        finally
        {
            Directory.Delete(backup, recursive: true);
            await DropDatabaseAsync();
        }
    }

    [Fact]
    public void Remains_in_the_temporary_folder_are_cleared_after_a_day()
    {
        var temp = Directory.CreateTempSubdirectory("easypdm-tests-").FullName;
        try
        {
            foreach (var (name, days) in new[] { ("ASPNETCORE_old.tmp", 2), ("ASPNETCORE_new.tmp", 0), ("other.tmp", 2) })
            {
                File.WriteAllText(Path.Combine(temp, name), "x");
                File.SetLastWriteTimeUtc(Path.Combine(temp, name), DateTime.UtcNow.AddDays(-days));
            }
            var restore = Directory.CreateDirectory(Path.Combine(temp, "pdm_restore_old", "extracted"));
            File.WriteAllText(Path.Combine(restore.FullName, "database.dump"), "x");
            Directory.SetLastWriteTimeUtc(restore.Parent!.FullName, DateTime.UtcNow.AddDays(-2));

            TempFiles.DeleteAbandoned(temp, TimeSpan.FromDays(1));
            Assert.Equal(["ASPNETCORE_new.tmp", "other.tmp"], Directory.EnumerateFileSystemEntries(temp).Select(p => Path.GetFileName(p)!).Order());
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    // PostgreSQL behind a connection that can be cut, for everybody at once.
    private sealed class Wire : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _open = [];
        private readonly (string Host, int Port) _server;
        private bool _cut;

        public Wire(string host, int port)
        {
            _server = (host, port);
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        private async Task AcceptAsync()
        {
            while (true)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                if (_cut) { client.Dispose(); continue; }
                var server = new TcpClient();
                await server.ConnectAsync(_server.Host, _server.Port);
                lock (_open) _open.AddRange([client, server]);
                _ = PumpAsync(client, server);
                _ = PumpAsync(server, client);
            }
        }

        private static async Task PumpAsync(TcpClient from, TcpClient to)
        {
            try { await from.GetStream().CopyToAsync(to.GetStream()); } catch (Exception) { }
            from.Dispose();
            to.Dispose();
        }

        public void Cut() { lock (_open) { _cut = true; _open.ForEach(c => c.Dispose()); _open.Clear(); } }
        public void Mend() => _cut = false;
        public void Dispose() { Cut(); _listener.Stop(); }
    }

    private sealed class ContentThen(byte[] bytes, Action then) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(bytes);
            then();
        }
        protected override bool TryComputeLength(out long length) { length = bytes.Length; return true; }
    }

    [Fact]
    public async Task A_database_that_goes_away_is_named_and_the_upload_can_be_repeated()
    {
        var csb = new NpgsqlConnectionStringBuilder(EasyPDMWebApplicationFactory.ConnectionString);
        using var wire = new Wire(csb.Host!, csb.Port);
        (csb.Host, csb.Port) = ("127.0.0.1", wire.Port);
        await using var factory = Factory(csb.ConnectionString);
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var (item, attachment) = await ItemWithFileAsync(client, "Axle", [1, 2, 3]);
        async Task<HttpResponseMessage> UploadAsync(Action during)
        {
            using var form = new MultipartFormDataContent { { new ContentThen([4, 5, 6, 7], during), "file", "drawing.pdf" } };
            return await client.PostAsync($"/api/items/{item}/attachments", form);
        }

        var broken = await UploadAsync(wire.Cut);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, broken.StatusCode);
        Assert.Equal(DatabaseUnavailable.Message, await broken.Content.ReadFromJsonAsync<string>());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync($"/api/items/{item}/attachments")).StatusCode);

        wire.Mend();
        // Connections of the pool that were cut are found out one by one.
        NpgsqlConnection.ClearAllPools();
        Assert.Equal([1, 2, 3], await client.GetByteArrayAsync($"/api/attachments/{attachment}/file"));
        (await UploadAsync(() => { })).EnsureSuccessStatusCode();
    }

    // Broken off while the row was being saved: it may be there, so the file waits for the answer.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_whose_row_may_have_been_saved_is_deleted_only_when_it_was_not(bool saved)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        await ItemWithFileAsync(client, "Axle", RandomNumberGenerator.GetBytes(50));
        var file = factory.FilesInStorage().Single();
        if (!saved)
            File.Copy(file, file += ".orphan");

        StoredFiles.Undo(file, new NpgsqlException("broken", new IOException()));
        Assert.True(File.Exists(file));
        var connection = EasyPDMWebApplicationFactory.ConnectionString;
        await StoredFiles.CleanUpAsync(connection, new StorageSettings(factory.StorageRoot, connection), TimeSpan.FromDays(1));
        Assert.Equal(saved, File.Exists(file));
    }
}
