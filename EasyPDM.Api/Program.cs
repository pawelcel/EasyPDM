using Microsoft.AspNetCore.Http.Features;
using Npgsql;

// Started by the server itself to stamp one PDF (StampProcess.cs).
if (StampProcess.IsAsked(args))
    return StampProcess.Run();

var builder = WebApplication.CreateBuilder(args);
// Lokalne, prawdziwe dane dostępowe (hasło do bazy itd.) trzymane POZA repozytorium —
// appsettings.json ma tylko placeholder, appsettings.Local.json (gitignored) go nadpisuje.
// Zob. appsettings.Local.json.example i "Jak uruchomić" w README.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
// Where the program keeps the settings it changes itself, if not in appsettings.Local.json. The Docker
// image puts it on the data volume: the folder of the program is replaced at every update.
if (builder.Configuration["SettingsFile"] is { Length: > 0 } settingsFile)
    builder.Configuration.AddJsonFile(Path.GetFullPath(settingsFile), optional: true, reloadOnChange: false);
// Bezpieczne na każdej platformie: aktywuje się TYLKO, gdy proces faktycznie działa pod
// Windows Service Control Manager (instalator Windows rejestruje go jako usługę) — na
// Linux/macOS/Dockerze/zwykłym "dotnet run" to zwykły no-op.
builder.Host.UseWindowsService();
// Kestrel domyślnie odcina żądania powyżej ~30 MB (MaxRequestBodySize) -- za mało dla
// realnych plików CAD (złożenia/eksporty STEP potrafią ważyć grubo ponad 100 MB,
// potwierdzone w praktyce: upload 133 MB kończył się 413 przy uploadzie z makra
// SolidWorks). Limit wyłączony całkowicie -- to zaufane, wewnętrzne narzędzie firmowe za
// logowaniem, nie publiczny serwis, więc nie ma sensu zgadywać arbitralnego górnego limitu,
// który i tak kiedyś okaże się za mały dla jakiegoś większego złożenia.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = null);
// ReadFormAsync() (used by the attachment-upload endpoint) has its OWN separate default
// limit (128 MB, MultipartBodyLengthLimit) independent of Kestrel's -- raising only the
// Kestrel one above would still 413 on anything bigger than 128 MB. Same reasoning as
// Kestrel's limit: no sane fixed cap for arbitrary CAD files, so it's removed too.
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = long.MaxValue);
// Behind a reverse proxy the address and https are the ones it reports: for the cookie's Secure flag
// and the address shown when a CAD program signs in. Believed only from this computer and from
// TrustedProxies (addresses or networks, separated by commas), since anybody can send the headers.
builder.Services.Configure<ForwardedHeadersOptions>(options => TrustedProxies.Configure(options, builder.Configuration["TrustedProxies"]));
var app = builder.Build();
app.UseForwardedHeaders();

string connectionString = app.Configuration["ConnectionString"]
    ?? throw new InvalidOperationException("ConnectionString is missing from appsettings.json");
connectionString = DatabaseConnections.Limited(connectionString);
// Dozwolone typy i limity przesyłanych plików (Ustawienia -> Magazyn plików, zob. UploadPolicy).
var uploadPolicy = new UploadPolicy(connectionString);

// Katalog, w którym API fizycznie trzyma wgrane pliki (ręczne dodawanie elementów).
// Ścieżka względna liczona jest od katalogu aplikacji, żeby działało niezależnie od tego,
// z jakiego katalogu roboczego uruchomisz `dotnet run`.
string storageRoot = app.Configuration["StorageRoot"] ?? "storage";
if (!Path.IsPathRooted(storageRoot))
    storageRoot = Path.Combine(AppContext.BaseDirectory, storageRoot);
