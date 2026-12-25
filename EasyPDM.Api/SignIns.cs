using Npgsql;

// Restoring a backup brings back the sessions and program tokens of its day, also those revoked
// since: a stolen laptop's, or all of an account whose password was changed. What was not valid
// before the restore is not valid after it. Users this server did not know keep theirs, so that a
// move to a new server does not sign every CAD program out.
sealed class SignIns
{
    private readonly List<Guid> _users = [];
    private readonly List<string> _valid = [];

    public static async Task<SignIns> RememberAsync(string connectionString)
    {
        var known = new SignIns();
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT id, NULL FROM users UNION ALL SELECT NULL, token_hash FROM sessions UNION ALL SELECT NULL, token_hash FROM macro_tokens;", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            if (reader.IsDBNull(1))
                known._users.Add(reader.GetGuid(0));
            else
                known._valid.Add(reader.GetString(1));
        return known;
    }

    public async Task RevokeOthersAsync(string connectionString)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        foreach (var table in (string[])["sessions", "macro_tokens"])
        {
            await using var cmd = new NpgsqlCommand($"DELETE FROM {table} WHERE user_id = ANY(@users) AND token_hash <> ALL(@valid);", conn);
            cmd.Parameters.AddWithValue("users", _users);
            cmd.Parameters.AddWithValue("valid", _valid);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
