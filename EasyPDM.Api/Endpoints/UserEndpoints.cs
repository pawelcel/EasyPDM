using Npgsql;

// Zarządzanie kontami — wyłącznie dla administratora. Zwykły użytkownik (rola "user") nie
// może dodawać/edytować/usuwać kont — sprawdzane tutaj przez IsAdmin, niezależnie od tego,
// że middleware w Program.cs już wymaga samego zalogowania na każdej ścieżce /api/*.
static class UserEndpoints
{
    public static void MapUserEndpoints(this WebApplication app, string connectionString)
    {
        // GET /api/users
        app.MapGet("/api/users", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            const string sql = "SELECT id, username, display_name, email, role, first_name, last_name FROM users ORDER BY username;";
            await using var cmd = new NpgsqlCommand(sql, conn);

            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new
                {
                    id = reader.GetGuid(0),
                    username = reader.GetString(1),
                    displayName = reader.GetString(2),
                    email = reader.IsDBNull(3) ? null : reader.GetString(3),
                    role = reader.GetString(4),
                    firstName = reader.IsDBNull(5) ? null : reader.GetString(5),
                    lastName = reader.IsDBNull(6) ? null : reader.GetString(6),
                });
            }

            return Results.Ok(result);
        });

        // POST /api/users   body: { username, password, displayName, firstName, lastName, email?, role }
        app.MapPost("/api/users", async (HttpContext ctx, CreateUserRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            if (string.IsNullOrWhiteSpace(body.Username))
                return Results.BadRequest("A username is required.");
            if (string.IsNullOrWhiteSpace(body.Password))
                return Results.BadRequest("A password is required.");
            if (PasswordPolicy.Validate(body.Password) is { } passwordError)
                return Results.BadRequest(passwordError);
            if (string.IsNullOrWhiteSpace(body.DisplayName))
                return Results.BadRequest("A display name is required.");
            if (string.IsNullOrWhiteSpace(body.FirstName) || string.IsNullOrWhiteSpace(body.LastName))
                return Results.BadRequest("First and last name are required.");
            if (body.Role != "admin" && body.Role != "user")
                return Results.BadRequest("Invalid role — allowed: 'admin', 'user'.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            var userId = Guid.NewGuid();
            const string sql = """
                INSERT INTO users (id, username, display_name, first_name, last_name, email, password_hash, role)
                VALUES (@id, @username, @displayName, @firstName, @lastName, @email, @hash, @role);
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", userId);
            cmd.Parameters.AddWithValue("username", body.Username.Trim());
            cmd.Parameters.AddWithValue("displayName", body.DisplayName.Trim());
            cmd.Parameters.AddWithValue("firstName", body.FirstName!.Trim());
            cmd.Parameters.AddWithValue("lastName", body.LastName!.Trim());
            // Pusty e-mail to brak e-maila (NULL), nie pusty napis -- okno edycji wysyła "" po wyczyszczeniu pola.
            cmd.Parameters.AddWithValue("email", string.IsNullOrWhiteSpace(body.Email) ? DBNull.Value : body.Email.Trim());
            cmd.Parameters.AddWithValue("hash", PasswordHasher.Hash(body.Password));
            cmd.Parameters.AddWithValue("role", body.Role);

            try
            {
                await cmd.ExecuteNonQueryAsync();
            }
            catch (PostgresException e) when (e.SqlState == "23505")
            {
                return Results.Conflict("A user with this name already exists.");
            }

            return Results.Created($"/api/users/{userId}", new { id = userId });
        });

        // PATCH /api/users/{id}   body: { displayName?, firstName?, lastName?, email?, role?, password?, currentPassword? }
        // currentPassword: the administrator's own, whoever's password is being set.
        app.MapPatch("/api/users/{id:guid}", async (Guid id, HttpContext ctx, UpdateUserRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            if (body.Role is not null && body.Role != "admin" && body.Role != "user")
                return Results.BadRequest("Invalid role — allowed: 'admin', 'user'.");
            // Imienia, nazwiska ani wyświetlanej nazwy nie da się wyczyścić — przysłane puste to błąd,
            // pominięte (null) to "bez zmian".
            if (body.FirstName is { } f && string.IsNullOrWhiteSpace(f) || body.LastName is { } l && string.IsNullOrWhiteSpace(l))
                return Results.BadRequest("First and last name cannot be empty.");
            // Puste hasło = bez zmiany; podane musi spełniać wymagania.
            if (!string.IsNullOrEmpty(body.Password) && PasswordPolicy.Validate(body.Password) is { } passwordError)
                return Results.BadRequest(passwordError);
            if (body.DisplayName is { } d && string.IsNullOrWhiteSpace(d))
                return Results.BadRequest("The display name cannot be empty.");

            var actor = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!string.IsNullOrEmpty(body.Password) && await AuthEndpoints.CheckOwnPasswordAsync(connectionString, actor, body.CurrentPassword,
                    actor.Id == id ? "The current password is incorrect." : "Your own password is incorrect.") is { } refused)
                return refused;

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            // Nie pozwalamy odebrać roli administratora ostatniemu adminowi w systemie —
            // inaczej nikt nie mógłby już zarządzać użytkownikami. Sam warunek w WHERE nie wystarcza:
            // two administrators taking the role from each other change different rows, and each
            // statement still counts both. So such changes go one at a time (LockAdminsAsync).
            // "@role IS DISTINCT FROM 'user'" (NULL-safe) — bez tego NULL (czyli "nie zmieniaj
            // roli") w porównaniu z 'user' dawałoby SQL NULL zamiast true, więc zwykłe zmiany
            // nazwy/e-maila/hasła (bez dotykania roli) byłyby błędnie blokowane dla adminów.
            const string sql = """
                UPDATE users SET
                    display_name = COALESCE(@displayName, display_name),
                    first_name = COALESCE(@firstName, first_name),
                    last_name = COALESCE(@lastName, last_name),
                    email = CASE WHEN @emailProvided THEN @email ELSE email END,
                    role = COALESCE(@role, role),
                    password_hash = COALESCE(@hash, password_hash)
                WHERE id = @id
                  AND (@role IS DISTINCT FROM 'user' OR role <> 'admin'
                       OR (SELECT COUNT(*) FROM users WHERE role = 'admin') > 1);
                """;
            await using var tx = await conn.BeginTransactionAsync();
            await LockAdminsAsync(conn, tx);
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("displayName", (object?)body.DisplayName?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("firstName", (object?)body.FirstName?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("lastName", (object?)body.LastName?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("emailProvided", body.Email is not null);
            // Pusty e-mail to brak e-maila (NULL), nie pusty napis -- okno edycji wysyła "" po wyczyszczeniu pola.
            cmd.Parameters.AddWithValue("email", string.IsNullOrWhiteSpace(body.Email) ? DBNull.Value : body.Email.Trim());
            cmd.Parameters.AddWithValue("role", (object?)body.Role ?? DBNull.Value);
            cmd.Parameters.AddWithValue(
                "hash", string.IsNullOrEmpty(body.Password) ? DBNull.Value : PasswordHasher.Hash(body.Password));
            var affected = await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();

            if (affected == 0)
            {
                // 0 wierszy — albo user nie istnieje, albo (gdy body.Role == "user") to był
                // ostatni admin. Osobny odczyt tylko po to, żeby zwrócić właściwy komunikat.
                await using var existsCmd = new NpgsqlCommand("SELECT 1 FROM users WHERE id = @id;", conn);
                existsCmd.Parameters.AddWithValue("id", id);
                if (await existsCmd.ExecuteScalarAsync() is not null)
                    return Results.BadRequest("The last administrator cannot lose the administrator role.");
                return Results.NotFound();
            }

            // Pomiń, gdy admin zmienia WŁASNE hasło tędy — nie ma sensu informować kogoś o
            // czymś, co sam właśnie zrobił.
            // Hasło ustawione przez administratora unieważnia sesje tego konta (poza bieżącą, jeśli
            // administrator zmienia własne) — zob. AuthEndpoints.RevokeSessionsAsync.
            if (!string.IsNullOrEmpty(body.Password))
                await AuthEndpoints.RevokeSessionsAsync(conn, id, actor.Id == id ? AuthEndpoints.CurrentSessionToken(ctx) : null);
            if (!string.IsNullOrEmpty(body.Password) && actor.Id != id)
                await Notifications.NotifyAsync(conn, app.Logger, id, "password_changed", new { });

            return Results.Ok();
        });

        // DELETE /api/users/{id}
        app.MapDelete("/api/users/{id:guid}", async (Guid id, HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            // The last administrator stays: see LockAdminsAsync in PATCH above.
            const string sql = """
                DELETE FROM users
                WHERE id = @id
                  AND (role <> 'admin' OR (SELECT COUNT(*) FROM users WHERE role = 'admin') > 1);
                """;
            await using var tx = await conn.BeginTransactionAsync();
            await LockAdminsAsync(conn, tx);
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("id", id);
            var affected = await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();

            if (affected > 0)
                return Results.Ok();

            await using var existsCmd = new NpgsqlCommand("SELECT 1 FROM users WHERE id = @id;", conn);
            existsCmd.Parameters.AddWithValue("id", id);
            if (await existsCmd.ExecuteScalarAsync() is not null)
                return Results.BadRequest("The last administrator cannot be deleted.");
            return Results.NotFound();
        });
    }

    private static async Task LockAdminsAsync(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext('easypdm_admins'));", conn, tx);
        await cmd.ExecuteNonQueryAsync();
    }

    private static IResult Forbidden() => Results.Text("Administrator rights required.", statusCode: StatusCodes.Status403Forbidden);
}

record CreateUserRequest(string Username, string Password, string DisplayName, string? Email, string Role,
    string? FirstName = null, string? LastName = null);
record UpdateUserRequest(string? DisplayName, string? Email, string? Role, string? Password,
    string? FirstName = null, string? LastName = null, string? CurrentPassword = null);