var storage = new StorageSettings(storageRoot, connectionString);
// CELOWO appsettings.Local.json, NIE appsettings.json — "Zmień lokalizację" (Ustawienia ->
// Magazyn plików) zapisuje tu nowy StorageRoot na przyszłość (po restarcie). Local.json jest
// dodany do konfiguracji (linia 8 wyżej) PO WSZYSTKICH domyślnych źródłach ASP.NET Core
// (appsettings.json, appsettings.{Environment}.json, zmienne środowiskowe) — więc ma
// najwyższy priorytet WSZĘDZIE (Windows: appsettings.Production.json pisane raz przez
// instalator; Linux/Docker: zmienna środowiskowa StorageRoot z pliku usługi/obrazu). Zapis
// do samego appsettings.json byłby cicho nadpisywany przez którekolwiek z tamtych przy
// każdym kolejnym starcie aplikacji — zmiana lokalizacji "wracałaby" do starej ścieżki po
// restarcie usługi/kontenera, mimo że baza i pliki są już w nowym miejscu.
string appSettingsPath = app.Configuration["SettingsFile"] is { Length: > 0 } ownSettings
    ? Path.GetFullPath(ownSettings)
    : Path.Combine(builder.Environment.ContentRootPath, "appsettings.Local.json");

// Katalog na automatyczne kopie zapasowe (Ustawienia -> Magazyn plików -> Automatyczna kopia)
// — celowo NIEZALEŻNY od StorageRoot: gdyby leżał wewnątrz magazynu plików, każda kolejna
// automatyczna kopia pakowałaby też wszystkie poprzednie kopie (rosnąca w nieskończoność
// zawartość ZIP-a) i zniekształcałaby statystyki plików pokazywane w Ustawieniach.
string backupRoot = app.Configuration["BackupRoot"] ?? "backups";
if (!Path.IsPathRooted(backupRoot))
    backupRoot = Path.Combine(AppContext.BaseDirectory, backupRoot);

// Katalog na logi programu (Ustawienia -> Logi). Podpięty pod ILoggerFactory od razu na
// starcie, żeby przechwycić też komunikaty z samego rozruchu (np. EnsureDefaultAdminAsync
// poniżej, komunikaty Microsoft.Hosting.Lifetime).
string logRoot = app.Configuration["LogRoot"] ?? "logs";
if (!Path.IsPathRooted(logRoot))
    logRoot = Path.Combine(AppContext.BaseDirectory, logRoot);
app.Services.GetRequiredService<ILoggerFactory>().AddProvider(new FileLoggerProvider(logRoot));

// Stosuje wszystkie jeszcze nie zastosowane migracje (db/migrations/, wbudowane w plik
// wykonywalny) PRZED czymkolwiek innym, co dotyka bazy — dzięki temu aktualizacja programu
// (Docker/Linux/Windows) sprowadza się do podmiany plików i restartu.
await DatabaseRestore.RecoverAsync(connectionString, app.Logger);
await MigrationRunner.ApplyPendingMigrationsAsync(connectionString, app.Logger);

// Creates and marks the storage of a new installation (StorageSettings). An unavailable one does
// not stop the program: everything but the files works, and they do once the disk is back.
if (!await storage.IsAvailableAsync())
    app.Logger.LogWarning("The file storage {Path} is not available — is a network disk disconnected? No files are accepted until it is back.", storage.Path);

await EnsureDefaultAdminAsync(connectionString);
await EnsureSampleProjectAsync(connectionString, app.Logger);

// Nagłówki bezpieczeństwa dla każdej odpowiedzi: przeglądarka nie zgaduje typu treści (plik
// wgrany jako .pdf, a będący HTML-em, nie wykona się jako strona), strony nie da się osadzić w
// cudzej ramce (clickjacking), a adres z parametrami nie wycieka w nagłówku Referer do
// zewnętrznych linków. Własne ramki (podgląd PDF) dalej działają — SAMEORIGIN.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "SAMEORIGIN";
    headers["Referrer-Policy"] = "same-origin";
    await next();
});

