using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Data written by releases of long ago, opened with this one. OldReleases/ holds a backup made by
// each of them after some work in it (projects, a released assembly, revisions, a client's files),
// and next to it a list of what that release itself showed. Their storage was
// /tmp/easypdm-old/v<version>/storage (backups of 0.6 do not say).
public partial class BackupRestoreTests
{
    public static TheoryData<string> OldReleases() => new("0.6", "0.9.1", "0.10.1", "26.12.8.1");

    private static string OldRelease(string file)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(SchemaSql())!).Parent!;
        return Path.Combine(dir.FullName, "EasyPDM.Api.Tests", "OldReleases", file);
    }

    // The new program over the old one: same database, same files.
    [Theory]
    [MemberData(nameof(OldReleases))]
    public async Task An_old_installation_is_brought_up_to_date_with_everything_in_it(string version)
    {
        var fresh = await SchemaAsync(await FreshDatabaseAsync());
        await DropDatabaseAsync();
        var connection = await EmptyDatabaseAsync();
        var unpacked = Directory.CreateTempSubdirectory("easypdm-tests-").FullName;
        try
        {
            ZipFile.ExtractToDirectory(OldRelease($"easypdm-{version}.zip"), unpacked);
            await PgRestoreAsync(connection, Path.Combine(unpacked, "database.dump"));
            await using var factory = Factory(connection);
            Directory.CreateDirectory(factory.StorageRoot);
            foreach (var file in Directory.EnumerateFiles(Path.Combine(unpacked, "storage"), "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(factory.StorageRoot, Path.GetRelativePath(Path.Combine(unpacked, "storage"), file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }
            await MoveOldPathsAsync(connection, $"/tmp/easypdm-old/v{version}/storage", factory.StorageRoot);

            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            await AssertAsItWasAsync(admin, factory, version);
            // Added to column by column over the years, it must end up as a new installation's.
            Assert.Equal(fresh, await SchemaAsync(connection));
        }
        finally
        {
            Directory.Delete(unpacked, recursive: true);
            await DropDatabaseAsync();
        }
    }

    // A backup of the old version put into a new installation.
    [Theory]
    [MemberData(nameof(OldReleases))]
    public async Task A_backup_of_an_old_release_is_restored_with_everything_in_it(string version)
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var body = await RestoreAsync(admin, await File.ReadAllBytesAsync(OldRelease($"easypdm-{version}.zip")));
            Assert.Equal((0, 0), (body.GetProperty("filesMissing").GetInt32(), body.GetProperty("filesDamaged").GetInt32()));
            await admin.LoginAsync("admin", "admin");
            await AssertAsItWasAsync(admin, factory, version);
        }
        finally { await DropDatabaseAsync(); }
    }

    private static async Task AssertAsItWasAsync(HttpClient admin, EasyPDMWebApplicationFactory factory, string version)
    {
        var was = JsonDocument.Parse(await File.ReadAllTextAsync(OldRelease($"easypdm-{version}.json"))).RootElement;
        async Task<JsonElement> Get(string url)
        {
            var answer = await admin.GetAsync("/api/" + url);
            Assert.True(answer.IsSuccessStatusCode, $"{url}: {(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}");
            return await answer.Content.ReadFromJsonAsync<JsonElement>();
        }

        foreach (var count in was.GetProperty("counts").EnumerateObject())
            Assert.True(count.Value.GetInt32() == (await Get(count.Name)).GetArrayLength(), count.Name);

        var highest = 0;
        foreach (var item in was.GetProperty("items").EnumerateArray())
        {
            var id = item.GetProperty("id").GetString();
            var now = await Get($"items/{id}");
            foreach (var field in new[] { "itemType", "fileName", "status", "revisionNumber", "itemNumber", "recordName", "projectId" })
                Assert.True(item.GetProperty(field).ToString() == now.GetProperty(field).ToString(), $"{field}: {item.GetProperty(field)} -> {now.GetProperty(field)}");
            Assert.True((await Get($"items/{id}/history")).GetArrayLength() >= item.GetProperty("history").GetInt32(), "history");
            if (item.GetProperty("itemNumber").ValueKind == JsonValueKind.Number)
                highest = Math.Max(highest, item.GetProperty("itemNumber").GetInt32());
        }
        foreach (var file in was.GetProperty("attachments").EnumerateArray())
            Assert.Equal(file.GetProperty("sha").GetString(),
                Convert.ToHexString(SHA256.HashData(await admin.GetByteArrayAsync($"/api/attachments/{file.GetProperty("id").GetString()}/file"))));
        foreach (var line in was.GetProperty("bom").EnumerateArray())
        {
            var children = (await Get($"items/{line.GetProperty("parent").GetString()}/children")).EnumerateArray()
                .Select(c => (Item: c.TryGetProperty("item", out var inner) ? inner : c, Line: c));
            var child = Assert.Single(children, c => c.Item.GetProperty("id").GetString() == line.GetProperty("child").GetString());
            var quantity = child.Line.TryGetProperty("quantity", out var q) ? q : child.Item.GetProperty("quantity");
            Assert.Equal(line.GetProperty("quantity").GetDouble(), quantity.ValueKind == JsonValueKind.Null ? 0 : quantity.GetDouble());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/items/{was.GetProperty("gone").GetString()}")).StatusCode);

        // And it can be worked in: by people with their old passwords, without a number given twice.
        using var user = factory.CreateClient();
        await user.LoginAsync("anowak", "haslo1234");
        var (made, _) = await ItemWithFileAsync(admin, "Nowa część", [1, 2, 3]);
        var number = (await Get($"items/{made}")).GetProperty("itemNumber").GetInt32();
        Assert.True(number > highest, $"{number} after {highest}");
        var search = await admin.GetAsync("/api/items?search=" + Uri.EscapeDataString("śruba"));
        Assert.Contains("Śruba", await search.Content.ReadAsStringAsync());
    }

    private static async Task<string> EmptyDatabaseAsync()
    {
        await using var conn = new NpgsqlConnection(ServerConnection());
        await conn.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {Database};", conn);
        await create.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(ServerConnection()) { Database = Database }.ConnectionString;
    }

    private static async Task PgRestoreAsync(string connection, string dump)
    {
        var csb = new NpgsqlConnectionStringBuilder(connection);
        var psi = new ProcessStartInfo("pg_restore") { RedirectStandardError = true };
        foreach (var argument in new[] { "-h", csb.Host!, "-p", csb.Port.ToString(), "-U", csb.Username!, "-d", csb.Database!, "--no-owner", "--no-privileges", dump })
            psi.ArgumentList.Add(argument);
        psi.Environment["PGPASSWORD"] = csb.Password;
        using var process = Process.Start(psi)!;
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, errors);
    }

    private static async Task MoveOldPathsAsync(string connection, string from, string to)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        var tables = await RowsAsync(conn, """
            SELECT table_name FROM information_schema.columns JOIN information_schema.tables USING (table_schema, table_name)
            WHERE table_schema = 'public' AND column_name = 'file_path' AND table_type = 'BASE TABLE';
            """);
        foreach (var table in tables)
        {
            await using var cmd = new NpgsqlCommand($"UPDATE {table} SET file_path = @to || substr(file_path, length(@from) + 1) WHERE starts_with(file_path, @from);", conn);
            cmd.Parameters.AddWithValue("from", from);
            cmd.Parameters.AddWithValue("to", to);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    // Tables, columns, constraints, indexes and views, one a line. The order of columns is left out: a
    // column added later stands at the end.
    private static async Task<string> SchemaAsync(string connection)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        return string.Join("\n", await RowsAsync(conn, """
            SELECT line FROM (
                SELECT format('column %s.%s %s null:%s default:%s', table_name, column_name, udt_name, is_nullable, column_default) AS line
                FROM information_schema.columns WHERE table_schema = 'public'
                UNION ALL SELECT format('constraint %s %s', conrelid::regclass, pg_get_constraintdef(oid))
                FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype <> 'n'
                UNION ALL SELECT regexp_replace(indexdef, 'INDEX \S+ ON', 'INDEX ON') FROM pg_indexes WHERE schemaname = 'public'
                UNION ALL SELECT format('trigger %s %s', tgrelid::regclass, tgname) FROM pg_trigger WHERE NOT tgisinternal
                UNION ALL SELECT format('function %s', oid::regprocedure) FROM pg_proc WHERE pronamespace = 'public'::regnamespace
            ) AS s ORDER BY line COLLATE "C";
            """));
    }

    private static async Task<List<string>> RowsAsync(NpgsqlConnection conn, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(reader.GetString(0));
        return rows;
    }
}
