using Npgsql;

static class ConfigEndpoints
{
    // GET /api/config — pozwala klientom (np. makru FreeCAD działającemu na tej samej
    // maszynie/vaulcie co API) poznać lokalizację magazynu plików bez sztywnego kodowania
    // ścieżki po ich stronie.
    //
    // While earlier file versions are kept (FileVersions.cs) no location is given: a client that
    // shares the disk writes the new file over the old one, and there would be nothing to keep.
    // Without a location it sends the file over HTTP, as from any other computer. The same once any item
    // has CAD files without the revision in their name (migration 106): written over the old one, the
    // file of revision B would destroy the released revision A.
    public static void MapConfigEndpoints(this WebApplication app, string connectionString, StorageSettings storage)
    {
        app.MapGet("/api/config", async () =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                SELECT NOT EXISTS (SELECT 1 FROM system_state WHERE keep_file_versions OR NOT revision_in_file_name)
                   AND NOT EXISTS (SELECT 1 FROM items_all WHERE revision_in_file_name = false);
                """, conn);
            return Results.Ok(new { storageRoot = await cmd.ExecuteScalarAsync() is true ? storage.Path : "",
                // Drawings can be items of their own, and a CAD request may say itemType "drawing": an
                // add-on asks before offering it, since an older server would make a part of the file.
                drawingItems = true });
        });
    }
}