// The storage or the database out of reach, wherever in a request that came up (StorageSettings,
// DatabaseUnavailable).
app.Use(async (context, next) =>
{
    if (DatabaseRestore.Running && context.Request.Path.StartsWithSegments("/api"))
    {
        await Results.Json(DatabaseRestore.RunningMessage, statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
        return;
    }
    try
    {
        await next();
    }
    catch (StorageUnavailableException ex) when (!context.Response.HasStarted)
    {
        app.Logger.LogError(ex.InnerException, "{Method} {Path}: {Message}", context.Request.Method, context.Request.Path, ex.Message);
        await Results.Json(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
    }
    catch (Exception ex) when (DatabaseUnavailable.Is(ex) && !context.Response.HasStarted)
    {
        app.Logger.LogError(ex, "{Method} {Path}: {Message}", context.Request.Method, context.Request.Path, DatabaseUnavailable.Message);
        await Results.Json(DatabaseUnavailable.Message, statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
    }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DiskFull && !context.Response.HasStarted)
    {
        app.Logger.LogError(ex, "{Method} {Path}: {Message}", context.Request.Method, context.Request.Path, DiskFull.DatabaseMessage);
        await Results.Json(DiskFull.DatabaseMessage, statusCode: StatusCodes.Status507InsufficientStorage).ExecuteAsync(context);
    }
    // Class 22: a value the database cannot take, wherever in the request it was -- a number out of
    // range, a zero character in a text. The request is wrong, not the server.
    catch (PostgresException ex) when (ex.SqlState.StartsWith("22", StringComparison.Ordinal) && !context.Response.HasStarted)
    {
        app.Logger.LogWarning("{Method} {Path}: {Message}", context.Request.Method, context.Request.Path, ex.MessageText);
        await Results.BadRequest("A value in the request is not valid: a number out of range or a character that cannot be stored.").ExecuteAsync(context);
    }
    // A file operation that failed for another reason stays an error of its own; with the storage
    // gone, that is the reason. A request that broke off is also an IOException, but not ours.
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && ex is not BadHttpRequestException
        && !context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        if (DiskFull.Is(ex))
        {
            app.Logger.LogError(ex, "{Method} {Path}: {Message}", context.Request.Method, context.Request.Path, DiskFull.Message);
            await Results.Json(DiskFull.Message, statusCode: StatusCodes.Status507InsufficientStorage).ExecuteAsync(context);
            return;
        }
        if (await storage.IsAvailableAsync())
            throw;
        var gone = new StorageUnavailableException();
        app.Logger.LogError(ex, "{Method} {Path}: {Message}", context.Request.Method, context.Request.Path, gone.Message);
        await Results.Json(gone.Message, statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
    }
});

// Limit rozmiaru całego ciała żądania (zob. UploadPolicy): największy limit z listy dozwolonych
// typów. Zadeklarowany Content-Length ponad limit jest odrzucany przed odczytem; ciało chunked
// zatrzymuje Kestrel po przekroczeniu limitu, a jego błąd zamieniamy na tę samą 413. Reguły czyta
// się przy każdym żądaniu (z pamięci), bo administrator zmienia je w ustawieniach bez restartu.
//
// Kestrel's own limit is off for the sake of CAD files, and those are all sent as forms. Anything
// else is read into memory whole, so it gets a limit always: a small one where no login is needed,
// or anybody who reaches the server could take all of its memory.
app.Use(async (context, next) =>
{
    var anonymous = AuthEndpoints.IsAnonymous(context.Request.Path);
    if (!context.Request.Path.StartsWithSegments("/api") || !anonymous && context.Request.HasFormContentType)
    {
        await next();
        return;
    }
    long limit = anonymous ? 64 * 1024 : 30_000_000;
    if (context.Request.ContentLength > limit)
    {
        await Results.Json("The request is too large.", statusCode: StatusCodes.Status413PayloadTooLarge).ExecuteAsync(context);
        return;
    }
    if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        size.MaxRequestBodySize = limit;
    await next();
});

app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/api") || UploadPolicy.IsExempt(context.Request.Path)
        || !context.Request.HasFormContentType || AuthEndpoints.IsAnonymous(context.Request.Path)
        || HttpMethods.IsGet(context.Request.Method) || uploadPolicy.MaxRequestBodyBytes is not long maxRequestBody)
    {
        await next();
        return;
    }

    if (context.Request.ContentLength > maxRequestBody)
    {
        await uploadPolicy.RequestTooLarge().ExecuteAsync(context);
        return;
    }

    var sizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (sizeFeature is { IsReadOnly: false })
        sizeFeature.MaxRequestBodySize = maxRequestBody;

    try
    {
        await next();
    }
    catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
    {
        await uploadPolicy.RequestTooLarge().ExecuteAsync(context);
    }
});

