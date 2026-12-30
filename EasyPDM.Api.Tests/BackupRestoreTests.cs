using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Settings -> File storage -> Download backup / Restore from backup: one ZIP with the database
// and every file, restored over a changed server, and onto a server whose storage lives
// elsewhere. Needs pg_dump and pg_restore matching the server (18) on PATH.
//
// pg_dump takes the WHOLE database, not one schema, so these tests run on a database of their
// own (pdm_backup_test) instead of the shared database's pdm_test schema: a backup and restore
// there would dump and rewrite the shared database's public schema too, which the tests never
// touch.
[Collection("EasyPDM database")]
public partial class BackupRestoreTests
{
    private const string Database = "pdm_backup_test";

    private static string ServerConnection()
    {
        var csb = new NpgsqlConnectionStringBuilder(EasyPDMWebApplicationFactory.ConnectionString) { SearchPath = null };
        return csb.ConnectionString;
    }

    private static async Task<string> FreshDatabaseAsync()
    {
        await using (var conn = new NpgsqlConnection(ServerConnection()))
        {
            await conn.OpenAsync();
            await using (var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Database} WITH (FORCE);", conn))
                await drop.ExecuteNonQueryAsync();
            await using (var create = new NpgsqlCommand($"CREATE DATABASE {Database};", conn))
                await create.ExecuteNonQueryAsync();
        }
        var csb = new NpgsqlConnectionStringBuilder(ServerConnection()) { Database = Database };
        await using (var conn = new NpgsqlConnection(csb.ConnectionString))
        {
            await conn.OpenAsync();
            var schema = await File.ReadAllTextAsync(SchemaSql());
            await using var cmd = new NpgsqlCommand(schema, conn);
            await cmd.ExecuteNonQueryAsync();
        }
        return csb.ConnectionString;
    }

