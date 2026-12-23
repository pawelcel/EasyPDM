using System.Security.Cryptography;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

// Ustawienia administracyjne: lokalizacja magazynu plików (StorageRoot) i kopia zapasowa
// całego systemu (magazyn + baza PostgreSQL). Wyłącznie dla administratora.
static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(
        this WebApplication app, string connectionString, StorageSettings storage, string appSettingsPath)
    {
        // GET /api/settings/storage — bieżąca lokalizacja magazynu + podstawowe statystyki.
        app.MapGet("/api/settings/storage", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            var path = storage.Path;
            long fileCount = 0;
            long totalSizeBytes = 0;
            if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    if (StoredFiles.IsInternal(path, file))
                        continue;
                    fileCount++;
                    try { totalSizeBytes += new FileInfo(file).Length; } catch (IOException) { }
                }
            }

            return Results.Ok(new { path, fileCount, totalSizeBytes, available = await storage.IsAvailableAsync() });
        });

        // POST /api/settings/storage/move   body: { newPath, migrateExisting }
        // migrateExisting = false: zmienia tylko lokalizację dla NOWYCH plików — istniejące
        // zostają tam, gdzie są (każdy element i tak trzyma pełną, niezależną ścieżkę do
        // swojego pliku, więc to samo w sobie nic nie psuje).
        // migrateExisting = true: kopiuje WSZYSTKIE istniejące pliki do nowej lokalizacji,
        // przepisuje ścieżki w bazie (items/item_attachments) i dopiero po potwierdzonym
        // sukcesie kasuje stare pliki.
        app.MapPost("/api/settings/storage/move", async (HttpContext ctx, MoveStorageRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            if (string.IsNullOrWhiteSpace(body.NewPath))
                return Results.BadRequest("The new path cannot be empty.");
            if (!Path.IsPathRooted(body.NewPath))
                return Results.BadRequest("The path must be absolute (e.g. /mnt/disk/storage).");

            using var whole = StoredFiles.TryTakeWhole();
            if (whole is null)
                return StoredFiles.Busy();

            var oldPath = Path.GetFullPath(storage.Path);
            var newPath = Path.GetFullPath(body.NewPath);

            if (string.Equals(oldPath, newPath, StringComparison.Ordinal))
                return Results.BadRequest("The new path is the same as the current one.");

            // Without the files there is nothing to take along, and the paths would be rewritten to
            // where the files are not. Only the place for new files can still be changed.
            if (body.MigrateExisting && !await storage.IsAvailableAsync())
                throw new StorageUnavailableException();

            try
            {
                Directory.CreateDirectory(newPath);
                var probe = Path.Combine(newPath, $".pdm_write_test_{Guid.NewGuid():N}");
                await File.WriteAllTextAsync(probe, "");
                File.Delete(probe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Results.BadRequest($"Cannot write to the given location: {ex.Message}");
            }

            var migratedFiles = 0;
            if (body.MigrateExisting && Directory.Exists(oldPath))
            {
                migratedFiles = CopyDirectoryRecursive(oldPath, newPath);

                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync();
                await using var tx = await conn.BeginTransactionAsync();

                // Wszystkie tabele ze ścieżkami (StoragePaths.FileTables) — pominięta tabela
                // zostawiłaby file_path wskazujące na STARĄ, zaraz kasowaną lokalizację, i jej
                // pliki 404-owałyby trwale (tak było z załącznikami projektu i weryfikacji).
                await StoragePaths.RelocateAllAsync(conn, tx, oldPath, newPath, File.Exists);

                await tx.CommitAsync();

                // Stare pliki kasujemy DOPIERO po udanym skopiowaniu i przepisaniu bazy —
                // jeśli cokolwiek zawiedzie wcześniej, oryginał zostaje nietknięty.
                try { Directory.Delete(oldPath, recursive: true); } catch (IOException) { }
            }

            storage.Path = newPath;
            await storage.EnsureAvailableAsync();   // marks it
            await PersistStorageRootAsync(appSettingsPath, newPath);

            return Results.Ok(new { path = newPath, migratedFiles });
        });

        // POST /api/settings/storage/clear-database — kasuje wybrane kategorie danych
        // (projekty/elementy, katalog Materiałów, katalog Obróbek, katalog Producentów,
        // katalog Klientów, dane Firmy — nazwa i logo),
        // niezależnie od siebie — do wyboru w body. Zawsze zostają nietknięte: konta
        // użytkowników i ustawienia serwera (backup, prefiksy numeracji).
        app.MapPost("/api/settings/storage/clear-database", async (HttpContext ctx, ClearDatabaseRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            if (!body.Projects && !body.Materials && !body.Processes && !body.Manufacturers && !body.Clients && !body.Company)
                return Results.BadRequest("Choose at least one category to clear.");

            using var whole = StoredFiles.TryTakeWhole();
            if (whole is null)
                return StoredFiles.Busy();

            // Otherwise the files would stay behind, with nothing left that names them.
            await storage.EnsureAvailableAsync();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            var deletedProjects = 0;
            if (body.Projects)
            {
                // Elementy BEZ projektu (project_id IS NULL — "Cała baza" bez przypisania,
                // zob. 032_nullable_item_project.sql) nie zostaną skasowane przez kaskadę z
                // DELETE FROM projects poniżej (nie odwołują się do żadnego wiersza
                // projects) — bez tego czyszczenie zostawiałoby osierocone Części/Złożenia
                // z numerami, z którymi kolidowałby restart sekwencji numeracji niżej.
                await using (var cmd = new NpgsqlCommand("DELETE FROM items_all WHERE project_id IS NULL;", conn))
                    await cmd.ExecuteNonQueryAsync();

                // DELETE FROM projects kaskadowo kasuje items (project_id ON DELETE
                // CASCADE), a przez items dalej item_attachments/item_relations/
                // item_tags/item_revision_comments/item_status_history/
                // item_attachment_history/item_owner_history/project_users (wszystkie
                // ON DELETE CASCADE, zob. schema.sql) — jedno zapytanie wystarcza, żeby
                // wyczyścić wszystko powiązane z projektami/elementami na poziomie bazy.
                await using (var cmd = new NpgsqlCommand("DELETE FROM projects;", conn))
                    deletedProjects = await cmd.ExecuteNonQueryAsync();

                // Po skasowaniu WSZYSTKICH elementów baza gwarantowanie nie ma już
                // żadnego item_number — restart sekwencji od 1 jest więc zawsze
                // bezpieczny (bez ryzyka kolizji z czymkolwiek, co mogłoby jeszcze
                // istnieć), w odróżnieniu od ręcznego resetu
                // (POST .../item-number-sequence/reset), który musi się przed tym bronić.
                await using (var cmd = new NpgsqlCommand("ALTER SEQUENCE item_number_seq RESTART WITH 1;", conn))
                    await cmd.ExecuteNonQueryAsync();

                // Tagi istnieją niezależnie od elementów (item_tags kasuje się kaskadą, same tagi
                // nie), więc po wyczyszczeniu projektów zostawały wszystkie — w podpowiedziach i
                // filtrze "Całej bazy", przy pustej bazie. Usuwane są te, których nic już nie nosi.
                await using (var cmd = new NpgsqlCommand(
                    "DELETE FROM tags t WHERE NOT EXISTS (SELECT 1 FROM item_tags it WHERE it.tag_id = t.id);", conn))
                    await cmd.ExecuteNonQueryAsync();
            }

            if (body.Clients)
            {
                // Kaskadowo kasuje client_contacts i client_nodes (obie ON DELETE
                // CASCADE, zob. schema.sql) — projects.client_id ma ON DELETE SET NULL,
                // nieszkodliwe niezależnie od tego, czy Projekty są w tym wywołaniu też
                // czyszczone.
                await using var cmd = new NpgsqlCommand("DELETE FROM clients;", conn);
                await cmd.ExecuteNonQueryAsync();
            }

            if (body.Materials)
            {
                // Prosty, samodzielny katalog bez własnych plików na dysku (Części
                // trzymają tylko nazwę materiału jako wolny tekst we properties, bez FK).
                await using var cmd = new NpgsqlCommand("DELETE FROM materials;", conn);
                await cmd.ExecuteNonQueryAsync();
            }

            if (body.Processes)
            {
                // Jak materiały: samodzielny katalog bez plików na dysku; elementy trzymają
                // tylko nazwy obróbek w properties.processes, bez FK, więc zostają nietknięte.
                await using var cmd = new NpgsqlCommand("DELETE FROM processes;", conn);
                await cmd.ExecuteNonQueryAsync();
            }

            if (body.Company)
            {
                // Nazwa i logo firmy (Ustawienia -> Firma, migracja 067) — jeden wiersz w bazie.
                await using var cmd = new NpgsqlCommand("DELETE FROM company_profile;", conn);
                await cmd.ExecuteNonQueryAsync();
            }

            if (body.Manufacturers)
            {
                // DELETE FROM manufacturers kaskadowo kasuje też manufacturer_contacts
                // (ON DELETE CASCADE) — analogicznie bez własnych plików na dysku.
                await using var cmd = new NpgsqlCommand("DELETE FROM manufacturers;", conn);
                await cmd.ExecuteNonQueryAsync();
            }

            // Kaskady powyżej NIE ruszają fizycznych plików (ta sama lekcja co przy
            // DELETE /api/items/{id}) — trzeba skasować je tu osobno, i to selektywnie
            // wg wybranych kategorii: pliki elementów/załączników leżą pod storage.Path
            // bezpośrednio (katalogi nazwane UUID projektu) i pod storage.Path/attachments/,
            // a pliki węzłów Klientów osobno pod storage.Path/clients/ — więc przy
            // czyszczeniu samych Projektów NIE wolno ruszać "clients/", i odwrotnie.
            // Materiały/Producenci nigdy nie mają własnych plików na dysku.
            var deletedFiles = 0;
            if (body.Projects && Directory.Exists(storage.Path))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(storage.Path))
                {
                    if (StoredFiles.IsInternal(storage.Path, entry)
                        || string.Equals(Path.GetFileName(entry), "clients", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        if (Directory.Exists(entry))
                            Directory.Delete(entry, recursive: true);
                        else
                            File.Delete(entry);
                        deletedFiles++;
                    }
                    catch (IOException) { /* nie blokujemy reszty czyszczenia z powodu jednego pliku */ }
                }
            }

            if (body.Clients)
            {
                var clientsDir = Path.Combine(storage.Path, "clients");
                if (Directory.Exists(clientsDir))
                {
                    try
                    {
                        Directory.Delete(clientsDir, recursive: true);
                        deletedFiles++;
                    }
                    catch (IOException) { /* nie blokujemy reszty czyszczenia z powodu tego katalogu */ }
                }
            }

            return Results.Ok(new { deletedProjects, deletedFiles });
        });

        // GET /api/settings/backup — pg_dump bazy + magazyn plików spakowane w jeden ZIP.
        app.MapGet("/api/settings/backup", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            // Archiwum powstaje w pliku tymczasowym i jest wysyłane strumieniem, który usuwa plik
            // po wysłaniu — zob. TempFiles. Wcześniej całe ZIP-y trafiały do pamięci.
            var zipPath = TempFiles.NewPath("pdm_backup_download", ".zip");
            try
            {
                (await CreateBackupZipAsync(connectionString, storage, zipPath)).Log(app.Logger, "Backup");
            }
            catch (BackupFailedException ex)
            {
                TempFiles.TryDelete(zipPath);
                return Results.Problem(ex.Message);
            }
            catch
            {
                TempFiles.TryDelete(zipPath);
                throw;
            }

            var fileName = $"pdm-backup-{DateTime.Now:yyyy-MM-dd_HHmm}.zip";
            return Results.File(TempFiles.OpenDeleteOnClose(zipPath), "application/zip", fileName);
        });

        // GET /api/settings/backup-schedule — bieżący harmonogram automatycznej kopii zapasowej.
        app.MapGet("/api/settings/backup-schedule", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return Results.Ok(await GetBackupScheduleAsync(conn));
        });

        // PATCH /api/settings/backup-schedule   body: { enabled, frequency, dayOfWeek, dayOfMonth, hour, minute }
        app.MapPatch("/api/settings/backup-schedule", async (HttpContext ctx, BackupScheduleRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            if (body.Frequency != "daily" && body.Frequency != "weekly" && body.Frequency != "monthly")
                return Results.BadRequest("Invalid frequency — allowed: 'daily', 'weekly', 'monthly'.");
            if (body.Frequency == "weekly" && (body.DayOfWeek is null || body.DayOfWeek is < 0 or > 6))
                return Results.BadRequest("Frequency 'weekly' requires 'dayOfWeek' in the range 0-6.");
            if (body.Frequency == "monthly" && (body.DayOfMonth is null || body.DayOfMonth is < 1 or > 31))
                return Results.BadRequest("Frequency 'monthly' requires 'dayOfMonth' in the range 1-31.");
            if (body.Hour is < 0 or > 23)
                return Results.BadRequest("The hour must be in the range 0-23.");
            if (body.Minute is < 0 or > 59)
                return Results.BadRequest("The minute must be in the range 0-59.");
            if (body.RetentionCount is < 1 or > 365)
                return Results.BadRequest("The number of kept copies must be in the range 1-365.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            const string sql = """
                UPDATE backup_schedule SET
                    enabled = @enabled, frequency = @frequency,
                    day_of_week = @dayOfWeek, day_of_month = @dayOfMonth,
                    hour = @hour, minute = @minute, retention_count = @retentionCount
                WHERE id = true;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("enabled", body.Enabled);
            cmd.Parameters.AddWithValue("frequency", body.Frequency);
            cmd.Parameters.AddWithValue("dayOfWeek", (object?)body.DayOfWeek ?? DBNull.Value);
            cmd.Parameters.AddWithValue("dayOfMonth", (object?)body.DayOfMonth ?? DBNull.Value);
            cmd.Parameters.AddWithValue("hour", body.Hour);
            cmd.Parameters.AddWithValue("minute", body.Minute);
            cmd.Parameters.AddWithValue("retentionCount", body.RetentionCount);
            await cmd.ExecuteNonQueryAsync();

            return Results.Ok(await GetBackupScheduleAsync(conn));
        });

        // POST /api/settings/restore   multipart/form-data: file (ZIP z GET /settings/backup)
        // Odtwarza bazę (pg_restore --clean, więc nadpisuje WSZYSTKIE bieżące dane) i podmienia
        // cały magazyn plików na ten z kopii. To NIEODWRACALNA operacja — frontend pokazuje
        // ostrzeżenie przed wywołaniem. Po przywróceniu baza jest inna niż ta, z którą łączy
        // się pula połączeń Npgsql, więc czyścimy pule, żeby kolejne zapytania od razu
        // dostały świeże połączenia zamiast (potencjalnie nieaktualnych) z cache'u.
        app.MapPost("/api/settings/restore", async (HttpContext ctx, HttpRequest request) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            if (!request.HasFormContentType)
                return Results.BadRequest("Expected multipart/form-data.");

            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
                return Results.BadRequest("No backup file in the 'file' field.");
            using var whole = StoredFiles.TryTakeWhole();
            if (whole is null)
                return StoredFiles.Busy();

            // Before the database is touched: its files have to have somewhere to go.
            await storage.EnsureAvailableAsync();
            // An earlier restore that was cut short is finished first, or its files would come
            // over the ones of this one later.
            if (!await RestoredFiles.FinishInterruptedAsync(connectionString, storage, app.Logger))
                return StoredFiles.Busy();

            // Podmienić pliki także wtedy, gdy pg_restore zgłosi błędy (zob. niżej).
            var replaceFilesDespiteErrors = string.Equals(form["replaceFilesDespiteErrors"], "true", StringComparison.OrdinalIgnoreCase);

            var tempDir = Path.Combine(Path.GetTempPath(), $"pdm_restore_{Guid.NewGuid():N}");
            RestoredFiles? files = null;
            var databaseRestored = false;
            try
            {
                var extractDir = Path.Combine(tempDir, "extracted");
                try
                {
                    Directory.CreateDirectory(tempDir);
                    var zipPath = Path.Combine(tempDir, "upload.zip");
                    await using (var stream = File.Create(zipPath))
                        await file.CopyToAsync(stream);
                    ZipFile.ExtractToDirectory(zipPath, extractDir);
                    File.Delete(zipPath);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    app.Logger.LogError(e, "Restore: unpacking the backup failed.");
                    return Results.Problem($"The backup could not be unpacked in the server's temporary folder: {e.Message} Nothing was changed.");
                }
                catch (InvalidDataException)
                {
                    return Results.BadRequest("The uploaded file is not a valid ZIP archive.");
                }

                var dumpPath = Path.Combine(extractDir, "database.dump");
                if (!File.Exists(dumpPath))
                {
                    return Results.BadRequest(
                        "The ZIP has no database.dump — it is not an EasyPDM backup.");
                }

                // The files first, next to the ones in the storage (RestoredFiles): without room for
                // them nothing else is begun.
                var rootEntryPath = Path.Combine(extractDir, StorageRootEntry);
                var oldRoot = File.Exists(rootEntryPath) ? (await File.ReadAllTextAsync(rootEntryPath)).Trim() : null;
                var storageBackupDir = Path.Combine(extractDir, "storage");
                try
                {
                    files = await RestoredFiles.StageAsync(connectionString, storage, storageBackupDir, string.IsNullOrEmpty(oldRoot) ? null : oldRoot);
                    // A share that went away while they were copied took none of them.
                    await storage.EnsureAvailableAsync();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    app.Logger.LogError(e, "Restore: copying the backup's files to the storage failed.");
                    return Results.Problem($"The files of the backup could not be copied to the file storage: {e.Message} Nothing was changed.");
                }

                var csb = new NpgsqlConnectionStringBuilder(connectionString);
                ProcessStartInfo PgRestore(bool allOrNothing)
                {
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
                    // Rola i hasło z connection stringa, jak przy pg_dump. Wcześniej było tu na sztywno
                    // "postgres" bez hasła, z czasów gdy schemat zakładała ta rola; od 0.6 ładuje go rola
                    // aplikacji (pdm_user w Dockerze i na Windows, easypdm w instalacji natywnej) i to
                    // ona jest właścicielem tabel. Roli "postgres" bez hasła w tych wdrożeniach nie ma,
                    // więc przywracanie kończyło się błędem logowania.
                    psi.ArgumentList.Add("-U");
                    psi.ArgumentList.Add(csb.Username ?? "");
                    psi.ArgumentList.Add("-d");
                    psi.ArgumentList.Add(csb.Database ?? "");
                    psi.ArgumentList.Add("--clean");
                    psi.ArgumentList.Add("--if-exists");
                    // Kopia z innego wdrożenia ma innego właściciela i inne GRANT-y (np. pdm_user
                    // zamiast easypdm). Obiekty mają należeć do roli, która przywraca, a uprawnienia
                    // właściciel ma z urzędu — bez tych opcji każdy cudzy ALTER OWNER/GRANT to błąd.
                    psi.ArgumentList.Add("--no-owner");
                    psi.ArgumentList.Add("--no-privileges");
                    if (allOrNothing)
                        psi.ArgumentList.Add("--single-transaction");
                    psi.ArgumentList.Add(dumpPath);
                    psi.Environment["PGPASSWORD"] = csb.Password ?? "";
                    return psi;
                }

                async Task<(int ExitCode, string Errors)> RunAsync(bool allOrNothing)
                {
                    using var process = Process.Start(PgRestore(allOrNothing))
                        ?? throw new InvalidOperationException("Could not start pg_restore.");
                    var errors = await process.StandardError.ReadToEndAsync();
                    await process.WaitForExitAsync();
                    return (process.ExitCode, errors);
                }

                // In one transaction, so that a restore cut short leaves the database as it was. A
                // single error undoes all of it, and some are harmless, so then once more without.
                var (exitCode, stderr) = await RunAsync(allOrNothing: true);
                if (exitCode != 0)
                    (exitCode, stderr) = await RunAsync(allOrNothing: false);

                // Bez jednej transakcji pojedyncze, nieszkodliwe błędy (np. brak uprawnień do rozszerzenia, które i tak już
                // istnieje) mogą dać niezerowy ExitCode mimo poprawnie odtworzonych danych,
                // więc sam kod wyjścia nie jest wiarygodnym sygnałem sukcesu/porażki. Zamiast
                // tego sprawdzamy, czy baza faktycznie ma podstawową, oczekiwaną strukturę
                // (tabelę users) — dopiero jeśli to się uda, ruszamy (i potencjalnie kasujemy)
                // magazyn plików. Jeśli restore naprawdę zawiódł, ten sanity-check to wykryje
                // i magazyn zostaje nietknięty.
                NpgsqlConnection.ClearAllPools();
                storage.Forget();

                bool databaseLooksRestored;
                try
                {
                    await using var checkConn = new NpgsqlConnection(connectionString);
                    await checkConn.OpenAsync();
                    await using var checkCmd = new NpgsqlCommand("SELECT COUNT(*) FROM users;", checkConn);
                    await checkCmd.ExecuteScalarAsync();
                    databaseLooksRestored = true;
                }
                catch (NpgsqlException)
                {
                    databaseLooksRestored = false;
                }

                if (!databaseLooksRestored)
                {
                    return Results.Problem(
                        $"pg_restore most likely failed (exit code {exitCode}) — " +
                        $"the database does not have the expected structure after the restore. File storage was NOT touched.\n{stderr}");
                }

                // pg_restore zgłosił błędy, ale baza ma podstawową strukturę. Może to być nieszkodliwe
                // ostrzeżenie albo prawdziwy częściowy błąd — tego nie da się rozstrzygnąć z kodu
                // wyjścia. Bez wyraźnej zgody pliki NIE są podmieniane, żeby baza i magazyn nie
                // pochodziły z różnych chwil; administrator widzi błędy i może przywrócić jeszcze
                // raz z zaznaczonym "podmień pliki mimo błędów". Migracje i tak się wykonują, bo baza
                // jest już zmieniona.
                if (exitCode != 0 && !replaceFilesDespiteErrors)
                {
                    try
                    {
                        await MigrationRunner.ApplyPendingMigrationsAsync(connectionString, app.Logger);
                    }
                    catch (Exception ex)
                    {
                        app.Logger.LogError(ex, "Restore: migrations after a restore with errors failed.");
                    }
                    return Results.Ok(new
                    {
                        success = false,
                        warnings = stderr,
                        filesRestored = 0,
                        filesReplaced = false,
                        pathsRewritten = 0,
                        filesMissing = 0,
                        filesKept = 0,
                        filesKeptIntact = 0,
                        filesDamaged = 0,
                        damagedFiles = Array.Empty<string>(),
                    });
                }

                // The files of the backup go over the ones here. Nothing is deleted yet: a file the
                // backup lacks may still be needed (below).
                databaseRestored = true;

                // Kopia mogła powstać w starszej wersji programu. Migracje wykonuje się przy starcie,
                // więc bez tego baza zostawała ze starym schematem aż do restartu i program sypał
                // błędami na brakujących kolumnach.
                try
                {
                    await MigrationRunner.ApplyPendingMigrationsAsync(connectionString, app.Logger);
                }
                catch (Exception ex)
                {
                    files.PutInPlace(storage.Path);
                    return Results.Problem(
                        "The database and files were restored, but updating the database to this program version " +
                        $"failed: {ex.Message}. See the program logs for details.");
                }

                // Ścieżki plików w bazie wskazują katalog magazynu z serwera, na którym zrobiono
                // kopię. Na tym serwerze magazyn może leżeć gdzie indziej — wtedy każdy plik dawał
                // 404. Po migracjach, bo dopiero wtedy istnieją wszystkie tabele ze ścieżkami.
                int pathsRewritten, filesMissing, filesKept, filesKeptIntact;
                List<string> damaged;
                await using (var pathConn = new NpgsqlConnection(connectionString))
                {
                    await pathConn.OpenAsync();
                    filesKeptIntact = await files.PutInPlaceAsync(pathConn, storage.Path);
                    (pathsRewritten, filesMissing) = await files.RelocateAsync(pathConn, storage.Path);

                    // What the restored database does not name is from after the backup and goes. A file
                    // it does name stays even when the backup lacks it: it was out of reach when the
                    // backup was made (a disk not mounted, a file held open), and this may be its only
                    // copy. Emptying the storage first used to delete it, and said nothing.
                    filesKept = DeleteFilesNobodyNames(storage.Path, files.Names(), await StoragePaths.AllAsync(pathConn));
                    damaged = await RestoredFiles.DamagedAsync(pathConn);
                    if (damaged.Count > 0)
                        app.Logger.LogWarning("Restore: the content of {Count} file(s) is not what the database recorded when they were saved: {Files}", damaged.Count, string.Join(", ", damaged));
                }

                databaseRestored = false; // finished: nothing is left to do later
                return Results.Ok(new { success = exitCode == 0, warnings = stderr, filesRestored = files.Count, filesReplaced = true, pathsRewritten, filesMissing, filesKept, filesKeptIntact, filesDamaged = damaged.Count, damagedFiles = damaged.Take(20) });
            }
            catch (Exception e) when (databaseRestored && e is IOException or UnauthorizedAccessException)
            {
                app.Logger.LogError(e, "Restore: the database is restored, putting the files in place failed.");
                return Results.Problem(
                    $"The database was restored, but not all files of the backup could be put in their places: {e.Message} " +
                    "They are kept in the file storage and are put in place when the program is started again, or within an hour. Until then some files may be missing.");
            }
            finally
            {
                // Kept when the database is restored and the files are not all in place yet.
                if (!databaseRestored)
                    files?.Delete();
                try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
            }
        });

        // GET /api/settings/item-number-prefixes — mapowanie rodzaj -> prefiks (Ustawienia ->
        // Nazewnictwo). Zwraca ZAWSZE wszystkie 4 kanoniczne wartości rodzaju (te same, które
        // PartPropertyForm/add-node-dialog pokazują do wyboru), z prefiksem null, jeśli dla
        // danego rodzaju nie ma jeszcze wiersza w item_number_prefixes — dzięki temu frontend
        // renderuje stałą listę 4 pól do edycji, nigdy nie musi nic dodawać/usuwać.
        app.MapGet("/api/settings/item-number-prefixes", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            const string sql = """
                SELECT k.rodzaj, p.prefix
                FROM unnest(@rodzaje) AS k(rodzaj)
                LEFT JOIN item_number_prefixes p ON p.rodzaj = k.rodzaj
                ORDER BY array_position(@rodzaje, k.rodzaj);
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("rodzaje", ItemNumberPrefixKinds);

            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new
                {
                    rodzaj = reader.GetString(0),
                    prefix = reader.IsDBNull(1) ? null : reader.GetString(1),
                });
            }
            return Results.Ok(result);
        });

        // PATCH /api/settings/item-number-prefixes/{rodzaj}   body: { "prefix": "Z" }
        // prefix null/pusty usuwa mapowanie (element tego rodzaju znów dostaje sam numer, bez
        // litery) — dotyczy WYŁĄCZNIE elementów utworzonych PO tej zmianie, zob. item_number_prefix
        // w ItemEndpoints.cs (zamrożone raz, przy tworzeniu elementu, nigdy nie przeliczane
        // wstecz).
        app.MapPatch("/api/settings/item-number-prefixes/{rodzaj}", async (string rodzaj, HttpContext ctx, ItemNumberPrefixRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            if (!ItemNumberPrefixKinds.Contains(rodzaj))
                return Results.BadRequest("Invalid kind.");

            var prefix = string.IsNullOrWhiteSpace(body.Prefix) ? null : body.Prefix.Trim();
            if (prefix is not null && prefix.Length > 4)
                return Results.BadRequest("A prefix can be at most 4 characters.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (prefix is null)
            {
                await using var deleteCmd = new NpgsqlCommand(
                    "DELETE FROM item_number_prefixes WHERE rodzaj = @rodzaj;", conn);
                deleteCmd.Parameters.AddWithValue("rodzaj", rodzaj);
                await deleteCmd.ExecuteNonQueryAsync();
            }
            else
            {
                await using var upsertCmd = new NpgsqlCommand(
                    """
                    INSERT INTO item_number_prefixes (rodzaj, prefix) VALUES (@rodzaj, @prefix)
                    ON CONFLICT (rodzaj) DO UPDATE SET prefix = EXCLUDED.prefix;
                    """, conn);
                upsertCmd.Parameters.AddWithValue("rodzaj", rodzaj);
                upsertCmd.Parameters.AddWithValue("prefix", prefix);
                await upsertCmd.ExecuteNonQueryAsync();
            }

            return Results.Ok(new { rodzaj, prefix });
        });

        // GET /api/settings/item-number-format — minimalna liczba cyfr numeru (0 = bez
        // dopełniania). Osobno od prefiksów, bo to JEDNA wartość dla całej bazy, a nie
        // mapowanie per rodzaj; razem składają się na to, co widać jako numer elementu
        // (zob. ItemNumbering).
        app.MapGet("/api/settings/item-number-format", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return Results.Ok(new
            {
                digits = await ItemNumbering.GetDigitsAsync(conn),
                withName = await ItemNumbering.GetWithNameAsync(conn),
            });
        });

        // PATCH /api/settings/item-number-format   body: { "digits": 4 }
        // W ODRÓŻNIENIU od prefiksu (zamrażanego przy tworzeniu elementu) ta zmiana działa
        // WSTECZ: dopełnienie liczone jest przy wyświetlaniu, więc elementy utworzone wcześniej
        // też zaczną się pokazywać jako 0001. Sam numer w bazie pozostaje liczbą.
        // Oba pola są OPCJONALNE i zapisywane niezależnie: w interfejsie to dwie osobne
        // sekcje, więc zapis jednej nie może nadpisywać drugiej wartością domyślną.
        app.MapPatch("/api/settings/item-number-format", async (HttpContext ctx, ItemNumberFormatRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            if (body.Digits is < 0 or > 10)
                return Results.BadRequest("The number of digits must be in the range 0-10.");
            if (body.Digits is null && body.WithName is null)
                return Results.BadRequest("Give at least one of the fields: 'digits', 'withName'.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            // system_state bywa pusta aż do pierwszego zasiania przykładowego projektu --
            // upsert, żeby ustawienie dało się zapisać także na całkiem świeżej bazie.
            // COALESCE(@x, kolumna) zostawia nietkniętą wartość, której żądanie nie podało.
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO system_state (id, item_number_digits, item_number_with_name)
                VALUES (true, COALESCE(@digits, 0), COALESCE(@withName, true))
                ON CONFLICT (id) DO UPDATE SET
                    item_number_digits = COALESCE(@digits, system_state.item_number_digits),
                    item_number_with_name = COALESCE(@withName, system_state.item_number_with_name);
                """, conn);
            cmd.Parameters.AddWithValue("digits", (object?)body.Digits ?? DBNull.Value);
            cmd.Parameters.AddWithValue("withName", (object?)body.WithName ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();

            return Results.Ok(new
            {
                digits = await ItemNumbering.GetDigitsAsync(conn),
                withName = await ItemNumbering.GetWithNameAsync(conn),
            });
        });

        // GET /api/settings/release-policy
        // Czy status "Wydany" może nadać tylko administrator. Czyta każdy zalogowany: zwykły
        // użytkownik potrzebuje tej informacji, żeby przycisk "Wydany" był u niego wyszarzony
        // z wyjaśnieniem, zamiast kończyć się błędem z serwera.
        app.MapGet("/api/settings/release-policy", async () =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return Results.Ok(new { adminOnly = await ReleasePolicy.GetAdminOnlyAsync(conn) });
        });

        // PATCH /api/settings/release-policy   body: { "adminOnly": true }
        // Zmienia tylko administrator. Elementy już wydane zostają wydane -- reguła dotyczy
        // wyłącznie kolejnych przejść na "Wydany" (PATCH /api/items/{id}/status).
        app.MapPatch("/api/settings/release-policy", async (HttpContext ctx, ReleasePolicyRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            // Upsert z tego samego powodu co przy formacie numeru: system_state bywa pusta.
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO system_state (id, release_admin_only) VALUES (true, @adminOnly)
                ON CONFLICT (id) DO UPDATE SET release_admin_only = @adminOnly;
                """, conn);
            cmd.Parameters.AddWithValue("adminOnly", body.AdminOnly);
            await cmd.ExecuteNonQueryAsync();
            return Results.Ok(new { adminOnly = await ReleasePolicy.GetAdminOnlyAsync(conn) });
        });

        // GET /api/settings/catalog-policy
        // Czy katalogi (Materiały, Obróbki, Producenci, Klienci) zmienia tylko administrator.
        // Czyta każdy zalogowany, żeby widoki katalogów mogły u zwykłego użytkownika schować
        // przyciski edycji i wyjaśnić dlaczego. Samej reguły pilnuje middleware w Program.cs.
        app.MapGet("/api/settings/catalog-policy", async () =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            return Results.Ok(new { adminOnly = await CatalogPolicy.GetAdminOnlyAsync(conn) });
        });

        // PATCH /api/settings/catalog-policy   body: { "adminOnly": true } — tylko administrator.
        app.MapPatch("/api/settings/catalog-policy", async (HttpContext ctx, ReleasePolicyRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO system_state (id, catalogs_admin_only) VALUES (true, @adminOnly)
                ON CONFLICT (id) DO UPDATE SET catalogs_admin_only = @adminOnly;
                """, conn);
            cmd.Parameters.AddWithValue("adminOnly", body.AdminOnly);
            await cmd.ExecuteNonQueryAsync();
            return Results.Ok(new { adminOnly = await CatalogPolicy.GetAdminOnlyAsync(conn) });
        });

        // GET /api/settings/item-number-sequence
        // Podgląd stanu sekwencji numerów elementów -- jaki numer dostałby KOLEJNY nowo
        // utworzony element teraz (bez konsumowania go -- last_value/is_called to
        // standardowy, nie-mutujący sposób odczytu sekwencji w Postgresie) i jaki jest
        // najwyższy numer faktycznie przypisany dziś istniejącemu elementowi (kontekst do
        // podjęcia decyzji w POST .../reset niżej -- np. "mam elementy do #3, chcę cofnąć
        // numerację żeby kolejny znów był #4" dopiero po zobaczeniu, że nic wyżej nie istnieje).
        app.MapGet("/api/settings/item-number-sequence", async (HttpContext ctx) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            await using var seqCmd = new NpgsqlCommand(
                "SELECT last_value + CASE WHEN is_called THEN 1 ELSE 0 END FROM item_number_seq;", conn);
            var nextNumber = (long)(await seqCmd.ExecuteScalarAsync())!;

            // Razem z elementami w koszu -- ich numery są zajęte, dopóki kosz ich nie usunie.
            await using var maxCmd = new NpgsqlCommand("SELECT MAX(item_number) FROM items_all;", conn);
            var maxResult = await maxCmd.ExecuteScalarAsync();
            int? maxAssignedNumber = maxResult is null or DBNull ? null : (int)maxResult;

            return Results.Ok(new { nextNumber, maxAssignedNumber });
        });

        // POST /api/settings/item-number-sequence/reset   body: { "nextNumber": 4 }
        // Cofa sekwencję numerów elementów (item_number_seq) tak, żeby KOLEJNY nowo
        // utworzony element dostał dokładnie "nextNumber" -- WYŁĄCZNIE gdy żaden już
        // istniejący element nie ma numeru RÓWNEGO LUB WYŻSZEGO niż "nextNumber", inaczej
        // powstałaby kolizja (numer jest globalnie unikalny niezależnie od prefiksu --
        // wszystkie rodzaje dzielą JEDNĄ sekwencję). Elementy z numerem NIŻSZYM niż
        // "nextNumber" zostają nietknięte -- to pozwala odzyskać tylko "ogon" numeracji po
        // usuniętych elementach testowych (np. istnieją #1-#3, usunięto #4-#10 -> cofnięcie
        // do nextNumber=4 sprawia, że kolejny element znów dostanie #4), a nie tylko pełny
        // reset całej bazy do 1 (nextNumber=1 nadal działa -- to szczególny przypadek tej
        // samej reguły, wymagający braku JAKIEGOKOLWIEK numeru w bazie).
        app.MapPost("/api/settings/item-number-sequence/reset", async (HttpContext ctx, ResetItemNumberSequenceRequest body) =>
        {
            if (!AuthEndpoints.IsAdmin(ctx))
                return Forbidden();
            if (body.NextNumber < 1)
                return Results.BadRequest("The number must be a positive whole number.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            // items_all, nie widok items: element w koszu nadal ma swój numer i może wrócić, więc
            // cofnięcie numeracji pod niego dałoby po przywróceniu duplikat (migracja 089).
            // LOCK TABLE items w tej samej transakcji co sprawdzenie i cofnięcie sekwencji --
            // bez tego dwa oddzielne round-tripy (SELECT COUNT, potem ALTER SEQUENCE) miały
            // okno na wyścig: równoległe tworzenie nowego elementu (nextval() + INSERT INTO
            // items) mogło wpaść między nie i "zabrać" numer, który za chwilę zostałby i tak
            // przydzielony ponownie przez zresetowaną sekwencję -- duplikat item_number.
            // EXCLUSIVE blokuje wszelkie równoległe INSERT/UPDATE na items (wymaga co
            // najmniej ROW EXCLUSIVE), więc taki INSERT po prostu poczeka na zatwierdzenie
            // tej (krótkiej, tylko-admin) transakcji zamiast wchodzić w kolizję.
            await using var tx = await conn.BeginTransactionAsync();

            await using (var lockCmd = new NpgsqlCommand("LOCK TABLE items_all IN EXCLUSIVE MODE;", conn, tx))
                await lockCmd.ExecuteNonQueryAsync();

            await using (var countCmd = new NpgsqlCommand(
                "SELECT COUNT(*) FROM items_all WHERE item_number >= @nextNumber;", conn, tx))
            {
                countCmd.Parameters.AddWithValue("nextNumber", body.NextNumber);
                var count = (long)(await countCmd.ExecuteScalarAsync())!;
                if (count > 0)
                {
                    await tx.RollbackAsync();
                    return Results.BadRequest(
                        $"Numbering cannot be rewound to {body.NextNumber} -- the database already has an item numbered " +
                        $"{body.NextNumber} or higher. Delete it (or choose a lower number) and try again.");
                }
            }

            await using (var resetCmd = new NpgsqlCommand(
                $"ALTER SEQUENCE item_number_seq RESTART WITH {body.NextNumber};", conn, tx))
                await resetCmd.ExecuteNonQueryAsync();

            await tx.CommitAsync();

            return Results.Ok();
        });
    }

    // Pierwsze 4 to rodzaje Części (properties.rodzaj) — te same wartości co w
    // upload.py (FreeCAD) i PartPropertyForm/add-node-dialog w aplikacji webowej.
    // "Zlozenie" to sztuczny, dodatkowy klucz (NIE wartość properties.rodzaj): prefiks
    // złożenia WYKONYWANEGO, historycznie wspólny dla wszystkich złożeń. Złożenie ma dziś
    // własne trzy rodzaje (Wykonywane/Zakupowe/Klienta), ale tylko wykonywane numeruje się
    // osobno — zakupowe i klienta dzielą prefiks z odpowiednim rodzajem Części, więc nie
    // potrzebują tu własnych wpisów. Mapowanie: ItemEndpoints.AssemblyPrefixKind.
    private static readonly string[] ItemNumberPrefixKinds =
        ["Wykonywana", "Zakupowa", "Normalia", "Klienta", "Zlozenie"];

    // Wspólna logika pg_dump + spakowanie magazynu plików w ZIP — używana zarówno przez
    // GET /api/settings/backup (pobranie ręczne, zwraca do przeglądarki), jak i przez
    // ScheduledBackupService (kopia automatyczna wg harmonogramu, zapisywana na dysku).
    // Zapisuje kopię (pg_dump + magazyn plików) jako ZIP pod zipPath. Do pliku, nie do pamięci:
    // magazyn plików potrafi ważyć gigabajty.
    // Returns the files the database names that were not in the storage, and those whose content is
    // not what was recorded when they were saved. Neither stops the backup -- a file lost long ago
    // must not stop every backup since. It lists them in MissingFilesEntry and DamagedFilesEntry,
    // and whoever asked for it says so.
    //
    // The dump and the list of files it names are of one moment (a shared snapshot), and no file
    // is deleted until all are copied (StoredFiles), so what the dump names is in the ZIP.
    internal static Task<BackupGaps> CreateBackupZipAsync(string connectionString, StorageSettings storage, string zipPath) =>
        StoredFiles.DuringBackupAsync(connectionString, () => WriteBackupZipAsync(connectionString, storage, zipPath));

    //
    // With the whole storage out of reach there is no backup at all. One without any files would
    // look like the others, and push out the last complete one when old backups are removed.
    private const string StorageGone = "The file storage is not available — the server does not see its files (a network disk may be disconnected). No backup was made.";

    private static async Task<BackupGaps> WriteBackupZipAsync(string connectionString, StorageSettings storage, string zipPath)
    {
        if (!await storage.IsAvailableAsync())
            throw new BackupFailedException(StorageGone);

        var tempDir = Path.Combine(Path.GetTempPath(), $"pdm_backup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dumpPath = Path.Combine(tempDir, "database.dump");
            var csb = new NpgsqlConnectionStringBuilder(connectionString);

            // pg_dump sees the database as this transaction does, for as long as it is open.
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
            string snapshot;
            await using (var cmd = new NpgsqlCommand("SELECT pg_export_snapshot();", conn, tx))
                snapshot = (string)(await cmd.ExecuteScalarAsync())!;
            var recorded = await RecordedFile.AllAsync(conn);

            var psi = new ProcessStartInfo
            {
                FileName = "pg_dump",
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("-h");
            psi.ArgumentList.Add(csb.Host ?? "localhost");
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add((csb.Port == 0 ? 5432 : csb.Port).ToString());
            psi.ArgumentList.Add("-U");
            psi.ArgumentList.Add(csb.Username ?? "");
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(csb.Database ?? "");
            psi.ArgumentList.Add("-F");
            psi.ArgumentList.Add("c");
            // --no-owner: kto odtworzy bazę (patrz pg_restore niżej) i tak będzie
            // właścicielem nowo tworzonych tabel. GRANT-y (np. dla pdm_user) NIE są tu
            // pomijane — to nie są uprawnienia domyślne, więc bez nich po restore appka
            // straciłaby dostęp do własnych tabel.
            psi.ArgumentList.Add($"--snapshot={snapshot}");
            psi.ArgumentList.Add("--no-owner");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add(dumpPath);
            psi.Environment["PGPASSWORD"] = csb.Password ?? "";

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Could not start pg_dump.");
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                throw new BackupFailedException($"pg_dump failed: {stderr}");
            await tx.CommitAsync();

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                // The files in the ZIP, with the SHA-256 and size of what went into it.
                var taken = new Dictionary<string, (string Hash, long Size)>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                zip.CreateEntryFromFile(dumpPath, "database.dump");
                // Katalog magazynu w chwili kopii — ścieżki plików w bazie są bezwzględne, więc
                // przywrócenie na serwerze z innym katalogiem magazynu musi wiedzieć, jaki
                // początek ścieżki podmienić (zob. StoragePaths.Relocate).
                var rootEntry = zip.CreateEntry(StorageRootEntry);
                await using (var writer = new StreamWriter(rootEntry.Open()))
                    await writer.WriteAsync(storage.Path);
                if (Directory.Exists(storage.Path))
                {
                    foreach (var file in Directory.EnumerateFiles(storage.Path, "*", SearchOption.AllDirectories))
                    {
                        if (StoredFiles.IsInternal(storage.Path, file))
                            continue;
                        var relative = Path.GetRelativePath(storage.Path, file).Replace('\\', '/');
                        // One that cannot be read (taken away by hand, held open by a CAD program on
                        // a shared disk) is left out; if the database names it, it is listed below.
                        try { taken[Path.GetFullPath(file)] = await AddAsync(zip, file, $"storage/{relative}"); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    }
                }

                // The storage may have gone away while it was being copied.
                if (!await storage.IsAvailableAsync())
                    throw new BackupFailedException(StorageGone);

                bool Differs(RecordedFile f) => taken.TryGetValue(Path.GetFullPath(f.Path), out var was) && !f.Is(was.Hash, was.Size);
                var damaged = recorded.Where(Differs).ToList();
                // The drawing stamp rewrites a PDF in place. One stamped since the dump is newer than
                // recorded there, and right by what the database says now.
                if (damaged.Count > 0)
                {
                    var differing = damaged.Select(f => f.Path).ToHashSet();
                    var now = (await RecordedFile.AllAsync(conn)).Where(f => differing.Contains(f.Path) && !Differs(f)).Select(f => f.Path).ToHashSet();
                    damaged.RemoveAll(f => now.Contains(f.Path));
                }
                var gaps = new BackupGaps(
                    [.. recorded.Select(f => f.Path).Where(path => !taken.ContainsKey(Path.GetFullPath(path)))],
                    [.. damaged.Select(f => f.Path)]);
                await ListAsync(zip, MissingFilesEntry, "Files the database names that were not in the storage when this backup was made:", gaps.Missing);
                await ListAsync(zip, DamagedFilesEntry, "Files whose content was not what the database recorded when they were saved. They are in this backup as they were found:", gaps.Damaged);
                return gaps;
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task<(string Hash, long Size)> AddAsync(ZipArchive zip, string file, string name)
    {
        await using var source = File.OpenRead(file);
        var entry = zip.CreateEntry(name);
        var modified = File.GetLastWriteTime(file);
        entry.LastWriteTime = modified.Year is >= 1980 and <= 2107 ? modified : new DateTime(1980, 1, 1);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var target = entry.Open();
        var buffer = new byte[81920];
        long size = 0;
        for (int read; (read = await source.ReadAsync(buffer)) > 0; size += read)
        {
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read));
        }
        return (Convert.ToHexString(hash.GetHashAndReset()), size);
    }

    private static async Task ListAsync(ZipArchive zip, string entry, string heading, List<string> paths)
    {
        if (paths.Count == 0)
            return;
        await using var list = new StreamWriter(zip.CreateEntry(entry).Open());
        await list.WriteAsync(heading + "\n" + string.Join("\n", paths) + "\n");
    }

    internal static async Task<BackupSchedule> GetBackupScheduleAsync(NpgsqlConnection conn)
    {
        const string sql = """
            SELECT enabled, frequency, day_of_week, day_of_month, hour, minute, last_run_at, retention_count
            FROM backup_schedule WHERE id = true;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        return new BackupSchedule(
            Enabled: reader.GetBoolean(0),
            Frequency: reader.GetString(1),
            DayOfWeek: reader.IsDBNull(2) ? null : reader.GetInt32(2),
            DayOfMonth: reader.IsDBNull(3) ? null : reader.GetInt32(3),
            Hour: reader.GetInt32(4),
            Minute: reader.GetInt32(5),
            LastRunAt: reader.IsDBNull(6) ? null : reader.GetDateTime(6),
            RetentionCount: reader.GetInt32(7));
    }

    // Deletes from `root` every file that is neither in the backup nor named by the database, and
    // the directories left empty. Returns how many were kept for the database alone.
    private static int DeleteFilesNobodyNames(string root, HashSet<string> inBackup, IEnumerable<string> named)
    {
        var names = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var wanted = named.Select(Path.GetFullPath).ToHashSet(names);
        var kept = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList())
        {
            if (StoredFiles.IsInternal(root, file) || inBackup.Contains(Path.GetRelativePath(root, file)))
                continue;
            if (wanted.Contains(Path.GetFullPath(file)))
                kept++;
            else
                File.Delete(file);
        }
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList())
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        return kept;
    }

    private static int CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        var count = 0;
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, file);
            var destPath = Path.Combine(destDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            File.Copy(file, destPath, overwrite: true);
            count++;
        }
        return count;
    }

    private static async Task PersistStorageRootAsync(string appSettingsPath, string newPath)
    {
        // Plik może jeszcze nie istnieć (typowe dla appsettings.Local.json na "czystej"
        // instalacji — zob. komentarz przy wywołaniu w Program.cs, dlaczego to musi być
        // WŁAŚNIE ten plik) — zaczynamy wtedy od pustego obiektu zamiast rzucać wyjątkiem.
        var json = File.Exists(appSettingsPath) ? await File.ReadAllTextAsync(appSettingsPath) : "{}";
        var node = JsonNode.Parse(json) ?? throw new InvalidOperationException("Niepoprawny appsettings.json.");
        node["StorageRoot"] = newPath;
        await File.WriteAllTextAsync(appSettingsPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private const string StorageRootEntry = "storage-root.txt";
    internal const string MissingFilesEntry = "missing-files.txt";
    // Those that are in the ZIP but are not what was saved.
    internal const string DamagedFilesEntry = "damaged-files.txt";

    private static IResult Forbidden() => Results.Text("Administrator rights required.", statusCode: StatusCodes.Status403Forbidden);
}

// Rzucany, gdy samo pg_dump zawiedzie (odróżniony od zwykłych wyjątków I/O, żeby
// GET /api/settings/backup mógł zwrócić Results.Problem zamiast 500 z nieczytelnym stosem).
class BackupFailedException(string message) : Exception(message);

record MoveStorageRequest(string NewPath, bool MigrateExisting);

// Processes i Company są na końcu i mają wartość domyślną: starszy klient, który tych pól nie
// wysyła, nie czyści katalogu obróbek ani danych firmy.
record ClearDatabaseRequest(bool Projects, bool Materials, bool Manufacturers, bool Clients, bool Processes = false, bool Company = false);

record BackupSchedule(
    bool Enabled, string Frequency, int? DayOfWeek, int? DayOfMonth, int Hour, int Minute, DateTime? LastRunAt,
    int RetentionCount);

record BackupScheduleRequest(
    bool Enabled, string Frequency, int? DayOfWeek, int? DayOfMonth, int Hour, int Minute, int RetentionCount);

record ItemNumberPrefixRequest(string? Prefix);
record ItemNumberFormatRequest(int? Digits, bool? WithName);
record ReleasePolicyRequest(bool AdminOnly);
record ResetItemNumberSequenceRequest(int NextNumber);

// What a backup had to be made without, or with in a state it should not be in.
sealed record BackupGaps(List<string> Missing, List<string> Damaged)
{
    public void Log(ILogger logger, string what)
    {
        if (Missing.Count > 0)
            logger.LogWarning("{What}: {Count} file(s) named by the database are not in the storage; they are listed in {Entry} in the backup.",
                what, Missing.Count, SettingsEndpoints.MissingFilesEntry);
        if (Damaged.Count > 0)
            logger.LogWarning("{What}: the content of {Count} file(s) is not what was recorded when they were saved; they are listed in {Entry} in the backup.",
                what, Damaged.Count, SettingsEndpoints.DamagedFilesEntry);
    }
}