// Serwuje wwwroot/index.html pod adresem "/" oraz zbudowany frontend.
//
// index.html names the bundle (assets/index-<hash>.js), so it must be revalidated on every load:
// without a Cache-Control header browsers cache it heuristically, for a tenth of its age since
// Last-Modified -- after an update that served the previous release's page, and its old bundle,
// for hours (seen as /?item= links landing on the welcome screen after the server was updated).
// "no-cache" still lets the browser keep it and get a 304 through the ETag. The hashed files
// under /assets never change under the same name, so they may be kept for good.
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
        ctx.Context.Response.Headers.CacheControl = ctx.Context.Request.Path.StartsWithSegments("/assets")
            ? "public, max-age=31536000, immutable"
            : "no-cache",
});

// Każda ścieżka /api/* (poza logowaniem i mostem token->ciasteczko dla przeglądarki
// otwieranej przez makra CAD) wymaga poprawnej sesji — reszta endpointów nie musi tego
// sprawdzać samodzielnie. Zalogowany użytkownik trafia do HttpContext.Items pod kluczem
// "CurrentUser" (typu CurrentUser, zob. AuthEndpoints.cs), skąd mogą go odczytać
// poszczególne handlery (np. do sprawdzenia roli administratora).
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && !AuthEndpoints.IsAnonymous(context.Request.Path))
    {
        var user = await AuthEndpoints.GetCurrentUser(context, connectionString);
        if (user is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsync("Not logged in.");
            return;
        }

        context.Items["CurrentUser"] = user;

        // Katalogi tylko dla administratora (zob. CatalogPolicy) -- zapytanie o ustawienie idzie
        // wyłącznie przy zapisie do katalogu przez zwykłego użytkownika, nie przy każdym żądaniu.
        if (user.Role != "admin" && CatalogPolicy.IsCatalogWrite(context.Request))
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            if (await CatalogPolicy.GetAdminOnlyAsync(conn))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync("Only an administrator can change the catalogs.");
                return;
            }
        }
    }

    await next();
});

var createTicketStore = new CreateTicketStore();
var drawingTicketStore = new DrawingTicketStore();
var browserBridgeTicketStore = new BrowserBridgeTicketStore();
var transferProgressStore = new TransferProgressStore();

// Counts the file a CAD program is sending, for the bar in the transfer panel. After the login
// check, because the list of files is the user's.
app.Use(async (context, next) =>
{
    if (context.Items["CurrentUser"] is CurrentUser user && IncomingUpload.Concerns(context.Request))
    {
        var upload = new IncomingUpload(context.Request.ContentLength!.Value);
        using var receiving = transferProgressStore.Receive(user.Id, upload);
        if (receiving is not null)
            context.Request.Body = new CountingStream(context.Request.Body, upload);
        await next();
        return;
    }
    await next();
});

var cadRequestStore = new CadRequestStore();

