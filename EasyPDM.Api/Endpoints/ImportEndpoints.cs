using System.Text;
using Npgsql;

// Settings -> Import (administrator): see ItemImport.cs.
static class ImportEndpoints
{
    private const long MaxFileSize = 20 * 1024 * 1024;
    private const int ShownIssues = 200;
    private const int ShownItems = 50;

    public static void MapImportEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/import/items/template?language=pl -- a CSV with every column and a few example lines
        app.MapGet("/api/import/items/template", (HttpContext ctx, string? language) =>
            !AuthEndpoints.IsAdmin(ctx)
                ? AdminOnly()
                : Results.File([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(ItemImport.Template(language))], "text/csv; charset=utf-8", "EasyPDM_import.csv"));

        // POST /api/import/items   form: file, projectId (optional), language (optional), save=true
        // Without "save" it only says what would happen. With errors nothing is ever saved.
        app.MapPost("/api/import/items", async (HttpRequest request, HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return AdminOnly();
            if (!request.HasFormContentType)
                return Results.BadRequest("Expected multipart/form-data.");
            var form = await request.ReadFormAsync();
            if (form.Files.GetFile("file") is not { } file)
                return Results.BadRequest("No file in the 'file' field.");
            if (file.Length > MaxFileSize)
                return Results.BadRequest("The file is too large.");
            Guid? projectId = null;
            if (form["projectId"].ToString() is { Length: > 0 } projectText)
            {
                if (!Guid.TryParse(projectText, out var parsed))
                    return Results.BadRequest("Invalid 'projectId'.");
                projectId = parsed;
            }
            var bytes = new MemoryStream();
            await file.CopyToAsync(bytes);
            // PostgreSQL text cannot hold a null character; a file with them is not a CSV anyway.
            var text = CsvText.Decode(bytes.ToArray(), form["language"]).Replace("\0", "");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            if (projectId is not null)
            {
                await using var check = new NpgsqlCommand("SELECT 1 FROM projects WHERE id = @id;", conn, tx);
                check.Parameters.AddWithValue("id", projectId.Value);
                if (await check.ExecuteScalarAsync() is null)
                    return Results.NotFound("The project does not exist.");
            }
            var save = form["save"] == "true";
            // Before reading what is already here: of two imports of one file the second finds it all.
            if (save)
                await StructureEndpoints.LockStructureAsync(conn, tx);
            var plan = await ItemImport.ReadAsync(conn, tx, text);
            var saved = save && plan.Errors.Count == 0;
            if (saved)
            {
                await ItemImport.SaveAsync(conn, tx, ctx, plan, projectId);
                await tx.CommitAsync();
            }

            var fresh = plan.Entries.Where(e => e.Existing is null).ToList();
            var parents = plan.Links.ToLookup(l => l.Child);
            return Results.Ok(new
            {
                saved,
                parts = fresh.Count(e => e.ItemType == "part"),
                assemblies = fresh.Count(e => e.ItemType == "assembly"),
                links = plan.Links.Count,
                existing = plan.Entries.Count - fresh.Count,
                newMaterials = plan.NewMaterials,
                newManufacturers = plan.NewManufacturers,
                errorCount = plan.Errors.Count,
                warningCount = plan.Warnings.Count,
                errors = plan.Errors.OrderBy(i => i.Line).Take(ShownIssues),
                warnings = plan.Warnings.OrderBy(i => i.Line).Take(ShownIssues),
                items = fresh.Take(ShownItems).Select(e => new
                {
                    line = e.Line,
                    number = e.Number,
                    name = e.Name,
                    itemType = e.ItemType,
                    kind = e.Kind,
                    parents = parents[e.Number].Select(l => new { number = l.Parent, quantity = l.Quantity }),
                }),
            });
        });
    }

    private static IResult AdminOnly() => Results.Text("Administrator rights required.", statusCode: StatusCodes.Status403Forbidden);
}
