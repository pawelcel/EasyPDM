using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace EasyPDM.Api.Tests;

public partial class BackupRestoreTests
{
    // The program started before the installer (or an administrator) loaded db/schema.sql must not
    // stand in its way; up to 26.12.31 it left the table schema_migrations behind, and one that did
    // is still there in such databases.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_schema_can_be_loaded_after_the_program_was_started_on_an_empty_database(bool leftByOldVersion)
    {
        var fresh = await SchemaAsync(await FreshDatabaseAsync());
        await DropDatabaseAsync();
        var connection = await EmptyDatabaseAsync();
        try
        {
            await MigrationRunner.ApplyPendingMigrationsAsync(connection, NullLogger.Instance);
            await using (var conn = new NpgsqlConnection(connection))
            {
                await conn.OpenAsync();
                await using (var tables = new NpgsqlCommand("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public';", conn))
                    Assert.Equal(0L, await tables.ExecuteScalarAsync());
                if (leftByOldVersion)
                {
                    await using var old = new NpgsqlCommand(
                        "CREATE TABLE schema_migrations (filename TEXT PRIMARY KEY, applied_at TIMESTAMPTZ NOT NULL DEFAULT now());", conn);
                    await old.ExecuteNonQueryAsync();
                }
                await using var schema = new NpgsqlCommand(await File.ReadAllTextAsync(SchemaSql()), conn);
                await schema.ExecuteNonQueryAsync();
            }
            Assert.Equal(fresh, await SchemaAsync(connection));

            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
        }
        finally { await DropDatabaseAsync(); }
    }
}