app.MapAuthEndpoints(connectionString, browserBridgeTicketStore);
app.MapDeviceLoginEndpoints(connectionString);
app.MapUserEndpoints(connectionString);
app.MapProjectEndpoints(connectionString);
app.MapProjectContactEndpoints(connectionString);
app.MapProjectTeamEndpoints(connectionString);
app.MapMyWorkEndpoints(connectionString);
app.MapMilestoneEndpoints(connectionString);
app.MapProjectMilestoneEndpoints(connectionString);
app.MapProjectAccessEndpoints(connectionString);
app.MapItemEndpoints(connectionString, storage, createTicketStore, drawingTicketStore, uploadPolicy);
app.MapTagEndpoints(connectionString);
app.MapPropertyEndpoints(connectionString);
app.MapStructureEndpoints(connectionString);
app.MapBomEndpoints(connectionString);
app.MapImportEndpoints(connectionString);
app.MapDocumentationEndpoints(connectionString);
app.MapHistoryEndpoints(connectionString);
app.MapCatalogHistoryEndpoints(connectionString);
app.MapMaterialEndpoints(connectionString);
app.MapProcessEndpoints(connectionString);
app.MapProjectLanguageEndpoints(connectionString);
app.MapItemNameEndpoints(connectionString);
app.MapCompanyEndpoints(connectionString);
app.MapTitleBlockEndpoints(connectionString);
app.MapDocumentLabelEndpoints(connectionString);
app.MapMacroTokenEndpoints(connectionString);
app.MapManufacturerEndpoints(connectionString);
app.MapClientEndpoints(connectionString, storage, uploadPolicy);
app.MapSavedFilterEndpoints(connectionString);
app.MapAttachmentEndpoints(connectionString, storage, uploadPolicy);
app.MapCadVersionEndpoints(connectionString);
app.MapFileVersionEndpoints(connectionString, storage);
app.MapCandidateEndpoints(connectionString, storage, uploadPolicy);
app.MapDrawingEndpoints(connectionString);
app.MapClientVerificationEndpoints(connectionString, storage, uploadPolicy);
app.MapProblemEndpoints(connectionString, storage, uploadPolicy);
app.MapProjectAttachmentEndpoints(connectionString, storage, uploadPolicy);
app.MapConfigEndpoints(connectionString, storage);
app.MapSettingsEndpoints(connectionString, storage, appSettingsPath);
app.MapUploadRuleEndpoints(connectionString, uploadPolicy);
app.MapLogEndpoints(logRoot);
app.MapNotificationEndpoints(connectionString);
app.MapTransferProgressEndpoints(transferProgressStore, connectionString);
app.MapCadRequestEndpoints(cadRequestStore);
app.MapRecycleBinEndpoints(connectionString);

// Bez rejestracji w DI (patrz komentarz w ScheduledBackupService.cs) — uruchamiane ręcznie,
// z tokenem powiązanym z zamykaniem aplikacji, żeby pętla zatrzymała się razem z serwerem.
_ = StoredFiles.RunCleanUpAsync(connectionString, storage, app.Logger);
_ = new ScheduledBackupService(connectionString, storage, backupRoot, app.Logger)
    .RunAsync(app.Lifetime.ApplicationStopping);
_ = new DiskSpaceMonitorService(connectionString, storage, app.Logger)
    .RunAsync(app.Lifetime.ApplicationStopping);
_ = new RecycleBinPurgeService(connectionString, app.Logger)
    .RunAsync(app.Lifetime.ApplicationStopping);

app.Run();
return 0;

