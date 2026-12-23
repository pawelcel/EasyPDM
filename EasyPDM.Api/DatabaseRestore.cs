using System.Diagnostics;
using Npgsql;

// Restoring the database from a dump.
//
// pg_restore --clean drops only what the dump knows. A dump of an older version does not know the
// tables added since; they held on to the ones it wanted to drop, and what came out was a mix of
// two versions that did not work. So the present database is put aside first, whole, in a schema of
// its own, and the dump is restored into an empty place. It is dropped when that has worked, and
// put back when it has not, or when the program was stopped in the middle (RecoverAsync).
static class DatabaseRestore
{
    internal const string Aside = "easypdm_before_restore";
    private const string Discard = "easypdm_discard";
    // Noted on the schema while a dump is restored statement by statement: what is there then may
    // be half of it.
    internal const string Partial = "partial";

    private static volatile bool _running;

    // The database has no tables for a while: other requests are told so (Program.cs).
    public static bool Running => _running;
    public const string RunningMessage = "A backup is being restored. Try again when it has finished.";

    // Restored tells whether the database is now the one of the dump; otherwise it is as it was.
    // Errors without `despiteErrors` undo everything.
    public static async Task<(bool Restored, bool Clean, string Errors)> RunAsync(string connectionString, string dump, bool despiteErrors)
    {
        await using var conn = await OpenAsync(connectionString);
        _running = true;
        try
        {
            await MoveAsync(conn, "public", Aside);
            try
            {
                var (exitCode, errors) = await PgRestoreAsync(connectionString, dump, allOrNothing: true);
                var clean = exitCode == 0;
                if (exitCode != 0 && despiteErrors)
                {
                    await RunAsync(conn, $"COMMENT ON SCHEMA {Aside} IS '{Partial}';");
                    (_, errors) = await PgRestoreAsync(connectionString, dump, allOrNothing: false);
                    exitCode = 0;
                }
                if (exitCode == 0 && await HasUsersAsync(conn))
                {
                    await RunAsync(conn, $"DROP SCHEMA {Aside} CASCADE;");
                    return (true, clean, errors);
                }
                await PutBackAsync(conn);
                return (false, false, errors);
            }
            catch
            {
                // Without the connection this fails too, and is done at the next start.
                await PutBackAsync(conn);
                throw;
            }
        }
        finally
        {
            // Connections of the pool remember tables that are gone.
            NpgsqlConnection.ClearAllPools();
            _running = false;
        }
    }

    // At the start: a restore the program did not live to finish.
    public static async Task RecoverAsync(string connectionString, ILogger logger)
    {
        await using var conn = await OpenAsync(connectionString);
        await using var cmd = new NpgsqlCommand(
            "SELECT COALESCE(obj_description(oid, 'pg_namespace'), '') FROM pg_namespace WHERE nspname = @aside;", conn);
        cmd.Parameters.AddWithValue("aside", Aside);
        if (await cmd.ExecuteScalarAsync() is not string note)
            return;
        // It may still be at work by itself.
        await RunAsync(conn, "SELECT pg_terminate_backend(pid, 10000) FROM pg_stat_activity WHERE datname = current_database() AND application_name = 'pg_restore';");
        if (note != Partial && await HasUsersAsync(conn))
        {
            await RunAsync(conn, $"DROP SCHEMA {Aside} CASCADE;");
            logger.LogWarning("Restore: the program was stopped after the database had been restored; it is kept.");
            return;
        }
        await PutBackAsync(conn);
        logger.LogWarning("Restore: the program was stopped before the database was restored; the previous one is back.");
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, CommandTimeout = 0 }.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static async Task RunAsync(NpgsqlConnection conn, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<bool> HasUsersAsync(NpgsqlConnection conn)
    {
        await using var cmd = new NpgsqlCommand("SELECT to_regclass('public.users') IS NOT NULL;", conn);
        return await cmd.ExecuteScalarAsync() is true;
    }

    private static async Task PutBackAsync(NpgsqlConnection conn)
    {
        await using var tx = await conn.BeginTransactionAsync();
        await MoveAsync(conn, "public", Discard);
        await RunAsync(conn, $"DROP SCHEMA {Discard} CASCADE;");
        await MoveAsync(conn, Aside, "public");
        await RunAsync(conn, $"DROP SCHEMA {Aside};");
        await tx.CommitAsync();
    }

    // Moves everything in one schema to another, all or nothing. Not the schema itself: public has
    // an owner and rights of its own, and extensions stay in it. Indexes, constraints and the
    // sequences of columns go with their tables.
    internal static Task MoveAsync(NpgsqlConnection conn, string from, string to) => RunAsync(conn, $"""
        DO $move$
        DECLARE statement text;
        BEGIN
            CREATE SCHEMA IF NOT EXISTS {to};
            FOR statement IN
                SELECT format('ALTER %s %s SET SCHEMA {to}',
                              CASE c.relkind WHEN 'v' THEN 'VIEW' WHEN 'm' THEN 'MATERIALIZED VIEW' WHEN 'S' THEN 'SEQUENCE' ELSE 'TABLE' END, c.oid::regclass)
                FROM pg_class c
                WHERE c.relnamespace = '{from}'::regnamespace AND c.relkind IN ('r', 'p', 'v', 'm', 'S')
                  AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.classid = 'pg_class'::regclass AND d.objid = c.oid
                                  AND (d.deptype = 'e' OR c.relkind = 'S' AND d.deptype IN ('a', 'i')))
                UNION ALL
                SELECT format('ALTER ROUTINE %s SET SCHEMA {to}', p.oid::regprocedure)
                FROM pg_proc p
                WHERE p.pronamespace = '{from}'::regnamespace
                  AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.classid = 'pg_proc'::regclass AND d.objid = p.oid AND d.deptype = 'e')
                UNION ALL
                SELECT format('ALTER TYPE %s SET SCHEMA {to}', t.oid::regtype)
                FROM pg_type t
                WHERE t.typnamespace = '{from}'::regnamespace AND t.typtype IN ('e', 'd')
                  AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.classid = 'pg_type'::regclass AND d.objid = t.oid AND d.deptype = 'e')
            LOOP
                EXECUTE statement;
            END LOOP;
        END $move$;
        """);

    private static async Task<(int ExitCode, string Errors)> PgRestoreAsync(string connectionString, string dump, bool allOrNothing)
    {
        var csb = new NpgsqlConnectionStringBuilder(connectionString);
        var psi = new ProcessStartInfo
        {
            FileName = "pg_restore",
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-h");
        psi.ArgumentList.Add(csb.Host ?? "localhost");
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add((csb.Port == 0 ? 5432 : csb.Port).ToString());
        // The role of the connection string, as with pg_dump: it owns the tables.
        psi.ArgumentList.Add("-U");
        psi.ArgumentList.Add(csb.Username ?? "");
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(csb.Database ?? "");
        // A backup of another installation has another owner and other GRANTs (pdm_user instead of
        // easypdm). Everything is to belong to the role that restores it.
        psi.ArgumentList.Add("--no-owner");
        psi.ArgumentList.Add("--no-privileges");
        // What a firm keeps in schemas of its own is not ours to replace, and the extension of
        // public stayed in it.
        psi.ArgumentList.Add("--schema=public");
        if (allOrNothing)
            psi.ArgumentList.Add("--single-transaction");
        psi.ArgumentList.Add(dump);
        psi.Environment["PGPASSWORD"] = csb.Password ?? "";

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Could not start pg_restore.");
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, errors);
    }
}
