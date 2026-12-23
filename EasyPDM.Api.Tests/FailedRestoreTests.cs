using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// A restore that fails or is cut short leaves the database as it was, not a half of each.
public partial class BackupRestoreTests
{
    private static async Task SqlAsync(string connection, string sql)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<JsonElement> TryRestoreAsync(HttpClient admin, byte[] zip, bool despiteErrors)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(zip), "file", "backup.zip" } };
        if (despiteErrors)
            form.Add(new StringContent("true"), "replaceFilesDespiteErrors");
        var answer = await admin.PostAsync("/api/settings/restore", form);
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
        return await answer.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<bool> SetAsideLeftAsync(string connection)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"SELECT to_regnamespace('{DatabaseRestore.Aside}') IS NOT NULL;", conn);
        return (bool)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task A_backup_whose_database_is_cut_short_changes_nothing()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            await ItemWithFileAsync(admin, "Before", [1, 2, 3]);
            var zip = await admin.GetByteArrayAsync("/api/settings/backup");
            var (later, file) = await ItemWithFileAsync(admin, "Later", [4, 5, 6]);
            var schema = await SchemaAsync(connection);

            using var stream = new MemoryStream();
            stream.Write(zip);
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
            {
                using var dump = archive.GetEntry("database.dump")!.Open();
                dump.SetLength(dump.Length * 6 / 10);
            }
            var body = await TryRestoreAsync(admin, stream.ToArray(), despiteErrors: false);

            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.False(body.GetProperty("filesReplaced").GetBoolean());
            Assert.NotEqual("", body.GetProperty("warnings").GetString());
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/items/{later}")).StatusCode);
            Assert.Equal([4, 5, 6], await admin.GetByteArrayAsync($"/api/attachments/{file}/file"));
            Assert.Equal(schema, await SchemaAsync(connection));
            Assert.False(await SetAsideLeftAsync(connection));
            await ItemWithFileAsync(admin, "Still at work", [7]);
        }
        finally { await DropDatabaseAsync(); }
    }

    // A firm's own view, on a table of its own that is no longer there.
    [Fact]
    public async Task A_backup_with_an_error_is_restored_only_when_asked_to()
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            await SqlAsync(connection, "CREATE SCHEMA reports; CREATE TABLE reports.rates (rate int); CREATE VIEW firm_rates AS SELECT * FROM reports.rates;");
            var (before, file) = await ItemWithFileAsync(admin, "Before", [1, 2, 3]);
            var zip = await admin.GetByteArrayAsync("/api/settings/backup");
            await SqlAsync(connection, "DROP SCHEMA reports CASCADE;");
            var (later, _) = await ItemWithFileAsync(admin, "Later", [4, 5, 6]);

            var refused = await TryRestoreAsync(admin, zip, despiteErrors: false);
            Assert.False(refused.GetProperty("filesReplaced").GetBoolean());
            Assert.Contains("firm_rates", refused.GetProperty("warnings").GetString());
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/items/{later}")).StatusCode);

            var done = await TryRestoreAsync(admin, zip, despiteErrors: true);
            Assert.False(done.GetProperty("success").GetBoolean());
            Assert.True(done.GetProperty("filesReplaced").GetBoolean());
            await admin.LoginAsync("admin", "admin");
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/items/{later}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/items/{before}")).StatusCode);
            Assert.Equal([1, 2, 3], await admin.GetByteArrayAsync($"/api/attachments/{file}/file"));
            Assert.False(await SetAsideLeftAsync(connection));
        }
        finally { await DropDatabaseAsync(); }
    }

    // The program was stopped before the dump was in, in the middle of one taken in statement by
    // statement, or after it.
    [Theory]
    [InlineData("before", true)]
    [InlineData("middle", true)]
    [InlineData("after", false)]
    public async Task A_restore_cut_short_is_settled_at_the_next_start(string moment, bool previousIsBack)
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            string schema;
            await using (var factory = Factory(connection))
            {
                using var admin = factory.CreateClient();
                await admin.LoginAsync("admin", "admin");
                await ItemWithFileAsync(admin, "Before", [1, 2, 3]);
                schema = await SchemaAsync(connection);
            }
            await using (var conn = new NpgsqlConnection(connection))
            {
                await conn.OpenAsync();
                await DatabaseRestore.MoveAsync(conn, "public", DatabaseRestore.Aside);
            }
            if (moment != "before")
                await SqlAsync(connection, await File.ReadAllTextAsync(SchemaSql()));
            if (moment == "middle")
                await SqlAsync(connection, $"DROP TABLE item_problems CASCADE; COMMENT ON SCHEMA {DatabaseRestore.Aside} IS '{DatabaseRestore.Partial}';");

            await using (var factory = Factory(connection))
            {
                using var admin = factory.CreateClient();
                await admin.LoginAsync("admin", "admin");
                var items = await admin.GetStringAsync("/api/items");
                Assert.Equal(previousIsBack, items.Contains("Before"));
                Assert.False(await SetAsideLeftAsync(connection));
                Assert.Equal(schema, await SchemaAsync(connection));
                await ItemWithFileAsync(admin, "Still at work", [7]);
            }
        }
        finally { await DropDatabaseAsync(); }
    }
}
