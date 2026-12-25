using Npgsql;

static class DatabaseConnections
{
    // Npgsql opens up to 100 connections and keeps them for minutes. PostgreSQL takes 100 in all, so
    // after a busy moment pg_dump got none and the backup failed. Requests above the limit wait for
    // a connection, so a request may never hold one while it opens another: enough of those at once
    // wait for each other until they fail.
    private const int Limit = 60;

    // A limit the administrator put in the connection string stays.
    public static string Limited(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (!builder.ShouldSerialize("Maximum Pool Size"))
            builder.MaxPoolSize = Limit;
        return builder.ConnectionString;
    }
}
