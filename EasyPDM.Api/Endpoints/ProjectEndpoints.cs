using System.Linq;
using Npgsql;

// Tworzenie, edycja i usuwanie projektów — wyłącznie dla administratora (ten sam wzorzec
// sprawdzania roli co w UserEndpoints/ItemEndpoints). Sam odczyt (GET) jest dostępny dla
// każdego zalogowanego użytkownika.
static class ProjectEndpoints
{
    public static void MapProjectEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/projects — lista projektów z liczbą elementów w każdym. Administrator widzi
        // wszystkie; zwykły użytkownik tylko te, do których został przypisany (project_users) —
        // nieprzypisany projekt jest dla niego tak, jakby nie istniał (nie pojawia się na liście,
        // więc nie da się go wybrać ani przejrzeć jego struktury przez UI).
        app.MapGet("/api/projects", async (HttpContext ctx) =>
        {
            var user = (CurrentUser)ctx.Items["CurrentUser"]!;

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            const string sql = """
                SELECT p.id, p.name, p.description, p.client, p.client_id, c.name,
                       p.client_name2_id, n2.name2, p.closed,
                       p.start_date, p.end_date, p.created_at, COUNT(i.id) AS item_count,
                       p.lead_contact_id, lc.first_name, lc.last_name,
                       p.main_language_id, p.multilingual,
                       ARRAY(SELECT ll.language_id FROM project_language_links ll
                             JOIN project_languages l ON l.id = ll.language_id
                             WHERE ll.project_id = p.id ORDER BY lower(l.name)) AS language_ids
                FROM projects p
                LEFT JOIN items i ON i.project_id = p.id
                LEFT JOIN clients c ON c.id = p.client_id
                LEFT JOIN client_name2 n2 ON n2.id = p.client_name2_id
                LEFT JOIN client_contacts lc ON lc.id = p.lead_contact_id
                WHERE @isAdmin OR EXISTS (
                    SELECT 1 FROM project_users pu WHERE pu.project_id = p.id AND pu.user_id = @userId
                )
                GROUP BY p.id, c.id, n2.id, lc.id
                ORDER BY c.name, n2.name2, p.name;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("isAdmin", user.Role == "admin");
            cmd.Parameters.AddWithValue("userId", user.Id);
            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                result.Add(ReadProject(reader));
            return Results.Ok(result);
        });

        // POST /api/projects   body: { name, description?, client?, clientName2Id?, closed, startDate?, endDate? }
        app.MapPost("/api/projects", async (HttpContext ctx, ProjectRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            if (string.IsNullOrWhiteSpace(body.Name))
                return Results.BadRequest("The project name cannot be empty.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", null);

            var name2Error = await ValidateClientName2Async(conn, body.ClientId, body.ClientName2Id);
            if (name2Error is not null)
                return Results.BadRequest(name2Error);

            var leadContactError = await ValidateLeadContactAsync(conn, body.ClientId, body.ClientName2Id, body.LeadContactId);
            if (leadContactError is not null)
                return Results.BadRequest(leadContactError);

            const string sql = """
                INSERT INTO projects (name, description, client_id, client_name2_id, closed, start_date, end_date, lead_contact_id)
                VALUES (@name, @description, @clientId, @clientName2Id, @closed, @startDate, @endDate, @leadContactId)
                RETURNING id, name, description, client, client_id,
                    (SELECT name FROM clients WHERE clients.id = client_id) AS client_name,
                    client_name2_id,
                    (SELECT name2 FROM client_name2 WHERE client_name2.id = client_name2_id) AS client_name2_name,
                    closed, start_date, end_date, created_at,
                    lead_contact_id,
                    (SELECT first_name FROM client_contacts WHERE client_contacts.id = lead_contact_id) AS lead_contact_first_name,
                    (SELECT last_name FROM client_contacts WHERE client_contacts.id = lead_contact_id) AS lead_contact_last_name,
                    main_language_id, multilingual,
                    ARRAY(SELECT ll.language_id FROM project_language_links ll
                          JOIN project_languages l ON l.id = ll.language_id
                          WHERE ll.project_id = projects.id ORDER BY lower(l.name)) AS language_ids;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("name", body.Name.Trim());
            cmd.Parameters.AddWithValue("description", (object?)body.Description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("clientId", (object?)body.ClientId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("clientName2Id", (object?)body.ClientName2Id ?? DBNull.Value);
            cmd.Parameters.AddWithValue("closed", body.Closed);
            cmd.Parameters.AddWithValue("startDate", (object?)body.StartDate ?? DBNull.Value);
            cmd.Parameters.AddWithValue("endDate", (object?)body.EndDate ?? DBNull.Value);
            cmd.Parameters.AddWithValue("leadContactId", (object?)body.LeadContactId ?? DBNull.Value);

            try
            {
                object project;
                Guid id;
                await using (var reader = await cmd.ExecuteReaderAsync())
                {
                    await reader.ReadAsync();
                    id = reader.GetGuid(0);
                    project = ReadProject(reader, itemCount: 0);
                }
                await history.SaveAsync(id);
                return Results.Ok(project);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                return Results.Conflict("A project with this name already exists.");
            }
        });

        // PATCH /api/projects/{id}   body: { name, description?, client?, clientName2Id?, closed, startDate?, endDate? }
        app.MapPatch("/api/projects/{id:guid}", async (Guid id, HttpContext ctx, ProjectRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            if (string.IsNullOrWhiteSpace(body.Name))
                return Results.BadRequest("The project name cannot be empty.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", id);

            var name2Error = await ValidateClientName2Async(conn, body.ClientId, body.ClientName2Id);
            if (name2Error is not null)
                return Results.BadRequest(name2Error);

            var leadContactError = await ValidateLeadContactAsync(conn, body.ClientId, body.ClientName2Id, body.LeadContactId);
            if (leadContactError is not null)
                return Results.BadRequest(leadContactError);

            const string sql = """
                UPDATE projects SET
                    name = @name,
                    description = @description,
                    client_id = @clientId,
                    client_name2_id = @clientName2Id,
                    closed = @closed,
                    start_date = @startDate,
                    end_date = @endDate,
                    lead_contact_id = @leadContactId
                WHERE id = @id
                RETURNING id, name, description, client, client_id,
                    (SELECT name FROM clients WHERE clients.id = client_id) AS client_name,
                    client_name2_id,
                    (SELECT name2 FROM client_name2 WHERE client_name2.id = client_name2_id) AS client_name2_name,
                    closed, start_date, end_date, created_at,
                    (SELECT COUNT(*) FROM items WHERE items.project_id = projects.id),
                    lead_contact_id,
                    (SELECT first_name FROM client_contacts WHERE client_contacts.id = lead_contact_id) AS lead_contact_first_name,
                    (SELECT last_name FROM client_contacts WHERE client_contacts.id = lead_contact_id) AS lead_contact_last_name,
                    main_language_id, multilingual,
                    ARRAY(SELECT ll.language_id FROM project_language_links ll
                          JOIN project_languages l ON l.id = ll.language_id
                          WHERE ll.project_id = projects.id ORDER BY lower(l.name)) AS language_ids;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("name", body.Name.Trim());
            cmd.Parameters.AddWithValue("description", (object?)body.Description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("clientId", (object?)body.ClientId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("clientName2Id", (object?)body.ClientName2Id ?? DBNull.Value);
            cmd.Parameters.AddWithValue("closed", body.Closed);
            cmd.Parameters.AddWithValue("startDate", (object?)body.StartDate ?? DBNull.Value);
            cmd.Parameters.AddWithValue("endDate", (object?)body.EndDate ?? DBNull.Value);
            cmd.Parameters.AddWithValue("leadContactId", (object?)body.LeadContactId ?? DBNull.Value);

            try
            {
                object project;
                await using (var reader = await cmd.ExecuteReaderAsync())
                {
                    if (!await reader.ReadAsync())
                        return Results.NotFound();
                    project = ReadProject(reader);
                }
                // A changed client or Name 2 leaves out the people on the client's side who
                // belong to the old one (project_contacts), as the lead check above would.
                await ProjectContactEndpoints.PruneAsync(conn, id);
                await history.SaveAsync();
                return Results.Ok(project);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                return Results.Conflict("A project with this name already exists.");
            }
        });

        // PATCH /api/projects/{id}/closed   body: { closed }
        // Zamknięcie/otwarcie projektu RUSZA WYŁĄCZNIE tę jedną flagę — w odróżnieniu od
        // PATCH /api/projects/{id} wyżej, które zapisuje cały formularz. To nie jest
        // kosmetyka: przycisk stoi w belce nad drzewem, a więc POZA formularzem właściwości.
        // Gdyby wysyłał cały obiekt projektu, to kliknięcie zaraz po edycji któregoś pola
        // wysłałoby stan sprzed tej edycji (kliknięcie odpala najpierw blur pola, czyli jego
        // własny zapis, a tuż po nim ten drugi PATCH ze STARYMI danymi) — dwa równoległe
        // zapisy, których kolejność zakończenia nie jest gwarantowana. Przy osobnym
        // endpoincie nie ma czego nadpisać, więc wyścig znika u źródła zamiast być obchodzony
        // sztuczkami z fokusem po stronie UI.
        app.MapPatch("/api/projects/{id:guid}/closed", async (Guid id, HttpContext ctx, ProjectClosedRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", id);

            await using var cmd = new NpgsqlCommand(
                "UPDATE projects SET closed = @closed WHERE id = @id;", conn);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("closed", body.Closed);
            if (await cmd.ExecuteNonQueryAsync() == 0)
                return Results.NotFound();
            await history.SaveAsync();

            return Results.Ok(new { id, closed = body.Closed });
        });

        // PATCH /api/projects/{id}/languages   body: { mainLanguageId, multilingual, languageIds }
        // Języki projektu zapisywane osobno od formularza właściwości -- z tego samego powodu
        // co /closed wyżej: to przełącznik i lista pól wyboru, które zapisują się od razu po
        // kliknięciu, a pełny PATCH formularza wysłany w tym samym momencie (blur pola)
        // mógłby nadpisać jedno drugim. Projekt wielojęzyczny zawsze ma na liście swój język
        // główny (dokładany tutaj, nawet jeśli nie przyszedł); jednojęzyczny ma listę pustą,
        // a przysłane languageIds są wtedy ignorowane.
        app.MapPatch("/api/projects/{id:guid}/languages", async (Guid id, HttpContext ctx, ProjectLanguagesRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            int[] languageIds = body.Multilingual
                ? (body.LanguageIds ?? []).Append(body.MainLanguageId).Distinct().ToArray()
                : [];

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            await using (var check = new NpgsqlCommand(
                "SELECT COUNT(*) FROM project_languages WHERE id = ANY(@ids);", conn))
            {
                var all = languageIds.Append(body.MainLanguageId).Distinct().ToArray();
                check.Parameters.AddWithValue("ids", all);
                if ((long)(await check.ExecuteScalarAsync())! != all.Length)
                    return Results.BadRequest("The selected language is not on the documentation language list.");
            }

            await using var tx = await conn.BeginTransactionAsync();
            await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", id, tx);
            await using (var update = new NpgsqlCommand(
                "UPDATE projects SET main_language_id = @main, multilingual = @multi WHERE id = @id;", conn, tx))
            {
                update.Parameters.AddWithValue("id", id);
                update.Parameters.AddWithValue("main", body.MainLanguageId);
                update.Parameters.AddWithValue("multi", body.Multilingual);
                if (await update.ExecuteNonQueryAsync() == 0)
                    return Results.NotFound();
            }
            await using (var clear = new NpgsqlCommand("DELETE FROM project_language_links WHERE project_id = @id;", conn, tx))
            {
                clear.Parameters.AddWithValue("id", id);
                await clear.ExecuteNonQueryAsync();
            }
            await using (var insert = new NpgsqlCommand(
                "INSERT INTO project_language_links (project_id, language_id) SELECT @id, unnest(@ids);", conn, tx))
            {
                insert.Parameters.AddWithValue("id", id);
                insert.Parameters.AddWithValue("ids", languageIds);
                await insert.ExecuteNonQueryAsync();
            }
            await history.SaveAsync();
            await tx.CommitAsync();

            return Results.Ok(new { id, mainLanguageId = body.MainLanguageId, multilingual = body.Multilingual, languageIds });
        });

        // DELETE /api/projects/{id} — usuwa TYLKO sam projekt. Części/Złożenia, które do
        // niego należały, NIE są kasowane — zostają odpięte (project_id = NULL), czyli
        // stają się elementami "bez projektu", dokładnie w tym samym stanie co po ręcznym
        // "Usuń ze struktury" (zob. nullable_item_project): nadal w pełni istnieją, razem ze
        // swoimi plikami, załącznikami, tagami, historią i relacjami BOM, widoczne wyłącznie
        // przez globalne wyszukiwanie "Cała baza". Świadoma decyzja — usunięcie projektu to
        // usunięcie samego "kontenera", nie masowe kasowanie danych.
        //
        // items.project_id ma ON DELETE CASCADE (potrzebne osobno dla "Wyczyść bazę" w
        // Ustawieniach, które MA kasować elementy kaskadowo) — stąd jawne odpięcie PRZED
        // DELETE FROM projects, w jednej transakcji: bez tego kaskada zabrałaby ze sobą
        // wszystkie elementy projektu, zanim zdążylibyśmy je odpiąć.
        app.MapDelete("/api/projects/{id:guid}", async (Guid id, HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            // Nazwa projektu + kto był przypisany — zebrane PRZED DELETE (project_users jest
            // kaskadowo kasowane razem z projektem), żeby móc powiadomić przypisanych już PO
            // udanym usunięciu.
            string? projectName = null;
            await using (var nameCmd = new NpgsqlCommand("SELECT name FROM projects WHERE id = @id;", conn))
            {
                nameCmd.Parameters.AddWithValue("id", id);
                projectName = (string?)await nameCmd.ExecuteScalarAsync();
            }
            if (projectName is null)
                return Results.NotFound();

            var assignedUserIds = new List<Guid>();
            await using (var usersCmd = new NpgsqlCommand("SELECT user_id FROM project_users WHERE project_id = @id;", conn))
            {
                usersCmd.Parameters.AddWithValue("id", id);
                await using var reader = await usersCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    assignedUserIds.Add(reader.GetGuid(0));
            }

            // Zalaczniki projektu (oferta/zlecenie i zwykle) znikaja z bazy kaskada, ale ich pliki
            // w magazynie trzeba skasowac jawnie -- tak samo jak przy calkowitym usunieciu elementu
            // (zob. ItemEndpoints). Sciezki zbieramy PRZED DELETE, bo potem nie ma juz wierszy, po
            // ktorych mozna by te pliki odnalezc. Elementow to nie dotyczy: projekt ich nie kasuje,
            // tylko odpina (UPDATE ponizej), wiec ich pliki zostaja uzywane.
            var attachmentPaths = new List<string>();
            await using (var pathsCmd = new NpgsqlCommand(
                "SELECT file_path FROM project_attachments WHERE project_id = @id;", conn))
            {
                pathsCmd.Parameters.AddWithValue("id", id);
                await using var reader = await pathsCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    attachmentPaths.Add(reader.GetString(0));
            }

            await using (var tx = await conn.BeginTransactionAsync())
            {
                await using var history = await CatalogHistory.BeginAsync(conn, ctx, "project", id, tx);
                var itemIds = new List<Guid>();
                await using (var itemsCmd = new NpgsqlCommand("SELECT id FROM items WHERE project_id = @id FOR UPDATE;", conn, tx))
                {
                    itemsCmd.Parameters.AddWithValue("id", id);
                    await using var reader = await itemsCmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                        itemIds.Add(reader.GetGuid(0));
                }
                await StructureHistory.ProjectAsync(conn, tx, itemIds, null, (ctx.Items["CurrentUser"] as CurrentUser)?.Id);

                await using (var detachCmd = new NpgsqlCommand("UPDATE items SET project_id = NULL WHERE project_id = @id;", conn, tx))
                {
                    detachCmd.Parameters.AddWithValue("id", id);
                    await detachCmd.ExecuteNonQueryAsync();
                }

                await using (var deleteCmd = new NpgsqlCommand("DELETE FROM projects WHERE id = @id;", conn, tx))
                {
                    deleteCmd.Parameters.AddWithValue("id", id);
                    await deleteCmd.ExecuteNonQueryAsync();
                }

                await history.SaveAsync();
                await tx.CommitAsync();
            }

            // Dopiero po udanym commicie -- nieudane usuniecie nie moze zabrac plikow projektu,
            // ktory nadal istnieje.
            foreach (var path in attachmentPaths)
            {
                StoredFiles.Delete(path);
            }

            foreach (var userId in assignedUserIds)
                await Notifications.NotifyAsync(conn, app.Logger, userId, "project_deleted", new { projectName });

            return Results.Ok();
        });
    }

    // Kolumny 0-11 (id..createdAt) i "lead contact" mają zawsze tę samą pozycję względem
    // SIEBIE, ale item_count (kolumna 12) jest obecna tylko w zapytaniach GET/PATCH -- POST
    // go w ogóle nie SELECTuje (patrz wywołanie z itemCount: 0 niżej) -- stąd przesunięcie
    // o jedną kolumnę w zależności od tego, czy itemCount przyszedł z zewnątrz czy z bazy.
    private static object ReadProject(NpgsqlDataReader reader, long? itemCount = null)
    {
        var leadBase = itemCount is null ? 13 : 12;
        return new
        {
            id = reader.GetGuid(0),
            name = reader.GetString(1),
            description = reader.IsDBNull(2) ? null : reader.GetString(2),
            client = reader.IsDBNull(3) ? null : reader.GetString(3),
            clientId = reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4),
            clientName = reader.IsDBNull(5) ? null : reader.GetString(5),
            clientName2Id = reader.IsDBNull(6) ? (int?)null : reader.GetInt32(6),
            clientName2Name = reader.IsDBNull(7) ? null : reader.GetString(7),
            closed = reader.GetBoolean(8),
            startDate = reader.IsDBNull(9) ? (DateOnly?)null : reader.GetFieldValue<DateOnly>(9),
            endDate = reader.IsDBNull(10) ? (DateOnly?)null : reader.GetFieldValue<DateOnly>(10),
            createdAt = reader.GetDateTime(11),
            itemCount = itemCount ?? reader.GetInt64(12),
            leadContactId = reader.IsDBNull(leadBase) ? (int?)null : reader.GetInt32(leadBase),
            leadContactName = BuildContactName(reader, leadBase + 1, leadBase + 2),
            mainLanguageId = reader.GetInt32(leadBase + 3),
            multilingual = reader.GetBoolean(leadBase + 4),
            languageIds = reader.GetFieldValue<int[]>(leadBase + 5)
        };
    }

    private static string? BuildContactName(NpgsqlDataReader reader, int firstNameIndex, int lastNameIndex)
    {
        var firstName = reader.IsDBNull(firstNameIndex) ? null : reader.GetString(firstNameIndex);
        var lastName = reader.IsDBNull(lastNameIndex) ? null : reader.GetString(lastNameIndex);
        var name = string.Join(" ", new[] { firstName, lastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrEmpty(name) ? null : name;
    }

    // Projekt ma prawdziwy klucz obcy do JEDNEJ Nazwy 2 (nie dopasowanie po nazwie jak
    // properties.clientName2 na elementach) -- musi więc rzeczywiście należeć do
    // client_id z tego samego żądania, inaczej zapisalibyśmy niespójną parę. Zwraca komunikat
    // błędu (do BadRequest) albo null, gdy wszystko się zgadza (albo Name2 w ogóle nie podano).
    private static async Task<string?> ValidateClientName2Async(NpgsqlConnection conn, int? clientId, int? clientName2Id)
    {
        if (clientName2Id is null)
            return null;

        await using var cmd = new NpgsqlCommand("SELECT client_id FROM client_name2 WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", clientName2Id.Value);
        var actualClientId = (int?)await cmd.ExecuteScalarAsync();
        if (actualClientId is null)
            return "The given Name 2 does not exist.";
        if (actualClientId != clientId)
            return "The given Name 2 does not belong to the selected client.";
        return null;
    }

    // Prowadzący projekt musi być kontaktem TEGO klienta -- albo kontaktem samego klienta
    // (name2_id IS NULL, widoczny niezależnie od wybranej Nazwy 2), albo kontaktem
    // przypisanym dokładnie do tej Nazwy 2, którą ma projekt (client_name2_id) -- ten sam
    // zakres "główna + podrzędna dla wybranej Nazwy 2", z którego front buduje listę do
    // wyboru (GET .../clients/{id} + GET .../clients/{id}/name2/{name2Id}).
    internal static async Task<string?> ValidateLeadContactAsync(NpgsqlConnection conn, int? clientId, int? clientName2Id, int? leadContactId)
    {
        if (leadContactId is null)
            return null;
        if (clientId is null)
            return "A project lead cannot be set without a selected client.";

        await using var cmd = new NpgsqlCommand("SELECT client_id, name2_id FROM client_contacts WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", leadContactId.Value);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return "The given project lead contact does not exist.";
        var contactClientId = reader.GetInt32(0);
        int? contactName2Id = reader.IsDBNull(1) ? null : reader.GetInt32(1);
        if (contactClientId != clientId)
            return "The given contact does not belong to the selected client.";
        if (contactName2Id is not null && contactName2Id != clientName2Id)
            return "The given contact belongs to another of this client's Name 2 entries.";
        return null;
    }

    private static IResult Forbidden() => Results.Text("Administrator rights required.", statusCode: StatusCodes.Status403Forbidden);
}

record ProjectLanguagesRequest(int MainLanguageId, bool Multilingual, int[]? LanguageIds);

record ProjectRequest(string Name, string? Description, int? ClientId, int? ClientName2Id, bool Closed, DateOnly? StartDate, DateOnly? EndDate, int? LeadContactId);

record ProjectClosedRequest(bool Closed);