// Jeśli tabela users jest pusta (świeża instalacja), zakłada domyślne konto administratora.
// Hasło trzeba zahaszować kodem — dlatego to tutaj, nie w migracji SQL.
static async Task EnsureDefaultAdminAsync(string connectionString)
{
    await using var conn = new NpgsqlConnection(connectionString);
    await conn.OpenAsync();

    await using (var countCmd = new NpgsqlCommand("SELECT COUNT(*) FROM users;", conn))
    {
        var count = (long)(await countCmd.ExecuteScalarAsync())!;
        if (count > 0)
            return;
    }

    const string sql = """
        INSERT INTO users (username, display_name, password_hash, role)
        VALUES ('admin', 'Administrator', @hash, 'admin');
        """;
    await using var insertCmd = new NpgsqlCommand(sql, conn);
    insertCmd.Parameters.AddWithValue("hash", PasswordHasher.Hash("admin"));
    await insertCmd.ExecuteNonQueryAsync();

    Console.WriteLine(
        "Created the default administrator account — login: admin, password: admin. " +
        "Change the password right after the first login.");
}

// Jeśli tabela projects jest pusta (świeża instalacja — po EnsureDefaultAdminAsync wyżej
// admin na pewno już istnieje), zasiewa jeden przykładowy projekt (złożenie + dwie części
// w różnych statusach, tworzące prosty BOM) do zwiedzenia, plus powiadomienie do admina
// przypominające o wyczyszczeniu bazy przed prawdziwą pracą (Ustawienia -> Magazyn
// plików -> Danger zone). Wprost do bazy (bez przechodzenia przez HTTP endpointy), tym
// samym stylem co EnsureDefaultAdminAsync powyżej -- bez symulowania pełnej historii
// statusów, tylko końcowe stany kolumn (panel Historii i tak pokaże zdarzenie
// "utworzono" z created_at/created_by).
//
// "system_state.sample_project_seeded" to bramka, nie sam COUNT(*) FROM projects -- "Wyczyść
// bazę -> Projekty" (Danger zone) też zeruje tabelę projects, więc goły COUNT by ponownie
// zasiał przykładowy projekt po KAŻDYM restarcie procesu po takim czyszczeniu, mimo że admin
// świadomie chciał mieć pustą bazę. Flaga jest ustawiana raz i na zawsze (albo "zasiałem",
// albo "zastałem już prawdziwe dane") i Danger zone jej nie dotyka.
static async Task EnsureSampleProjectAsync(string connectionString, ILogger logger)
{
    await using var conn = new NpgsqlConnection(connectionString);
    await conn.OpenAsync();

    await using (var seededCmd = new NpgsqlCommand(
        "SELECT sample_project_seeded FROM system_state WHERE id = true;", conn))
    {
        if (await seededCmd.ExecuteScalarAsync() is true)
            return;
    }

    await using (var countCmd = new NpgsqlCommand("SELECT COUNT(*) FROM projects;", conn))
    {
        var count = (long)(await countCmd.ExecuteScalarAsync())!;
        if (count > 0)
        {
            // Instalacja aktualizowana z wersji sprzed tej funkcji (albo z innego powodu ma
            // już projekty) -- nie zasiewaj, ale zapamiętaj to rozstrzygnięcie, żeby kolejne
            // starty nie musiały już liczyć wierszy w projects za każdym razem.
            await SetSampleProjectSeededAsync(conn, null);
            return;
        }
    }

    Guid adminId;
    await using (var adminCmd = new NpgsqlCommand("SELECT id FROM users WHERE role = 'admin' ORDER BY username LIMIT 1;", conn))
    {
        var result = await adminCmd.ExecuteScalarAsync();
        if (result is null)
            return; // nie powinno się zdarzyć (EnsureDefaultAdminAsync już się wykonał), ale bez admina nie ma kogo zrobić właścicielem/odbiorcą
        adminId = (Guid)result;
    }

    await using var tx = await conn.BeginTransactionAsync();
    // Bramka "projects jest puste" wyżej czytana jest PRZED tą transakcją — dwa procesy
    // startujące niemal jednocześnie na tej samej, świeżo pustej bazie (np. chwilowe
    // nakładanie się dwóch instancji przy wdrożeniu z wieloma replikami) mogłyby oba
    // przejść tę bramkę i oba spróbować wstawić projekt o tej samej, unikalnej nazwie —
    // ten catch łapie taki wyścig zamiast wywalać cały start aplikacji nieobsłużonym
    // wyjątkiem (drugi proces po prostu rezygnuje, tak jakby zobaczył niepusty "projects").
    try
    {
        const string projectName = "Sample project";
        Guid projectId;
        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO projects (name, description, is_sample)
            VALUES (@name, @description, true)
            RETURNING id;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("name", projectName);
            cmd.Parameters.AddWithValue("description",
                "Demo project generated automatically on first startup. " +
                "Delete it before starting real work (Settings -> File storage -> Danger zone).");
            projectId = (Guid)(await cmd.ExecuteScalarAsync())!;
        }

        const string insertItemSql = """
            INSERT INTO items (
                id, project_id, item_type, file_name, properties, item_number, status,
                revision_number, root_position, owner_id, owner_locked, created_by, show_in_tree
            ) VALUES (
                @id, @projectId, @itemType, @fileName, @props::jsonb,
                nextval('item_number_seq'), @status, @revisionNumber, @rootPosition,
                @ownerId, @ownerLocked, @createdBy, @showInTree
            );
            """;

        var assemblyId = Guid.NewGuid();
        await using (var cmd = new NpgsqlCommand(insertItemSql, conn, tx))
        {
            cmd.Parameters.AddWithValue("id", assemblyId);
            cmd.Parameters.AddWithValue("projectId", projectId);
            cmd.Parameters.AddWithValue("itemType", "assembly");
            cmd.Parameters.AddWithValue("fileName", "Sample assembly");
            cmd.Parameters.AddWithValue("props", "{}");
            cmd.Parameters.AddWithValue("status", "w_pracy");
            cmd.Parameters.AddWithValue("revisionNumber", 1);
            cmd.Parameters.AddWithValue("rootPosition", 1);
            cmd.Parameters.AddWithValue("ownerId", adminId);
            cmd.Parameters.AddWithValue("ownerLocked", true);
            cmd.Parameters.AddWithValue("createdBy", adminId);
            cmd.Parameters.AddWithValue("showInTree", true);
            await cmd.ExecuteNonQueryAsync();
        }

        var boltId = Guid.NewGuid();
        await using (var cmd = new NpgsqlCommand(insertItemSql, conn, tx))
        {
            cmd.Parameters.AddWithValue("id", boltId);
            cmd.Parameters.AddWithValue("projectId", projectId);
            cmd.Parameters.AddWithValue("itemType", "part");
            cmd.Parameters.AddWithValue("fileName", "Bolt M6x20");
            cmd.Parameters.AddWithValue("props", """{"rodzaj":"Normalia"}""");
            cmd.Parameters.AddWithValue("status", "sprawdzany");
            cmd.Parameters.AddWithValue("revisionNumber", 1);
            cmd.Parameters.AddWithValue("rootPosition", 1);
            cmd.Parameters.AddWithValue("ownerId", adminId);
            cmd.Parameters.AddWithValue("ownerLocked", true);
            cmd.Parameters.AddWithValue("createdBy", adminId);
            cmd.Parameters.AddWithValue("showInTree", false);
            await cmd.ExecuteNonQueryAsync();
        }

        var bodyId = Guid.NewGuid();
        await using (var cmd = new NpgsqlCommand(insertItemSql, conn, tx))
        {
            cmd.Parameters.AddWithValue("id", bodyId);
            cmd.Parameters.AddWithValue("projectId", projectId);
            cmd.Parameters.AddWithValue("itemType", "part");
            cmd.Parameters.AddWithValue("fileName", "Housing");
            cmd.Parameters.AddWithValue("props", """{"rodzaj":"Wykonywana"}""");
            cmd.Parameters.AddWithValue("status", "wydany");
            cmd.Parameters.AddWithValue("revisionNumber", 2);
            cmd.Parameters.AddWithValue("rootPosition", 1);
            // "Wydany" element jest zawsze zwolniony -- zob. PATCH /api/items/{id}/status.
            cmd.Parameters.AddWithValue("ownerId", DBNull.Value);
            cmd.Parameters.AddWithValue("ownerLocked", false);
            cmd.Parameters.AddWithValue("createdBy", adminId);
            cmd.Parameters.AddWithValue("showInTree", false);
            await cmd.ExecuteNonQueryAsync();
        }

        const string insertRelationSql = """
            INSERT INTO item_relations (parent_id, child_id, quantity, position)
            VALUES (@parentId, @childId, @quantity, @position);
            """;
        await using (var cmd = new NpgsqlCommand(insertRelationSql, conn, tx))
        {
            cmd.Parameters.AddWithValue("parentId", assemblyId);
            cmd.Parameters.AddWithValue("childId", boltId);
            cmd.Parameters.AddWithValue("quantity", 4);
            cmd.Parameters.AddWithValue("position", 1);
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = new NpgsqlCommand(insertRelationSql, conn, tx))
        {
            cmd.Parameters.AddWithValue("parentId", assemblyId);
            cmd.Parameters.AddWithValue("childId", bodyId);
            cmd.Parameters.AddWithValue("quantity", 1);
            cmd.Parameters.AddWithValue("position", 2);
            await cmd.ExecuteNonQueryAsync();
        }

        int tagId;
        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO tags (name) VALUES ('demo') ON CONFLICT (name) DO UPDATE SET name = EXCLUDED.name RETURNING id;", conn, tx))
        {
            tagId = (int)(await cmd.ExecuteScalarAsync())!;
        }
        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO item_tags (item_id, tag_id) VALUES (@itemId, @tagId);", conn, tx))
        {
            cmd.Parameters.AddWithValue("itemId", assemblyId);
            cmd.Parameters.AddWithValue("tagId", tagId);
            await cmd.ExecuteNonQueryAsync();
        }

        await Notifications.NotifyAsync(conn, logger, adminId, "sample_project", new { projectName }, projectId: projectId, tx: tx);
        await SetSampleProjectSeededAsync(conn, tx);

        await tx.CommitAsync();

        // logger (nie Console.WriteLine) -- pod Windows Service (packaging/windows/EasyPDM.iss)
        // proces nie ma podłączonej konsoli, więc Console.WriteLine nigdzie by nie trafiło;
        // logger jest podpięty do FileLoggerProvider (Ustawienia -> Logi) niezależnie od trybu
        // uruchomienia.
        logger.LogInformation("Created a sample starter project — delete it before real work (Settings -> File storage -> Danger zone).");
    }
    catch (PostgresException ex) when (ex.SqlState == "23505")
    {
        // Inny proces wygrał wyścig i już wstawił projekt o tej nazwie — "tx" (nieukończone)
        // zostanie automatycznie wycofane przy dispose. Ten drugi proces sam ustawi flagę we
        // WŁASNEJ transakcji, ale ustawiamy ją też tutaj (poza już martwym "tx", stąd bez
        // parametru transakcji) na wszelki wypadek — no-op, jeśli już jest ustawiona.
        await SetSampleProjectSeededAsync(conn, null);
    }
}

static async Task SetSampleProjectSeededAsync(NpgsqlConnection conn, NpgsqlTransaction? tx)
{
    const string sql = """
        INSERT INTO system_state (id, sample_project_seeded) VALUES (true, true)
        ON CONFLICT (id) DO UPDATE SET sample_project_seeded = true;
        """;
    await using var cmd = new NpgsqlCommand(sql, conn, tx);
    await cmd.ExecuteNonQueryAsync();
}

// Odsłania niejawną klasę Program (top-level statements) jako publiczną — potrzebne, żeby
// EasyPDM.Api.Tests mogło użyć WebApplicationFactory<Program> z osobnego assembly.
public partial class Program;
