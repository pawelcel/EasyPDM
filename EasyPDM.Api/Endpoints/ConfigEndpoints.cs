using Npgsql;

static class ConfigEndpoints
{
    // GET /api/config — pozwala klientom (np. makru FreeCAD działającemu na tej samej
    // maszynie/vaulcie co API) poznać lokalizację magazynu plików bez sztywnego kodowania
    // ścieżki po ich stronie.
    //
    // While earlier file versions are kept (FileVersions.cs) no location is given: a client that
    // shares the disk writes the new file over the old one, and there would be nothing to keep.
    // Without a location it sends the file over HTTP, as from any other computer.
    public static void MapConfigEndpoints(this WebApplication app, string connectionString, StorageSettings storage)
    {
        app.MapGet("/api/config", async () =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return Results.Ok(new { storageRoot = (await FileVersions.GetSettingAsync(conn)).Keep ? "" : storage.Path });
        });
    }
}
