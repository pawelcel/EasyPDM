using Npgsql;

// The database out of reach: PostgreSQL stopped, restarted or not taking connections. Answered with
// 503 and this message (Program.cs), wherever in a request it comes up.
static class DatabaseUnavailable
{
    // Not "nothing was saved": when the connection breaks at the very end, the change may have
    // been saved and only the confirmation lost.
    public const string Message =
        "The database is not available. When it is back, check whether your last change was saved.";

    public static bool Is(Exception e) => e switch
    {
        // An answer from the server: only the ones about the connection itself (class 08), the server
        // shutting down or starting (57P01-57P03), and no connections left (53300).
        PostgresException p => p.SqlState.StartsWith("08", StringComparison.Ordinal)
            || p.SqlState is "57P01" or "57P02" or "57P03" or "53300",
        NpgsqlException n => n.InnerException is IOException or System.Net.Sockets.SocketException or TimeoutException,
        _ => false,
    };
}