    private static async Task DropDatabaseAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(ServerConnection());
        await conn.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Database} WITH (FORCE);", conn);
        await drop.ExecuteNonQueryAsync();
    }

    private static string SchemaSql()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "db", "schema.sql")))
            dir = dir.Parent;
        return Path.Combine(dir!.FullName, "db", "schema.sql");
    }

    private static EasyPDMWebApplicationFactory Factory(string connection) =>
        new() { ExtraSettings = new() { ["ConnectionString"] = connection } };

    private static async Task<(Guid ItemId, Guid AttachmentId)> ItemWithFileAsync(HttpClient admin, string name, byte[] bytes)
    {
        var projectId = await admin.CreateProjectAsync($"Backup {Guid.NewGuid()}");
        var itemId = await admin.CreateNodeAsync(projectId, name, "part");
        using var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", name + ".step" } };
        (await admin.PostAsync($"/api/items/{itemId}/attachments", form)).EnsureSuccessStatusCode();
        var atts = await admin.GetFromJsonAsync<JsonElement>($"/api/items/{itemId}/attachments");
        return (itemId, atts.EnumerateArray().Single().GetProperty("id").GetGuid());
    }

    private static async Task<JsonElement> RestoreAsync(HttpClient admin, byte[] zip)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(zip), "file", "backup.zip" } };
        var r = await admin.PostAsync("/api/settings/restore", form);
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, text);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.True(body.GetProperty("success").GetBoolean(), body.GetProperty("warnings").GetString());
        return body;
    }

    [Fact]
    public async Task A_backup_brings_back_items_and_files_after_later_changes()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var bytes = RandomNumberGenerator.GetBytes(3000);
            var (kept, attachment) = await ItemWithFileAsync(admin, "Kept", bytes);

            var backup = await admin.GetAsync("/api/settings/backup");
            Assert.True(backup.IsSuccessStatusCode, await backup.Content.ReadAsStringAsync());
            var zip = await backup.Content.ReadAsByteArrayAsync();
            using (var archive = new ZipArchive(new MemoryStream(zip)))
            {
                Assert.Contains(archive.Entries, e => e.FullName == "database.dump");
                Assert.Contains(archive.Entries, e => e.FullName.StartsWith("storage/") && e.Length == bytes.Length);
            }

            // Afterwards: the item is deleted and another one appears.
            (await admin.DeleteAsync($"/api/items/{kept}")).EnsureSuccessStatusCode();
            var (later, _) = await ItemWithFileAsync(admin, "Later", bytes);

            await RestoreAsync(admin, zip);

            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/items/{kept}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/items/{later}")).StatusCode);
            Assert.Equal(bytes, await admin.GetByteArrayAsync($"/api/attachments/{attachment}/file"));
        }
        finally { await DropDatabaseAsync(); }
    }

    // A file saved while the backup is made is not in its database dump, so it must not be in the ZIP
    // either: after a restore nothing would name it. One that was there before, named or not, is.
    [Fact]
    public async Task A_backup_made_during_work_holds_no_files_its_database_does_not_name()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var (item, _) = await ItemWithFileAsync(admin, "Before", RandomNumberGenerator.GetBytes(3000));
            var stray = Path.Combine(Path.GetDirectoryName(factory.FilesInStorage().First())!, "put by hand.txt");
            await File.WriteAllTextAsync(stray, "x");

            using var stop = new CancellationTokenSource();
            var work = Task.Run(async () =>
            {
                for (var n = 0; !stop.IsCancellationRequested; n++)
                {
                    // Half of them replace the one before (the PDF), half are new.
                    using var form = new MultipartFormDataContent { { new ByteArrayContent(RandomNumberGenerator.GetBytes(2000)), "file", n % 2 == 0 ? "a.pdf" : $"b{n}.txt" } };
                    if (n % 2 == 0)
                        form.Add(new StringContent("pdf"), "role");
                    (await admin.PostAsync($"/api/items/{item}/attachments", form)).EnsureSuccessStatusCode();
                }
                return 0;
            });
            var zip = await admin.GetByteArrayAsync("/api/settings/backup");
            await stop.CancelAsync();
            await work;
            var uploaded = factory.FilesInStorage().Count();

            await RestoreAsync(admin, zip);
            await using var conn = new NpgsqlConnection(connection);
            await conn.OpenAsync();
            var named = (await RecordedFile.AllAsync(conn)).Select(f => Path.GetFileName(f.Path)).ToHashSet();
            using var archive = new ZipArchive(new MemoryStream(zip));
            var packed = archive.Entries.Where(e => e.FullName.StartsWith("storage/")).Select(e => e.Name).ToHashSet();
            Assert.Contains("put by hand.txt", packed);
            Assert.Equal(["put by hand.txt"], packed.Except(named));
            Assert.Empty(named.Except(packed));
            Assert.True(uploaded > packed.Count, "nothing was uploaded during the backup");
        }
        finally { await DropDatabaseAsync(); }
    }

    [Fact]
    public async Task A_backup_restored_on_a_server_with_its_storage_elsewhere_finds_its_files_there()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            byte[] zip;
            var bytes = RandomNumberGenerator.GetBytes(2048);
            Guid attachment;
            await using (var first = Factory(connection))
            {
                using var admin = first.CreateClient();
                await admin.LoginAsync("admin", "admin");
                (_, attachment) = await ItemWithFileAsync(admin, "Moved", bytes);
                zip = await admin.GetByteArrayAsync("/api/settings/backup");
            }

            await using var second = Factory(connection);   // a new StorageRoot of its own
            using var admin2 = second.CreateClient();
            await admin2.LoginAsync("admin", "admin");
            var body = await RestoreAsync(admin2, zip);
            Assert.True(body.GetProperty("pathsRewritten").GetInt32() >= 1);
            Assert.Equal(0, body.GetProperty("filesMissing").GetInt32());
            // The restored database has the sessions of the backup, not this one: log in again.
            await admin2.LoginAsync("admin", "admin");
            Assert.Equal(bytes, await admin2.GetByteArrayAsync($"/api/attachments/{attachment}/file"));
            Assert.NotEmpty(Directory.EnumerateFiles(second.StorageRoot, "*", SearchOption.AllDirectories));
        }
        finally { await DropDatabaseAsync(); }
    }

    // A backup lacks a file when it was out of reach at the time (a disk not mounted). Restoring
    // it used to delete that file, back in its place by then, and reported nothing missing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_the_backup_lacks_is_kept_when_it_is_here_and_counted_when_it_is_not(bool backInPlace)
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var (pdf, step, later) = (RandomNumberGenerator.GetBytes(700), RandomNumberGenerator.GetBytes(800), RandomNumberGenerator.GetBytes(900));
            var (_, pdfId) = await ItemWithFileAsync(admin, "Pdf", pdf);
            var (_, stepId) = await ItemWithFileAsync(admin, "Step", step);
            string FileOf(int size) => factory.FilesInStorage().Single(f => new FileInfo(f).Length == size);
            var stepFile = FileOf(800);

            File.Move(stepFile, stepFile + ".away");
            var away = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            File.Move(stepFile + ".away", away);
            var zip = await admin.GetByteArrayAsync("/api/settings/backup");
            using (var archive = new ZipArchive(new MemoryStream(zip)))
            using (var list = new StreamReader(archive.GetEntry("missing-files.txt")!.Open()))
                Assert.Contains(stepFile, await list.ReadToEndAsync());
            if (backInPlace)
                File.Move(away, stepFile);
            else
                File.Delete(away);
            await ItemWithFileAsync(admin, "Later", later);

            var body = await RestoreAsync(admin, zip);
            Assert.Equal(backInPlace ? 0 : 1, body.GetProperty("filesMissing").GetInt32());
            Assert.Equal(backInPlace ? 1 : 0, body.GetProperty("filesKept").GetInt32());
            await admin.LoginAsync("admin", "admin");
            Assert.Equal(pdf, await admin.GetByteArrayAsync($"/api/attachments/{pdfId}/file"));
            if (backInPlace)
                Assert.Equal(step, await admin.GetByteArrayAsync($"/api/attachments/{stepId}/file"));
            // What came after the backup is gone from the storage as well.
            Assert.Equal(backInPlace ? 2 : 1, factory.FilesInStorage().Count());
        }
        finally { await DropDatabaseAsync(); }
    }

    // The dump is taken first and the files are copied after it; a STEP replaced in between was in
    // the dump under its old name and in the ZIP under its new one.
    [Fact]
    public async Task A_file_replaced_while_the_backup_is_made_is_restored_as_it_was()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var projectId = await admin.CreateProjectAsync("Backup");
            var item = await admin.CreateNodeAsync(projectId, "Plate", "part");
            async Task UploadStepAsync(string name, string content)
            {
                using var form = new MultipartFormDataContent { { new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(content)), "file", name }, { new StringContent("step"), "role" } };
                (await admin.PostAsync($"/api/items/{item}/attachments", form)).EnsureSuccessStatusCode();
            }
            async Task<(Guid Id, string Name)> StepAsync()
            {
                var one = (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{item}/attachments")).EnumerateArray().Single();
                return (one.GetProperty("id").GetGuid(), one.GetProperty("fileName").GetString()!);
            }
            await UploadStepAsync("before.step", "before");
            var before = await StepAsync();

            // pg_dump has looked at the database and waits for this table.
            Task<byte[]> backup;
            await using (var conn = new NpgsqlConnection(connection))
            {
                await conn.OpenAsync();
                await using var tx = await conn.BeginTransactionAsync();
                await using (var hold = new NpgsqlCommand("LOCK TABLE company_profile IN ACCESS EXCLUSIVE MODE;", conn, tx))
                    await hold.ExecuteNonQueryAsync();
                backup = admin.GetByteArrayAsync("/api/settings/backup");
                await using var waiting = new NpgsqlCommand(
                    "SELECT count(*) FROM pg_stat_activity WHERE application_name = 'pg_dump' AND wait_event_type = 'Lock';", conn, tx);
                for (var i = 0; i < 60 && (long)(await waiting.ExecuteScalarAsync())! == 0; i++)
                    await Task.Delay(250);
                await UploadStepAsync("after.step", "after");
                await tx.CommitAsync();
            }
            var zip = await backup;
            Assert.Equal("after.step", (await StepAsync()).Name);
            // The old file has only waited for the backup.
            Assert.Single(factory.FilesInStorage());

            Assert.Equal(0, (await RestoreAsync(admin, zip)).GetProperty("filesMissing").GetInt32());
            await admin.LoginAsync("admin", "admin");
            Assert.Equal(before, await StepAsync());
            Assert.Equal("before", await admin.GetStringAsync($"/api/attachments/{before.Id}/file"));
        }
        finally { await DropDatabaseAsync(); }
    }

    [Fact]
    public async Task Administrators_are_told_of_an_automatic_backup_made_without_some_files()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using (var first = Factory(connection))
            {
                using var admin = first.CreateClient();
                await admin.LoginAsync("admin", "admin");
                await ItemWithFileAsync(admin, "Lost", RandomNumberGenerator.GetBytes(300));
                (await admin.PatchAsJsonAsync("/api/settings/backup-schedule", new { enabled = true, frequency = "daily", hour = 0, minute = 0, retentionCount = 3 })).EnsureSuccessStatusCode();
            }   // its storage goes with it; the file's row stays

            // The backup is due, so the next server makes it as it starts.
            await using var second = Factory(connection);
            using var admin2 = second.CreateClient();
            await admin2.LoginAsync("admin", "admin");
            JsonElement? told = null;
            for (var i = 0; i < 60 && told is null; i++)
            {
                await Task.Delay(500);
                told = (await admin2.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("items").EnumerateArray()
                    .Where(n => n.GetProperty("type").GetString() == "backup_incomplete").Cast<JsonElement?>().SingleOrDefault();
            }
            Assert.NotNull(told);
            Assert.Equal(1, told.Value.GetProperty("data").GetProperty("count").GetInt32());
            Assert.True(File.Exists(Path.Combine(second.BackupRoot, told.Value.GetProperty("data").GetProperty("fileName").GetString()!)));
        }
        finally { await DropDatabaseAsync(); }
    }

    [Fact]
    public async Task Administrators_are_told_once_that_the_automatic_backup_failed()
    {
        var connection = await FreshDatabaseAsync();
        var notADirectory = Path.GetTempFileName();
        try
        {
            await using (var first = Factory(connection))
            {
                using var admin = first.CreateClient();
                await admin.LoginAsync("admin", "admin");
                (await admin.PatchAsJsonAsync("/api/settings/backup-schedule", new { enabled = true, frequency = "daily", hour = 0, minute = 0, retentionCount = 3 })).EnsureSuccessStatusCode();
            }

            // The backup is due, and the place for it cannot be made.
            await using var second = new EasyPDMWebApplicationFactory { ExtraSettings = new() { ["ConnectionString"] = connection, ["BackupRoot"] = Path.Combine(notADirectory, "backups") } };
            using var admin2 = second.CreateClient();
            await admin2.LoginAsync("admin", "admin");
            List<JsonElement> told = [];
            for (var i = 0; i < 40 && told.Count == 0; i++)
            {
                await Task.Delay(500);
                told = (await admin2.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("items").EnumerateArray()
                    .Where(n => n.GetProperty("type").GetString() == "backup_failed").ToList();
            }
            Assert.NotEmpty(Assert.Single(told).GetProperty("data").GetProperty("error").GetString()!);
        }
        finally
        {
            await DropDatabaseAsync();
            File.Delete(notADirectory);
        }
    }

    [Fact]
    public async Task A_sign_in_revoked_since_the_backup_stays_revoked()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var user = await admin.CreateUserAsync("ola", "good-password-1");
            async Task<HttpClient> ProgramAsync(string name)
            {
                using var anyone = factory.CreateClient(new() { HandleCookies = false });
                var answer = await anyone.PostAsJsonAsync("/api/auth/macro-login", new { username = "ola", password = "good-password-1", client = name });
                var client = factory.CreateClient(new() { HandleCookies = false });
                client.DefaultRequestHeaders.Add("Cookie", "pdm_session=" + (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionToken").GetString());
                return client;
            }
            using var stolen = await ProgramAsync("Stolen laptop");
            using var kept = await ProgramAsync("Workstation");
            var zip = await admin.GetByteArrayAsync("/api/settings/backup");
            var token = (await admin.GetFromJsonAsync<JsonElement>("/api/macro-tokens")).EnumerateArray().Single(t => t.GetProperty("client").GetString() == "Stolen laptop");
            (await admin.DeleteAsync($"/api/macro-tokens/{token.GetProperty("id").GetGuid()}")).EnsureSuccessStatusCode();

            await RestoreAsync(admin, zip);
            Assert.Equal(HttpStatusCode.Unauthorized, (await stolen.GetAsync("/api/auth/me")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await kept.GetAsync("/api/auth/me")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        }
        finally { await DropDatabaseAsync(); }

        // Another server, which knows none of them, signs nobody out.
        connection = await FreshDatabaseAsync();
        try
        {
            byte[] zip;
            string session;
            await using (var old = Factory(connection))
            {
                using var admin = old.CreateClient();
                await admin.LoginAsync("admin", "admin");
                await admin.CreateUserAsync("ola", "good-password-1");
                using var anyone = old.CreateClient(new() { HandleCookies = false });
                session = (await (await anyone.PostAsJsonAsync("/api/auth/macro-login", new { username = "ola", password = "good-password-1", client = "CAD" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionToken").GetString()!;
                zip = await admin.GetByteArrayAsync("/api/settings/backup");
            }
            await DropDatabaseAsync();
            await using var moved = Factory(await FreshDatabaseAsync());
            using var admin2 = moved.CreateClient();
            await admin2.LoginAsync("admin", "admin");
            await RestoreAsync(admin2, zip);
            using var program = moved.CreateClient(new() { HandleCookies = false });
            program.DefaultRequestHeaders.Add("Cookie", "pdm_session=" + session);
            Assert.Equal(HttpStatusCode.OK, (await program.GetAsync("/api/auth/me")).StatusCode);
        }
        finally { await DropDatabaseAsync(); }
    }

    // From Windows to Docker or the other way round: another separator, another root, a server that
    // was never used.
    [Fact]
    public async Task A_server_moves_to_another_system_with_all_its_files()
    {
        const string windows = @"C:\ProgramData\EasyPDM\storage", linux = "/data/storage";
        var (root, separator) = OperatingSystem.IsWindows() ? (linux, "/") : (windows, "\\");
        var connection = await FreshDatabaseAsync();
        try
        {
            byte[] zip;
            Guid part, attachment, binned, project, projectFile, odd;
            byte[] bytes = RandomNumberGenerator.GetBytes(4000), sheet = RandomNumberGenerator.GetBytes(700), notes = RandomNumberGenerator.GetBytes(300);
            await using (var old = Factory(connection))
            {
                using var admin = old.CreateClient();
                await admin.LoginAsync("admin", "admin");
                (part, attachment) = await ItemWithFileAsync(admin, "Śruba żółta", bytes);
                (binned, _) = await ItemWithFileAsync(admin, "W koszu", bytes);
                (await admin.DeleteAsync($"/api/items/{binned}")).EnsureSuccessStatusCode();
                project = await admin.CreateProjectAsync("Prasa");
                using var form = new MultipartFormDataContent { { new ByteArrayContent(sheet), "file", "Zakres prac.pdf" } };
                var added = await admin.PostAsync($"/api/projects/{project}/attachments", form);
                added.EnsureSuccessStatusCode();
                projectFile = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
                using var named = new MultipartFormDataContent { { new ByteArrayContent(notes), "file", "notes.a:b" } };
                var taken = await admin.PostAsync($"/api/items/{part}/attachments", named);
                taken.EnsureSuccessStatusCode();
                odd = (await taken.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

                await using (var conn = new NpgsqlConnection(connection))
                {
                    await conn.OpenAsync();
                    foreach (var table in StoragePaths.FileTables)
                    {
                        await using var foreign = new NpgsqlCommand(
                            $"UPDATE {table} SET file_path = @root || replace(replace(substr(file_path, @from), '/', @separator), '\\', @separator) WHERE file_path IS NOT NULL;", conn);
                        foreign.Parameters.AddWithValue("root", root);
                        foreign.Parameters.AddWithValue("separator", separator);
                        foreign.Parameters.AddWithValue("from", Path.GetFullPath(old.StorageRoot).Length + 1);
                        await foreign.ExecuteNonQueryAsync();
                    }
                    // Stored on Linux before 26.12.28, under an ending that Windows does not take.
                    await using var early = new NpgsqlCommand("UPDATE item_attachments SET file_path = replace(file_path, '.a_b', '.a:b') WHERE id = @id;", conn);
                    early.Parameters.AddWithValue("id", odd);
                    Assert.Equal(1, await early.ExecuteNonQueryAsync());
                }
                var made = new MemoryStream();
                await made.WriteAsync(await admin.GetByteArrayAsync("/api/settings/backup"));
                using (var archive = new ZipArchive(made, ZipArchiveMode.Update, leaveOpen: true))
                {
                    archive.GetEntry("missing-files.txt")?.Delete();   // the paths of another system
                    archive.GetEntry("storage-root.txt")!.Delete();
                    await using var writer = new StreamWriter(archive.CreateEntry("storage-root.txt").Open());
                    await writer.WriteAsync(root);
                    await writer.FlushAsync();
                }
                using (var archive = new ZipArchive(made, ZipArchiveMode.Update, leaveOpen: true))
                {
                    var stored = Assert.Single(archive.Entries, e => e.FullName.EndsWith(".a_b"));
                    var name = stored.FullName;
                    stored.Delete();
                    await using var early = archive.CreateEntry(name.Replace(".a_b", ".a:b")).Open();
                    await early.WriteAsync(notes);
                }
                zip = made.ToArray();
            }
            await DropDatabaseAsync();

            await using var moved = Factory(await FreshDatabaseAsync());
            using var admin2 = moved.CreateClient();
            await admin2.LoginAsync("admin", "admin");
            var result = await RestoreAsync(admin2, zip);
            Assert.Equal(0, result.GetProperty("filesMissing").GetInt32());
            Assert.Equal(4, result.GetProperty("pathsRewritten").GetInt32());

            using var again = moved.CreateClient();
            await again.LoginAsync("admin", "admin");
            Assert.Equal(bytes, await again.GetByteArrayAsync($"/api/attachments/{attachment}/file"));
            Assert.Equal(sheet, await again.GetByteArrayAsync($"/api/project-attachments/{projectFile}/download"));
            Assert.Equal(notes, await again.GetByteArrayAsync($"/api/attachments/{odd}/file"));
            var entry = await again.RecycleBinEntryAsync(binned);
            (await again.PostAsync($"/api/recycle-bin/{entry}/restore", null)).EnsureSuccessStatusCode();
            // It works on: a new file goes to this server's storage, and a new backup is whole.
            await ItemWithFileAsync(again, "Nowa", bytes);
            using (var archive = new ZipArchive(new MemoryStream(await again.GetByteArrayAsync("/api/settings/backup"))))
                Assert.Null(archive.GetEntry("missing-files.txt"));
        }
        finally { await DropDatabaseAsync(); }
    }

    // Earlier versions of CAD files (FileVersions.cs), on a server that keeps its storage elsewhere,
    // together with an item numbered in hexadecimal, whose index calls functions during the restore.
    [Fact]
    public async Task A_backup_brings_back_earlier_file_versions_and_hexadecimal_numbers()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            byte[] zip;
            Guid item;
            await using (var factory = Factory(connection))
            {
                using var admin = factory.CreateClient();
                await admin.LoginAsync("admin", "admin");
                (await admin.PatchAsJsonAsync("/api/settings/file-versions", new { enabled = true })).EnsureSuccessStatusCode();
                (await admin.PatchAsJsonAsync("/api/settings/item-number-format", new { hex = true, digits = 4 })).EnsureSuccessStatusCode();
                item = await admin.CreateNodeAsync(await admin.CreateProjectAsync("Versions"), "Shaft", "part");
                foreach (var content in new byte[][] { [1, 1, 1], [2, 2] })
                {
                    using var form = new MultipartFormDataContent { { new ByteArrayContent(content), "file", "shaft.A.sldprt" }, { new StringContent("cad"), "role" } };
                    (await admin.PostAsync($"/api/items/{item}/attachments", form)).EnsureSuccessStatusCode();
                }
                zip = await admin.GetByteArrayAsync("/api/settings/backup");
            }
            await using (var factory = Factory(connection))
            {
                using var admin = factory.CreateClient();
                await admin.LoginAsync("admin", "admin");
                Assert.Equal(0, (await RestoreAsync(admin, zip)).GetProperty("filesMissing").GetInt32());
                // The same server: another one would have a storage folder of its own, without these files.
                await admin.LoginAsync("admin", "admin");
                var version = Assert.Single((await admin.GetFromJsonAsync<JsonElement>($"/api/items/{item}/file-versions")).EnumerateArray());
                Assert.Equal([1, 1, 1], await admin.GetByteArrayAsync($"/api/file-versions/{version.GetProperty("id").GetGuid()}/file"));
                var label = (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{item}")).GetProperty("itemNumberLabel").GetString();
                Assert.Equal(item, (await admin.GetFromJsonAsync<JsonElement>($"/api/items/by-label/{label}")).GetProperty("id").GetGuid());
            }
        }
        finally
        {
            await DropDatabaseAsync();
        }
    }

    [Fact]
    public async Task A_backup_of_an_empty_storage_empties_it_again()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var zip = await admin.GetByteArrayAsync("/api/settings/backup");
            using (var archive = new ZipArchive(new MemoryStream(zip)))
                Assert.Null(archive.GetEntry("missing-files.txt"));
            await ItemWithFileAsync(admin, "Later", RandomNumberGenerator.GetBytes(500));
            Assert.Equal(0, (await RestoreAsync(admin, zip)).GetProperty("filesMissing").GetInt32());
            Assert.Empty(factory.FilesInStorage());
        }
        finally { await DropDatabaseAsync(); }
    }

    [Fact]
    public async Task Something_that_is_not_an_EasyPDM_backup_is_refused_and_changes_nothing()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");

        using var notZip = new MultipartFormDataContent { { new ByteArrayContent("hello"u8.ToArray()), "file", "x.zip" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/settings/restore", notZip)).StatusCode);

        var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntry("readme.txt");
        using var foreignZip = new MultipartFormDataContent { { new ByteArrayContent(ms.ToArray()), "file", "other.zip" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/settings/restore", foreignZip)).StatusCode);
    }

    // A file deleted while the share is away stays on it; it goes once the share is back. Neither
    // that file nor an upload that never finished is in a backup.
    [Fact]
    public async Task FileDeletedWhileTheStorageWasAway_IsDeletedLater_AndUnfinishedUploadsAreNotBackedUp()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var (_, attachment) = await ItemWithFileAsync(admin, "Axle", [1, 2, 3]);
            var root = factory.StorageRoot;
            Directory.Move(root, root + "-share");
            Directory.CreateDirectory(root);
            (await admin.DeleteAsync($"/api/attachments/{attachment}")).EnsureSuccessStatusCode();
            Directory.Delete(root);
            Directory.Move(root + "-share", root);
            var incoming = Directory.CreateDirectory(Path.Combine(root, ".incoming")).FullName;
            await File.WriteAllTextAsync(Path.Combine(incoming, "unfinished"), "half");
            Assert.Single(Directory.GetFiles(Path.Combine(root, "attachments"), "*", SearchOption.AllDirectories));

            (await admin.GetAsync("/api/settings/backup")).EnsureSuccessStatusCode();
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "attachments"), "*", SearchOption.AllDirectories));
            using var zip = new ZipArchive(await admin.GetStreamAsync("/api/settings/backup"));
            Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("storage/"));
        }
        finally { await DropDatabaseAsync(); }
    }
}
