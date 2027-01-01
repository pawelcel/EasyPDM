using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

static class ItemEndpoints
{
    public static void MapItemEndpoints(this WebApplication app, string connectionString, StorageSettings storage, CreateTicketStore createTicketStore, DrawingTicketStore drawingTicketStore, UploadPolicy uploads)
    {
        // GET /api/create-tickets/{ticket} — odpytywane przez makro CAD po otwarciu
        // przeglądarki (zob. Ticket w POST /nodes poniżej): "pending" dopóki przeglądarka nie
        // dokończy tworzenia elementu, potem dane nowego elementu. Nieznany bilet (jeszcze nie
        // istnieje w store, bo POST /nodes go jeszcze nie wypełnił) traktowany tak samo jak
        // "pending" — z punktu widzenia odpytującego nie ma różnicy, upraszcza pętlę w makrze
        // do dwóch stanów zamiast trzech.
        app.MapGet("/api/create-tickets/{ticket:guid}", (Guid ticket) =>
        {
            if (!createTicketStore.TryGet(ticket, out var state))
                return Results.Accepted(value: new { status = "pending" });

            return Results.Ok(new
            {
                itemId = state.ItemId,
                itemNumber = state.ItemNumber,
                itemNumberPrefix = state.ItemNumberPrefix,
                itemNumberLabel = ItemNumbering.Label(state.ItemNumber, state.ItemNumberPrefix, state.ItemNumberDigits),
                // Pełna nazwa rekordu -- to JEJ makro używa jako nazwy pliku na dysku.
                recordName = ItemNumbering.RecordName(state.ItemNumber, state.ItemNumberPrefix,
                    state.ItemNumberDigits, state.ItemNumberWithName, state.Name),
                revisionInFileName = state.RevisionInFileName,
                name = state.Name,
                sanitizedName = FilenameSanitizing.Sanitize(state.Name),
                exportStep = state.ExportStep,
                exportPdf = state.ExportPdf,
                existing = state.Existing,
                // What the file is to be sent as: a drawing has no model, only its file and PDF.
                itemType = state.ItemType,
                // A download: the drawing sent for this part or assembly was asked for, not its model.
                drawingFile = state.DrawingFile,
            });
        });

        // POST /api/create-tickets/{ticket}/attach-existing   body: { itemId, exportStep? }
        // Druga (obok POST /nodes z Ticket) droga dopełnienia biletu — makro CAD otworzyło
        // przeglądarkę bez wiedzy, czy użytkownik zdecyduje się na nowy element, czy dogranie
        // do już istniejącego (zob. deep-link ?ticket=&name= w App.tsx); to jest ta druga
        // opcja, wybierana w banerze "oczekujące żądanie z makra" zamiast przez zwykłe
        // AddNodeDialog. Nie tworzy niczego — tylko każe makru dograć plik do WSKAZANEGO,
        // już istniejącego elementu (existing=true w odpowiedzi GET /create-tickets/{ticket}
        // każe makru odpalić lokalną ścieżkę push_to_existing_item zamiast tworzenia).
        app.MapPost("/api/create-tickets/{ticket:guid}/attach-existing", async (Guid ticket, AttachExistingTicketRequest body, HttpContext ctx) =>
        {
            var info = await GetItemTypeAndStatus(connectionString, body.ItemId);
            if (info is null)
                return Results.NotFound("The item does not exist.");
            if (!HasLifecycle(info.Value.ItemType))
                return Results.BadRequest("A file can only be added to a part, an assembly or a drawing.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            const string sql = "SELECT item_number, item_number_prefix, file_name, item_number_digits, item_number_with_name, revision_in_file_name FROM items WHERE id = @id;";
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", body.ItemId);
            await using var reader = await cmd.ExecuteReaderAsync();
            await reader.ReadAsync();
            var itemNumber = reader.IsDBNull(0) ? (int?)null : reader.GetInt32(0);
            var itemNumberPrefix = reader.IsDBNull(1) ? null : reader.GetString(1);
            var fileName = reader.GetString(2);
            var itemNumberDigits = reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3);
            var itemNumberWithName = reader.IsDBNull(4) ? (bool?)null : reader.GetBoolean(4);

            createTicketStore.Complete(ticket, body.ItemId, itemNumber, itemNumberPrefix, itemNumberDigits, itemNumberWithName, ItemNumbering.RevisionInFileName(reader), fileName, info.Value.ItemType, body.ExportStep, body.ExportPdf, existing: true, drawingFile: body.DrawingFile ?? false);
            return Results.Ok();
        });

        // GET /api/drawing-tickets/{ticket} — odpytywane przez makro SolidWorks po otwarciu
        // przeglądarki z listą kandydatów (zob. BuildBrowserDrawingUrl w EasyPDMUpload.bas —
        // makro nie potrafiło samo rozstrzygnąć, do którego elementu podpiąć wgrywany rysunek,
        // bo różne widoki wskazywały na różne elementy). Ten sam kształt odpowiedzi/ten sam
        // dwustanowy trik (nieznany bilet == "pending") co GET /create-tickets/{ticket} wyżej.
        app.MapGet("/api/drawing-tickets/{ticket:guid}", (Guid ticket) =>
        {
            if (!drawingTicketStore.TryGet(ticket, out var state))
                return Results.Accepted(value: new { status = "pending" });

            return Results.Ok(new { itemId = state.ItemId, exportPdf = state.ExportPdf });
        });

        // POST /api/drawing-tickets/{ticket}/resolve   body: { itemId, exportPdf }
        // Wołane z przeglądarki po wybraniu, do którego z kandydatów podpiąć rysunek (i czy
        // dodatkowo wyeksportować/wysłać PDF z samego rysunku) — jedyny sposób dopełnienia
        // tego rodzaju biletu, w odróżnieniu od create-ticketów nie ma tu ścieżki "nowy
        // element", bo rysunek zawsze dotyczy JUŻ ISTNIEJĄCEJ Części/Złożenia.
        app.MapPost("/api/drawing-tickets/{ticket:guid}/resolve", async (Guid ticket, ResolveDrawingTicketRequest body, HttpContext ctx) =>
        {
            var info = await GetItemTypeAndStatus(connectionString, body.ItemId);
            if (info is null)
                return Results.NotFound("The item does not exist.");
            if (info.Value.ItemType != "part" && info.Value.ItemType != "assembly")
                return Results.BadRequest("A drawing can only be attached to a part or an assembly.");

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            drawingTicketStore.Complete(ticket, body.ItemId, body.ExportPdf);
            return Results.Ok();
        });

        // POST /api/projects/{projectId}/items   multipart/form-data:
        //   file        — wymagany, sam plik
        //   properties  — opcjonalny, JSON np. {"material":"Stal S235"}
        //   parentId    — opcjonalny, guid — jeśli podany, plik od razu trafia jako podelement w drzewku
        app.MapPost("/api/projects/{projectId:guid}/items", async (Guid projectId, HttpRequest request, HttpContext ctx) =>
        {
            if (!request.HasFormContentType)
                return Results.BadRequest("Expected multipart/form-data.");

            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
                return Results.BadRequest("No file in the 'file' field.");
            if (uploads.Check(file) is { } refused)
                return refused;

            Guid? parentId = null;
            if (form.TryGetValue("parentId", out var parentIdValue) && !string.IsNullOrWhiteSpace(parentIdValue))
            {
                if (!Guid.TryParse(parentIdValue, out var parsedParentId))
                    return Results.BadRequest("Pole 'parentId' zawiera niepoprawny identyfikator.");
                parentId = parsedParentId;
            }

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            await using (var checkCmd = new NpgsqlCommand("SELECT 1 FROM projects WHERE id = @id;", conn))
            {
                checkCmd.Parameters.AddWithValue("id", projectId);
                if (await checkCmd.ExecuteScalarAsync() is null)
                    return Results.NotFound("The project does not exist.");
            }

            if (!await HasProjectAccessAsync(conn, ctx, projectId))
                return ProjectAccessForbidden();

            if (parentId is not null)
            {
                var parentInfo = await GetItemTypeAndStatus(conn, null, parentId.Value);
                if (parentInfo is null)
                    return Results.NotFound("The parent item does not exist.");
                if (!IsChildTypeAllowed(parentInfo.Value.ItemType, "file"))
                    return Results.BadRequest("Nothing can be added under this item in the structure.");
                // Rodzic zablokowany przez innego właściciela nie może dostać nowego dziecka —
                // ta sama reguła co dla dopięcia JUŻ ISTNIEJĄCEGO elementu (POST .../children).
                // W praktyce rodzicem "file" może tu być tylko folder (IsChildTypeAllowed), a
                // foldery nigdy nie mają owner_locked=true — sprawdzenie i tak dodane dla
                // spójności z resztą API, na wypadek gdyby ta reguła kiedyś się rozszerzyła.
                var uploadUser = (CurrentUser)ctx.Items["CurrentUser"]!;
                if (!CanEditOwnerLocked(uploadUser.Id, parentInfo.Value.OwnerId, parentInfo.Value.OwnerLocked))
                    return OwnerLockedForbidden();
            }

            string propertiesJson = "{}";
            if (form.TryGetValue("properties", out var propsValue) && !string.IsNullOrWhiteSpace(propsValue))
            {
                try
                {
                    using var doc = JsonDocument.Parse(propsValue!);
                    propertiesJson = doc.RootElement.GetRawText();
                }
                catch (JsonException)
                {
                    return Results.BadRequest("Pole 'properties' zawiera niepoprawny JSON.");
                }
            }

            var itemId = Guid.NewGuid();
            var extension = FilenameSanitizing.StoredExtension(file.FileName);
            var projectStorageDir = Path.Combine(storage.Path, projectId.ToString());
            var storedPath = Path.Combine(projectStorageDir, $"{itemId}{extension}");

            using var incoming = await IncomingFile.ReceiveAsync(storage, file);
            var hash = await incoming.HashAsync();
            await incoming.MoveToAsync(storedPath);

            // show_in_tree=false gdy element od razu powstaje jako podelement (parentId podany) —
            // inaczej pokazywałby się PODWÓJNIE: jako korzeń projektu ORAZ zagnieżdżony pod
            // rodzicem. Element bez rodzica dostaje domyślne true (widoczny jako korzeń).
            const string insertSql = """
                INSERT INTO items (id, project_id, item_type, file_path, file_name, file_type, file_hash, file_size, modified_at, properties, root_position, show_in_tree)
                VALUES (
                    @id, @projectId, 'file', @filePath, @fileName, @fileType, @hash, @size, now(), @props::jsonb,
                    COALESCE((SELECT MAX(root_position) FROM items WHERE project_id = @projectId), 0) + 1,
                    @showInTree
                );
                """;
            try
            {
                await using var insertCmd = new NpgsqlCommand(insertSql, conn);
                insertCmd.Parameters.AddWithValue("id", itemId);
                insertCmd.Parameters.AddWithValue("projectId", projectId);
                insertCmd.Parameters.AddWithValue("filePath", storedPath);
                insertCmd.Parameters.AddWithValue("fileName", FilenameSanitizing.Leaf(file.FileName));
                insertCmd.Parameters.AddWithValue("fileType", extension.TrimStart('.').ToLowerInvariant());
                insertCmd.Parameters.AddWithValue("hash", hash);
                insertCmd.Parameters.AddWithValue("size", file.Length);
                insertCmd.Parameters.AddWithValue("props", propertiesJson);
                insertCmd.Parameters.AddWithValue("showInTree", parentId is null);
                await insertCmd.ExecuteNonQueryAsync();

                if (parentId is not null)
                {
                    await using var relCmd = new NpgsqlCommand(
                        """
                        INSERT INTO item_relations (parent_id, child_id, quantity, position)
                        VALUES (
                            @parentId, @childId, 1,
                            COALESCE((SELECT MAX(position) FROM item_relations WHERE parent_id = @parentId), 0) + 1
                        );
                        """, conn);
                    relCmd.Parameters.AddWithValue("parentId", parentId.Value);
                    relCmd.Parameters.AddWithValue("childId", itemId);
                    await relCmd.ExecuteNonQueryAsync();
                }
            }
            catch (Exception e)
            {
                StoredFiles.Undo(storedPath, e); // nie zostawiamy sierocego pliku, jeśli zapis do bazy się nie uda
                throw;
            }

            return Results.Created($"/api/items/{itemId}", new { id = itemId });
        });

        // POST /api/projects/{projectId}/nodes   body: { "name": "...", "itemType": "folder"|"part"|"file"|"assembly"|"drawing", "properties": {...}, "parentId": "..." }
        // Tworzy Folder, Część, Złożenie albo Plik bez zawartości (bez uploadu) — Folder/Część/Złożenie
        // to kontenery bez własnego pliku; "file" utworzony tędy to plik "na razie bez zawartości"
        // (można ją dograć później przez POST /api/projects/{projectId}/items z parentId).
        // Część i Złożenie dostają automatycznie kolejny item_number (to pozycje BOM).
        // Współdzielona przez oba warianty niżej: tworzenie w konkretnym projekcie
        // (/api/projects/{projectId}/nodes) oraz tworzenie BEZ projektu (/api/nodes) --
        // ten drugi wariant to backend dla checkboxa "Dodaj do projektu" w AddNodeDialog:
        // element trafia do bazy (i, jeśli podano parentId, do BOM-u rodzica przez
        // item_relations) ale project_id zostaje NULL, więc jest widoczny wyłącznie przez
        // "Cała baza" -- dokładnie ten sam stan co element po "Usuń ze struktury" +
        // odpięciu od projektu (PATCH .../project z ProjectId=null). Żadnej dodatkowej
        // kontroli dostępu dla wariantu bez projektu: HasProjectAccessAsync(ctx, null)
        // i tak zwraca true (patrz jej własny komentarz) -- "Cała baza" jest świadomie
        // otwarta dla każdego zalogowanego użytkownika, więc tworzenie elementu, który od
        // razu ląduje w tym samym, uniwersalnie dostępnym stanie, nie otwiera niczego
        // nowego.
        async Task<IResult> CreateNodeAsync(Guid? projectId, CreateNodeRequest body, HttpContext ctx)
        {
            if (string.IsNullOrWhiteSpace(body.Name))
                return Results.BadRequest("A name is required.");
            if (body.ItemType is not ("folder" or "part" or "file" or "assembly" or "drawing"))
                return Results.BadRequest("Invalid item type — allowed: 'folder', 'part', 'file', 'assembly', 'drawing'.");
            if (body.Properties is { ValueKind: not System.Text.Json.JsonValueKind.Object })
                return Results.BadRequest("'properties' must be an object.");
            if (body.Properties.HasValue && ItemPropertyShapes.Validate(body.Properties.Value) is { } shapeError)
                return Results.BadRequest(shapeError);

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (projectId is not null)
            {
                await using var checkCmd = new NpgsqlCommand("SELECT 1 FROM projects WHERE id = @id;", conn);
                checkCmd.Parameters.AddWithValue("id", projectId.Value);
                if (await checkCmd.ExecuteScalarAsync() is null)
                    return Results.NotFound("The project does not exist.");
            }

            if (!await HasProjectAccessAsync(conn, ctx, projectId))
                return ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;

            if (body.ParentId is not null)
            {
                var parentInfo = await GetItemTypeAndStatus(conn, null, body.ParentId.Value);
                if (parentInfo is null)
                    return Results.NotFound("The parent item does not exist.");
                if (!IsChildTypeAllowed(parentInfo.Value.ItemType, body.ItemType))
                    return Results.BadRequest("Nothing can be added under this item in the structure.");
                // Dostęp do projektu RODZICA, nie tylko docelowego. Wcześniej sprawdzany był tylko
                // projekt nowego elementu, więc POST /api/nodes (element bez projektu, który
                // przechodzi to sprawdzenie zawsze) z parentId dopisywał pozycję do BOM-u złożenia w
                // projekcie, do którego użytkownik nie ma dostępu. Ta sama reguła co przy dopięciu
                // istniejącego elementu (POST .../children sprawdza oba projekty).
                if (!await HasProjectAccessAsync(conn, ctx, parentInfo.Value.ProjectId))
                    return ProjectAccessForbidden();
                // Rodzic zablokowany przez innego właściciela nie może dostać nowego dziecka —
                // ta sama reguła co dla dopięcia JUŻ ISTNIEJĄCEGO elementu (POST .../children,
                // StructureEndpoints.cs). Bez tego dowolny użytkownik z dostępem do projektu
                // mógł dopisać nową pozycję BOM-u pod zablokowanym złożeniem, mimo że każda
                // INNA zmiana tego złożenia (nazwa, właściwości, dopięcie istniejącego dziecka)
                // była poprawnie blokowana.
                if (!CanEditOwnerLocked(user.Id, parentInfo.Value.OwnerId, parentInfo.Value.OwnerLocked))
                    return OwnerLockedForbidden();
                if (IsLocked(parentInfo.Value.ItemType, parentInfo.Value.Status))
                    return StructureEndpoints.StructureLocked();
            }

            var itemId = Guid.NewGuid();
            var propertiesJson = body.Properties.HasValue ? body.Properties.Value.GetRawText() : "{}";
            // "rodzaj" decyduje o prefiksie numeru — zob. item_number_prefixes (Ustawienia ->
            // Nazewnictwo). Zamrożony TERAZ, w momencie tworzenia; późniejsza zmiana rodzaju
            // elementu albo mapowania w Ustawieniach nic tu już nie zmienia.
            string? propertyRodzaj = body.Properties.HasValue
                && body.Properties.Value.TryGetProperty("rodzaj", out var rodzajEl)
                && rodzajEl.ValueKind == JsonValueKind.String
                ? rodzajEl.GetString()
                : null;
            string? rodzaj = body.ItemType switch
            {
                "assembly" => AssemblyPrefixKind(propertyRodzaj),
                "drawing" => DrawingPrefixKind,
                _ => propertyRodzaj,
            };

            // show_in_tree=false gdy element od razu powstaje jako podelement (parentId podany) —
            // inaczej pokazywałby się PODWÓJNIE: jako korzeń projektu ORAZ zagnieżdżony pod
            // rodzicem. Element bez rodzica dostaje domyślne true (widoczny jako korzeń).
            const string insertSql = $"""
                INSERT INTO items (id, project_id, item_type, file_name, properties, item_number, item_number_prefix, item_number_digits, item_number_with_name, revision_in_file_name, status, revision_number, modified_at, root_position, owner_id, owner_locked, created_by, show_in_tree)
                VALUES (
                    @id, @projectId, @itemType, @name, @props::jsonb,
                    CASE WHEN @itemType IN ('part', 'assembly', 'drawing')
                         THEN next_item_number((SELECT prefix FROM item_number_prefixes WHERE rodzaj = @rodzaj), {ItemNumbering.NewDigitsSql})
                         ELSE NULL END,
                    CASE WHEN @itemType IN ('part', 'assembly', 'drawing')
                         THEN (SELECT prefix FROM item_number_prefixes WHERE rodzaj = @rodzaj)
                         ELSE NULL END,
                    -- Zamrażane razem z prefiksem i z tego samego powodu: makro zapisze plik
                    -- pod tą nazwą, a plik na dysku nie przeliczy się po zmianie ustawień.
                    CASE WHEN @itemType IN ('part', 'assembly', 'drawing')
                         THEN {ItemNumbering.NewDigitsSql}
                         ELSE NULL END,
                    CASE WHEN @itemType IN ('part', 'assembly', 'drawing')
                         THEN (SELECT item_number_with_name FROM system_state WHERE id)
                         ELSE NULL END,
                    -- The files of a drawing are added under their own names, which need not tell the revision:
                    -- with false here the file of an earlier revision is told apart by its revision.
                    CASE WHEN @itemType IN ('part', 'assembly') THEN {ItemNumbering.NewRevisionInFileNameSql}
                         WHEN @itemType = 'drawing' THEN false ELSE NULL END,
                    CASE WHEN @itemType IN ('part', 'assembly', 'drawing') THEN 'w_pracy' ELSE NULL END,
                    CASE WHEN @itemType IN ('part', 'assembly', 'drawing') THEN 1 ELSE NULL END,
                    now(),
                    COALESCE((SELECT MAX(root_position) FROM items WHERE project_id = @projectId), 0) + 1,
                    CASE WHEN @itemType IN ('part', 'assembly', 'drawing') THEN @ownerId ELSE NULL END,
                    @itemType IN ('part', 'assembly', 'drawing'),
                    @ownerId,
                    @showInTree
                )
                RETURNING item_number, item_number_prefix, item_number_digits, item_number_with_name, revision_in_file_name;
                """;
            // Element, wpis w katalogu materiałów i relacja z rodzicem powstają razem albo wcale.
            // Bez transakcji błąd przy relacji (np. rodzic usunięty w międzyczasie) zostawiał
            // element z show_in_tree = false i bez rodzica -- niewidoczny w drzewie projektu,
            // a z zajętym numerem.
            await using var tx = await conn.BeginTransactionAsync();
            if (body.ParentId is not null
                && (await LockForEditAsync(conn, tx, body.ParentId.Value, user.Id, StructureEndpoints.StructureLocked)).Refused is { } refused)
                return refused;
            await using var insertCmd = new NpgsqlCommand(insertSql, conn, tx);
            insertCmd.Parameters.AddWithValue("id", itemId);
            insertCmd.Parameters.AddWithValue("projectId", (object?)projectId ?? DBNull.Value);
            insertCmd.Parameters.AddWithValue("itemType", body.ItemType);
            insertCmd.Parameters.AddWithValue("name", body.Name.Trim());
            insertCmd.Parameters.AddWithValue("props", propertiesJson);
            insertCmd.Parameters.AddWithValue("ownerId", user.Id);
            insertCmd.Parameters.AddWithValue("rodzaj", (object?)rodzaj ?? DBNull.Value);
            insertCmd.Parameters.AddWithValue("showInTree", body.ParentId is null);

            await using var reader = await insertCmd.ExecuteReaderAsync();
            await reader.ReadAsync();
            int? itemNumber = reader.IsDBNull(0) ? null : reader.GetInt32(0);
            string? itemNumberPrefix = reader.IsDBNull(1) ? null : reader.GetString(1);
            int? itemNumberDigits = reader.IsDBNull(2) ? null : reader.GetInt32(2);
            bool? itemNumberWithName = reader.IsDBNull(3) ? null : reader.GetBoolean(3);
            var revisionInFileName = ItemNumbering.RevisionInFileName(reader);
            await reader.DisposeAsync();

            // Materiał mógł przyjść z dokumentu CAD (okno dodawania wypełnione przez makro) i
            // wtedy katalog może go jeszcze nie znać -- zob. MaterialCatalog. Po utworzeniu, bo
            // wpis w katalogu ma sens tylko dla elementu, który naprawdę powstał.
            if (body.Properties.HasValue)
                await MaterialCatalog.EnsureFromPropertiesAsync(body.Properties.Value, conn, tx, user.Id);

            if (body.ParentId is not null)
            {
                await using var relCmd = new NpgsqlCommand(
                    """
                    INSERT INTO item_relations (parent_id, child_id, quantity, position)
                    VALUES (
                        @parentId, @childId, 1,
                        COALESCE((SELECT MAX(position) FROM item_relations WHERE parent_id = @parentId), 0) + 1
                    );
                    """, conn, tx);
                relCmd.Parameters.AddWithValue("parentId", body.ParentId.Value);
                relCmd.Parameters.AddWithValue("childId", itemId);
                try
                {
                    await relCmd.ExecuteNonQueryAsync();
                }
                catch (PostgresException ex) when (ex.SqlState == "23503")
                {
                    // Rodzic zniknął między sprawdzeniem a zapisem -- transakcja wycofuje też
                    // sam element, więc nie zostaje po nim żaden ślad.
                    return Results.NotFound("The parent item does not exist.");
                }
                await StructureHistory.LinkAsync(conn, tx, body.ParentId.Value, itemId, null, 1, user.Id);
            }

            await tx.CommitAsync();

            // Zamyka pętlę dla makra CAD, które otworzyło przeglądarkę i teraz odpytuje
            // GET /create-tickets/{ticket} — zob. CreateTicketStore.cs. Czysto addytywne,
            // zero zmiany zachowania dla wywołań bez ticketu (czyli normalnego webowego UI).
            if (body.Ticket is not null)
                createTicketStore.Complete(body.Ticket.Value, itemId, itemNumber, itemNumberPrefix, itemNumberDigits, itemNumberWithName, revisionInFileName, body.Name.Trim(), body.ItemType, body.ExportStep, body.ExportPdf, existing: false);

            return Results.Created($"/api/items/{itemId}", new
            {
                id = itemId,
                itemNumber,
                itemNumberPrefix,
                itemNumberLabel = ItemNumbering.Label(itemNumber, itemNumberPrefix, itemNumberDigits),
                recordName = ItemNumbering.RecordName(itemNumber, itemNumberPrefix, itemNumberDigits,
                    itemNumberWithName, body.Name.Trim()),
                revisionInFileName,
            });
        }

        app.MapPost("/api/projects/{projectId:guid}/nodes", (Guid projectId, CreateNodeRequest body, HttpContext ctx) =>
            CreateNodeAsync(projectId, body, ctx));

        // Bez projektu -- backend dla checkboxa "Dodaj do projektu" odznaczonego w
        // AddNodeDialog (najczęściej przydatne przy komponentach złożenia tworzonych
        // automatycznie przez makro CAD: mają trafić do BOM-u rodzica przez parentId, ale
        // NIE mają się osobno pojawiać w drzewie żadnego projektu).
        app.MapPost("/api/nodes", (CreateNodeRequest body, HttpContext ctx) =>
            CreateNodeAsync(null, body, ctx));

        // ============================================================
        // POST /api/items/{id}/duplicate   body: { "parentId": "..."|null, "insertAfterOriginal": bool }
        // Tworzy kopię Części/Złożenia: ten sam typ i właściwości, nowy numer (kolejny z
        // item_number_seq), świeży status "w_pracy" i rewizja 1 (bez tagów i załączników
        // oryginału). Bez tagów i załączników oryginału.
        //
        // "insertAfterOriginal" włącza umieszczenie kopii DOKŁADNIE pod oryginałem, na tym samym
        // poziomie struktury (używane z widoku drzewka konkretnego projektu, gdzie znany jest
        // kontekst — "parentId" to rodzic, pod którym użytkownik aktualnie ogląda oryginał):
        //   - jeśli "parentId" wskazuje relację, która faktycznie istnieje (oryginał jest
        //     dzieckiem tego rodzica) — kopia trafia jako nowe dziecko TEGO SAMEGO rodzica,
        //     zaraz po oryginale (z tą samą ilością), a pozycje dalszych elementów przesuwają
        //     się o 1;
        //   - w przeciwnym razie (parentId=null, czyli oryginał jest korzeniem projektu) —
        //     kopia trafia jako nowy korzeń zaraz po oryginale, a pozycje dalszych korzeni
        //     przesuwają się o 1.
        // Bez "insertAfterOriginal" (np. duplikowanie z widoku całej bazy, gdzie nie ma
        // załadowanej struktury/relacji) kopia trafia po prostu na koniec listy korzeni projektu
        // — nie ma jak wywnioskować "właściwego" miejsca bez tego kontekstu.
        // ============================================================
        app.MapPost("/api/items/{id:guid}/duplicate", async (Guid id, DuplicateItemRequest? body, HttpContext ctx) =>
        {
            var info = await GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();
            if (info.Value.ItemType != "part" && info.Value.ItemType != "assembly")
                return Results.BadRequest("Only parts and assemblies can be duplicated.");
            var currentUser = (CurrentUser)ctx.Items["CurrentUser"]!;

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            await using var tx = await conn.BeginTransactionAsync();

            var newId = Guid.NewGuid();

            if (body?.InsertAfterOriginal is true && body.ParentId is not null)
            {
                async Task<(int Position, decimal Quantity)?> WhereItStandsAsync()
                {
                    await using var relCmd = new NpgsqlCommand(
                        "SELECT position, quantity FROM item_relations WHERE parent_id = @parentId AND child_id = @childId;", conn, tx);
                    relCmd.Parameters.AddWithValue("parentId", body.ParentId.Value);
                    relCmd.Parameters.AddWithValue("childId", id);
                    await using var reader = await relCmd.ExecuteReaderAsync();
                    return await reader.ReadAsync() ? (reader.GetInt32(0), reader.GetDecimal(1)) : null;
                }

                if (await WhereItStandsAsync() is not null)
                {
                    // The copy is a new line in the parent's BOM, so the parent has to allow it as
                    // it does for any other (POST .../children): a released assembly was changed
                    // this way without a new revision.
                    if (await GetItemTypeAndStatus(conn, null, body.ParentId.Value) is not { } parentInfo)
                        return Results.NotFound("The parent item does not exist.");
                    if (!await HasProjectAccessAsync(conn, ctx, parentInfo.ProjectId))
                        return ProjectAccessForbidden();
                    if ((await LockForEditAsync(conn, tx, body.ParentId.Value, currentUser.Id, StructureEndpoints.StructureLocked)).Refused is { } refused)
                        return refused;
                    // Again, now that the parent is held and its BOM stays as it is: someone may have
                    // just dragged the original to another line, or taken it out.
                    if (await WhereItStandsAsync() is not { } relation)
                        return Results.Conflict("The item is no longer in this assembly — refresh and try again.");

                    await using (var shiftCmd = new NpgsqlCommand(
                        "UPDATE item_relations SET position = position + 1 WHERE parent_id = @parentId AND position > @position;", conn, tx))
                    {
                        shiftCmd.Parameters.AddWithValue("parentId", body.ParentId.Value);
                        shiftCmd.Parameters.AddWithValue("position", relation.Position);
                        await shiftCmd.ExecuteNonQueryAsync();
                    }

                    var (itemNumber, itemNumberPrefix, itemNumberDigits, _) = await InsertDuplicateRowAsync(conn, tx, newId, id, currentUser.Id, rootPosition: null, showInTree: false);

                    await using (var insertRelCmd = new NpgsqlCommand(
                        """
                        INSERT INTO item_relations (parent_id, child_id, quantity, position)
                        VALUES (@parentId, @childId, @quantity, @position);
                        """, conn, tx))
                    {
                        insertRelCmd.Parameters.AddWithValue("parentId", body.ParentId.Value);
                        insertRelCmd.Parameters.AddWithValue("childId", newId);
                        insertRelCmd.Parameters.AddWithValue("quantity", relation.Quantity);
                        insertRelCmd.Parameters.AddWithValue("position", relation.Position + 1);
                        await insertRelCmd.ExecuteNonQueryAsync();
                    }
                    await StructureHistory.LinkAsync(conn, tx, body.ParentId.Value, newId, null, relation.Quantity, currentUser.Id);

                    await tx.CommitAsync();
                    return Results.Created($"/api/items/{newId}", new { id = newId, itemNumber, itemNumberPrefix });
                }
                // Relacja nie istnieje (nieoczekiwane, ale defensywnie) — kopiujemy jak korzeń poniżej.
            }

            if (body?.InsertAfterOriginal is true)
            {
                await StructureEndpoints.LockStructureAsync(conn, tx);   // no reordering of the roots meanwhile
                Guid? projectId;   // null: an item in no project, among the others that are in none
                int sourceRootPosition;
                await using (var infoCmd = new NpgsqlCommand(
                    "SELECT project_id, root_position FROM items WHERE id = @id;", conn, tx))
                {
                    infoCmd.Parameters.AddWithValue("id", id);
                    await using var reader = await infoCmd.ExecuteReaderAsync();
                    await reader.ReadAsync();
                    projectId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
                    sourceRootPosition = reader.GetInt32(1);
                }

                await using (var shiftCmd = new NpgsqlCommand(
                    "UPDATE items SET root_position = root_position + 1 WHERE project_id IS NOT DISTINCT FROM @projectId AND root_position > @rootPosition;", conn, tx))
                {
                    shiftCmd.Parameters.Add(new NpgsqlParameter("projectId", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)projectId ?? DBNull.Value });
                    shiftCmd.Parameters.AddWithValue("rootPosition", sourceRootPosition);
                    await shiftCmd.ExecuteNonQueryAsync();
                }

                var (itemNumber, itemNumberPrefix, itemNumberDigits, _) = await InsertDuplicateRowAsync(conn, tx, newId, id, currentUser.Id, rootPosition: sourceRootPosition + 1, showInTree: true);
                await tx.CommitAsync();
                return Results.Created($"/api/items/{newId}", new { id = newId, itemNumber, itemNumberPrefix });
            }

            var (appendedItemNumber, appendedItemNumberPrefix, appendedItemNumberDigits, _) = await InsertDuplicateRowAsync(conn, tx, newId, id, currentUser.Id, rootPosition: null, showInTree: true);
            await tx.CommitAsync();
            return Results.Created($"/api/items/{newId}", new
            {
                id = newId,
                itemNumber = appendedItemNumber,
                itemNumberPrefix = appendedItemNumberPrefix,
                itemNumberLabel = ItemNumbering.Label(appendedItemNumber, appendedItemNumberPrefix, appendedItemNumberDigits),
            });
        });

        // GET /api/items/{id}/file — pobranie/podgląd samego pliku.
        app.MapGet("/api/items/{id:guid}/file", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            const string sql = "SELECT file_path, file_name, file_hash, file_size FROM items WHERE id = @id;";
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);

            RecordedFile file;
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync())
                    return Results.NotFound();

                if (reader.IsDBNull(0))
                    return Results.BadRequest("This item has no file.");

                file = RecordedFile.From(reader);
            }

            // Odczyt pliku elementu — świadomie otwarty dla KAŻDEGO zalogowanego użytkownika,
            // zob. GET /api/items niżej.
            return await StoredFiles.SendAsync(storage, file);
        });

        // ============================================================
        // GET /api/items?search=&tag=&tag=&projectId=&treeOf=&itemType=&itemType=&sort=&limit=
        // Lista elementów z opcjonalnym filtrem po nazwie/właściwościach, tagach i projekcie.
        // "tag" może wystąpić kilka razy: element musi mieć WSZYSTKIE podane tagi -- tak samo
        // jak pozostałe filtry, kolejny tag zawęża wynik, a nie go poszerza.
        // "treeOf" = everything a project's tree can show: the project's items and all components
        // reachable from them, also those that belong to other projects.
        // "itemType" may repeat (any of them); "sort=number" puts the item whose number was typed
        // first, then the newest numbers -- for the pickers, which show only the first few.
        // Świadomie otwarta dla KAŻDEGO zalogowanego użytkownika, niezależnie od przypisania
        // do projektu (project_users) — ograniczenia project_users dotyczą pracy w konkretnym
        // projekcie (jego drzewa/struktury) i zapisów, nie samego globalnego odczytu/
        // wyszukiwania elementów ("Cała baza" ma być czytelna dla wszystkich).
        // ============================================================
        app.MapGet("/api/items", async (string? search, string[]? tag, Guid? projectId, Guid? treeOf,
            string[]? itemType, string? sort, int? limit, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            // "Cała baza" — świadomie otwarta dla KAŻDEGO zalogowanego użytkownika,
            // niezależnie od przypisania do projektu (project_users) danego elementu, także
            // dla elementów bez projektu (i.project_id IS NULL). Ograniczenia project_users
            // dotyczą wyłącznie PRACY w konkretnym projekcie (jego drzewa/struktury, zob.
            // GET /api/projects/{id}/relations) i wszystkich zapisów — nie samego odczytu.

            // The tree's item ids come first as an array: with the CTE inside the big query the
            // planner has no idea how many there are and reads the whole table.
            Guid[]? treeIds = null;
            if (treeOf is not null)
            {
                await using var treeCmd = new NpgsqlCommand("""
                    WITH RECURSIVE reachable AS (
                        SELECT id AS item_id FROM items WHERE project_id = @projectId
                        UNION
                        SELECT ir.child_id FROM item_relations ir
                        JOIN reachable r ON ir.parent_id = r.item_id
                    )
                    SELECT COALESCE(array_agg(item_id), '{}') FROM reachable;
                    """, conn);
                treeCmd.Parameters.AddWithValue("projectId", treeOf.Value);
                treeIds = (Guid[])(await treeCmd.ExecuteScalarAsync())!;
            }

            // Left of the name first, because that is what the index holds (idx_items_name).
            var orderBy = sort == "number"
                ? """
                  (@search::text IS NOT NULL AND fold_case(@search) IN (
                       fold_case(item_number_label(NULL, i.item_number, LEAST(sign(i.item_number_digits)::int, 0))),
                       fold_case(item_number_label(i.item_number_prefix, i.item_number, LEAST(sign(i.item_number_digits)::int, 0))),
                       fold_case(item_number_label(i.item_number_prefix, i.item_number, i.item_number_digits)))) IS TRUE DESC,
                  i.item_number DESC NULLS LAST, i.file_name
                  """
                : "left(i.file_name, 200), i.file_name";

            var sql = $$"""
                SELECT i.id, i.project_id, i.file_name, i.file_type, i.file_path, i.properties, i.modified_at,
                       i.item_type, i.item_number, i.item_number_prefix, i.show_in_tree, i.status, i.revision_number,
                       i.root_position, i.owner_id, i.owner_locked, u.display_name, i.item_number_digits,
                       EXISTS (SELECT 1 FROM item_attachments ia
                               WHERE ia.item_id = i.id AND ia.preview_role IS NOT NULL) AS kind_locked,
                       i.item_number_with_name,
                       EXISTS (SELECT 1 FROM item_relations r WHERE r.child_id = i.id) AS has_parent,
                       i.revision_in_file_name,
                       i.item_type = 'drawing' AND {{DrawingEndpoints.ToCheckSql}} AS to_check
                FROM items i
                LEFT JOIN users u ON u.id = i.owner_id
                -- search_text (migration 097): the name, the number as typed and as shown, and the
                -- string values of the properties, lower-cased with the same rules as fold_case (migration 098).
                WHERE (@search::text IS NULL OR i.search_text LIKE '%' || fold_case(@search) || '%')
                  AND (@treeIds::uuid[] IS NULL OR i.id = ANY(@treeIds))
                  AND (cardinality(@itemTypes) = 0 OR i.item_type = ANY(@itemTypes))
                  AND (cardinality(@tags) = 0 OR (
                        SELECT count(DISTINCT t.name) FROM item_tags it
                        JOIN tags t ON t.id = it.tag_id
                        WHERE it.item_id = i.id AND t.name = ANY(@tags)) = cardinality(@tags))
                  AND (@projectId::uuid IS NULL OR i.project_id = @projectId)
                ORDER BY {{orderBy}}
                LIMIT @limitPlusOne;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("search", (object?)search ?? DBNull.Value);
            // Bez duplikatów: "count(DISTINCT ...) = cardinality" wymaga, żeby każdy tag był raz.
            var tags = (tag ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
            cmd.Parameters.AddWithValue("tags", tags);
            cmd.Parameters.AddWithValue("projectId", (object?)projectId ?? DBNull.Value);
            cmd.Parameters.Add(new NpgsqlParameter("treeIds", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid)
            {
                Value = (object?)treeIds ?? DBNull.Value,
            });
            cmd.Parameters.AddWithValue("itemTypes", itemType ?? Array.Empty<string>());
            // limit (opcjonalny) — "Cała baza" prosi o pierwsze N pasujących, żeby duża baza nie
            // ładowała się w całości; jeden wiersz więcej mówi, czy coś zostało pominięte. Bez
            // limitu (makra CAD, listy wyboru) wynik jest pełny jak dotąd. LIMIT NULL = bez limitu.
            cmd.Parameters.Add(new NpgsqlParameter("limitPlusOne", NpgsqlTypes.NpgsqlDbType.Integer)
            {
                Value = limit is > 0 ? limit.Value + 1 : DBNull.Value,
            });

            var items = new List<Dictionary<string, object?>>();
            var ids = new List<Guid>();

            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var id = reader.GetGuid(0);
                    ids.Add(id);
                    items.Add(new Dictionary<string, object?>
                    {
                        ["id"] = id,
                        ["projectId"] = reader.IsDBNull(1) ? null : reader.GetGuid(1),
                        ["fileName"] = reader.GetString(2),
                        ["sanitizedFileName"] = FilenameSanitizing.Sanitize(reader.GetString(2)),
                        ["fileType"] = reader.IsDBNull(3) ? null : reader.GetString(3),
                        ["filePath"] = reader.IsDBNull(4) ? null : reader.GetString(4),
                        ["properties"] = JsonDocument.Parse(reader.GetFieldValue<string>(5)).RootElement,
                        ["modifiedAt"] = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                        ["itemType"] = reader.GetString(7),
                        ["itemNumber"] = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        ["itemNumberPrefix"] = reader.IsDBNull(9) ? null : reader.GetString(9),
                        ["itemNumberLabel"] = ItemNumbering.Label(
                            reader.IsDBNull(8) ? null : reader.GetInt32(8),
                            reader.IsDBNull(9) ? null : reader.GetString(9),
                            reader.IsDBNull(17) ? null : reader.GetInt32(17)),
                        // Czy rodzaju elementu nie da się już zmienić: ma plik w którymś z czterech
                        // wyróżnionych pól, a te noszą jego numer w nazwie (zob. PropertyEndpoints).
                        ["kindLocked"] = reader.GetBoolean(18),
                    // Nazwy też nie: wchodzi do nazwy tych plików, chyba że element powstał bez
                    // nazwy w nazwie rekordu (zob. PATCH /name).
                    ["nameLocked"] = reader.GetString(7) != "drawing" && reader.GetBoolean(18) && (reader.IsDBNull(19) || reader.GetBoolean(19)),
                        // Pełna nazwa rekordu z serwera: numer i -- zależnie od ustawienia zamrożonego
                        // na elemencie -- nazwa w nawiasie. Klienci jej nie składają (zob. ItemNumbering).
                        ["revisionInFileName"] = ItemNumbering.RevisionInFileName(reader),
                        ["recordName"] = ItemNumbering.RecordName(
                            reader.IsDBNull(8) ? null : reader.GetInt32(8),
                            reader.IsDBNull(9) ? null : reader.GetString(9),
                            reader.IsDBNull(17) ? null : reader.GetInt32(17),
                            reader.IsDBNull(19) ? null : reader.GetBoolean(19),
                            reader.GetString(2)),
                        ["showInTree"] = reader.GetBoolean(10),
                        // Czy element stoi gdzieś w strukturze jako czyjeś dziecko (folder,
                        // złożenie). Samo showInTree tego nie mówi: false ma zarówno element
                        // ukryty w korzeniu przez "Usuń ze struktury", jak i ten, który stoi w
                        // folderze. Razem odróżniają element odłożony od wstawionego gdzieś.
                        ["hasParent"] = reader.GetBoolean(20),
                        // A drawing of an item that has got a new revision since (DrawingEndpoints.cs).
                        ["toCheck"] = reader.GetBoolean(22),
                        ["status"] = reader.IsDBNull(11) ? null : reader.GetString(11),
                        ["isLocked"] = IsLocked(reader.GetString(7), reader.IsDBNull(11) ? null : reader.GetString(11)),
                        ["revisionNumber"] = reader.IsDBNull(12) ? null : reader.GetInt32(12),
                        ["revisionLabel"] = reader.IsDBNull(12) ? null : RevisionLabeling.Label(reader.GetInt32(12)),
                        ["rootPosition"] = reader.GetInt32(13),
                        ["ownerId"] = reader.IsDBNull(14) ? null : reader.GetGuid(14),
                        ["ownerLocked"] = reader.GetBoolean(15),
                        ["ownerDisplayName"] = reader.IsDBNull(16) ? null : reader.GetString(16),
                        ["tags"] = new List<string>()
                    });
                }
            }

            if (ids.Count > 0)
            {
                var tagsByItem = await LoadTagsForItems(conn, ids);
                foreach (var item in items)
                {
                    var id = (Guid)item["id"]!;
                    item["tags"] = tagsByItem.TryGetValue(id, out var t) ? t : new List<string>();
                }
            }

            if (limit is > 0 && items.Count > limit.Value)
            {
                items.RemoveRange(limit.Value, items.Count - limit.Value);
                ids.RemoveRange(limit.Value, ids.Count - limit.Value);
                ctx.Response.Headers["X-Truncated"] = "true";
            }

            return Results.Ok(items);
        });

        // ============================================================
        // GET /api/items/{id}
        // Szczegóły pojedynczego elementu.
        // ============================================================
        // GET /api/items/by-number/{itemNumber} — sam item_number (unikalny, nextval z
        // item_number_seq) zamiast guid, żeby makro CAD mogło rozwiązać "do jakiego elementu
        // należy ten plik" wprost z numeru zaszytego w nazwie pliku (konwencja
        // "numer (nazwa).REWIZJA.rozszerzenie"), bez znajomości jego id ani dopasowywania
        // nazwy na wyczucie -- używane przy wgrywaniu rysunku SolidWorks (.SLDDRW) jako
        // załącznika roli "drawing" do już istniejącej Części/Złożenia. Ten sam otwarty
        // dostęp (bez HasProjectAccessAsync) i ten sam kształt odpowiedzi co GET
        // /api/items/{id} poniżej -- lustro tamtego zapytania, tylko z innym WHERE.
        app.MapGet("/api/items/by-number/{itemNumber:int}", (int itemNumber) => ByNumberAsync("i.item_number = @value", itemNumber));

        // GET /api/items/by-label/{label} -- the same by the number as it is shown and as it stands in
        // file names: "C0005", "E001F". A hexadecimal number cannot be told from a decimal one by
        // looking, so a client that has only the file name asks with the label.
        app.MapGet("/api/items/by-label/{label}", (string label) => ByNumberAsync(
            "fold_case(item_number_label(i.item_number_prefix, i.item_number, i.item_number_digits)) = fold_case(@value) ORDER BY i.item_number LIMIT 1",
            label.Trim()));

        async Task<IResult> ByNumberAsync(string where, object value)
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            var sql = $"""
                SELECT i.id, i.project_id, i.file_name, i.file_type, i.file_path, i.properties, i.modified_at,
                       i.item_type, i.item_number, i.item_number_prefix, i.show_in_tree, i.status, i.revision_number,
                       i.root_position, i.owner_id, i.owner_locked, u.display_name, i.item_number_digits,
                       EXISTS (SELECT 1 FROM item_attachments ia
                               WHERE ia.item_id = i.id AND ia.preview_role IS NOT NULL) AS kind_locked,
                       i.item_number_with_name, i.revision_in_file_name
                FROM items i
                LEFT JOIN users u ON u.id = i.owner_id
                WHERE {where};
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("value", value);

            Dictionary<string, object?> byNumberResult;
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync())
                    return Results.NotFound();

                byNumberResult = new Dictionary<string, object?>
                {
                    ["id"] = reader.GetGuid(0),
                    ["projectId"] = reader.IsDBNull(1) ? null : reader.GetGuid(1),
                    ["fileName"] = reader.GetString(2),
                    ["sanitizedFileName"] = FilenameSanitizing.Sanitize(reader.GetString(2)),
                    ["fileType"] = reader.IsDBNull(3) ? null : reader.GetString(3),
                    ["filePath"] = reader.IsDBNull(4) ? null : reader.GetString(4),
                    ["properties"] = JsonDocument.Parse(reader.GetFieldValue<string>(5)).RootElement,
                    ["modifiedAt"] = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                    ["itemType"] = reader.GetString(7),
                    ["itemNumber"] = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                    ["itemNumberPrefix"] = reader.IsDBNull(9) ? null : reader.GetString(9),
                    ["itemNumberLabel"] = ItemNumbering.Label(
                        reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        reader.IsDBNull(9) ? null : reader.GetString(9),
                        reader.IsDBNull(17) ? null : reader.GetInt32(17)),
                    // Czy rodzaju elementu nie da się już zmienić: ma plik w którymś z czterech
                    // wyróżnionych pól, a te noszą jego numer w nazwie (zob. PropertyEndpoints).
                    ["kindLocked"] = reader.GetBoolean(18),
                    // Nazwy też nie: wchodzi do nazwy tych plików, chyba że element powstał bez
                    // nazwy w nazwie rekordu (zob. PATCH /name).
                    ["nameLocked"] = reader.GetString(7) != "drawing" && reader.GetBoolean(18) && (reader.IsDBNull(19) || reader.GetBoolean(19)),
                    // Pełna nazwa rekordu z serwera: numer i -- zależnie od ustawienia zamrożonego
                    // na elemencie -- nazwa w nawiasie. Klienci jej nie składają (zob. ItemNumbering).
                    ["revisionInFileName"] = ItemNumbering.RevisionInFileName(reader),
                    ["recordName"] = ItemNumbering.RecordName(
                        reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        reader.IsDBNull(9) ? null : reader.GetString(9),
                        reader.IsDBNull(17) ? null : reader.GetInt32(17),
                        reader.IsDBNull(19) ? null : reader.GetBoolean(19),
                        reader.GetString(2)),
                    ["showInTree"] = reader.GetBoolean(10),
                    ["status"] = reader.IsDBNull(11) ? null : reader.GetString(11),
                    ["isLocked"] = IsLocked(reader.GetString(7), reader.IsDBNull(11) ? null : reader.GetString(11)),
                    ["revisionNumber"] = reader.IsDBNull(12) ? null : reader.GetInt32(12),
                    ["revisionLabel"] = reader.IsDBNull(12) ? null : RevisionLabeling.Label(reader.GetInt32(12)),
                    ["rootPosition"] = reader.GetInt32(13),
                    ["ownerId"] = reader.IsDBNull(14) ? null : reader.GetGuid(14),
                    ["ownerLocked"] = reader.GetBoolean(15),
                    ["ownerDisplayName"] = reader.IsDBNull(16) ? null : reader.GetString(16),
                };
            }

            var byNumberId = (Guid)byNumberResult["id"]!;
            var tagsByNumberItem = await LoadTagsForItems(conn, new List<Guid> { byNumberId });
            byNumberResult["tags"] = tagsByNumberItem.TryGetValue(byNumberId, out var byNumberTags) ? byNumberTags : new List<string>();

            return Results.Ok(byNumberResult);
        }

        app.MapGet("/api/items/{id:guid}", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            const string sql = """
                SELECT i.id, i.project_id, i.file_name, i.file_type, i.file_path, i.properties, i.modified_at,
                       i.item_type, i.item_number, i.item_number_prefix, i.show_in_tree, i.status, i.revision_number,
                       i.root_position, i.owner_id, i.owner_locked, u.display_name, i.item_number_digits,
                       EXISTS (SELECT 1 FROM item_attachments ia
                               WHERE ia.item_id = i.id AND ia.preview_role IS NOT NULL) AS kind_locked,
                       i.item_number_with_name, i.revision_in_file_name
                FROM items i
                LEFT JOIN users u ON u.id = i.owner_id
                WHERE i.id = @id;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);

            // Odczyt szczegółów elementu — świadomie otwarty dla KAŻDEGO zalogowanego
            // użytkownika (zob. GET /api/items powyżej) — bez sprawdzenia HasProjectAccessAsync.
            Dictionary<string, object?> result;
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync())
                    return Results.NotFound();

                result = new Dictionary<string, object?>
                {
                    ["id"] = reader.GetGuid(0),
                    ["projectId"] = reader.IsDBNull(1) ? null : reader.GetGuid(1),
                    ["fileName"] = reader.GetString(2),
                    ["sanitizedFileName"] = FilenameSanitizing.Sanitize(reader.GetString(2)),
                    ["fileType"] = reader.IsDBNull(3) ? null : reader.GetString(3),
                    ["filePath"] = reader.IsDBNull(4) ? null : reader.GetString(4),
                    ["properties"] = JsonDocument.Parse(reader.GetFieldValue<string>(5)).RootElement,
                    ["modifiedAt"] = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                    ["itemType"] = reader.GetString(7),
                    ["itemNumber"] = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                    ["itemNumberPrefix"] = reader.IsDBNull(9) ? null : reader.GetString(9),
                    ["itemNumberLabel"] = ItemNumbering.Label(
                        reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        reader.IsDBNull(9) ? null : reader.GetString(9),
                        reader.IsDBNull(17) ? null : reader.GetInt32(17)),
                    // Czy rodzaju elementu nie da się już zmienić: ma plik w którymś z czterech
                    // wyróżnionych pól, a te noszą jego numer w nazwie (zob. PropertyEndpoints).
                    ["kindLocked"] = reader.GetBoolean(18),
                    // Nazwy też nie: wchodzi do nazwy tych plików, chyba że element powstał bez
                    // nazwy w nazwie rekordu (zob. PATCH /name).
                    ["nameLocked"] = reader.GetString(7) != "drawing" && reader.GetBoolean(18) && (reader.IsDBNull(19) || reader.GetBoolean(19)),
                    // Pełna nazwa rekordu z serwera: numer i -- zależnie od ustawienia zamrożonego
                    // na elemencie -- nazwa w nawiasie. Klienci jej nie składają (zob. ItemNumbering).
                    ["revisionInFileName"] = ItemNumbering.RevisionInFileName(reader),
                    ["recordName"] = ItemNumbering.RecordName(
                        reader.IsDBNull(8) ? null : reader.GetInt32(8),
                        reader.IsDBNull(9) ? null : reader.GetString(9),
                        reader.IsDBNull(17) ? null : reader.GetInt32(17),
                        reader.IsDBNull(19) ? null : reader.GetBoolean(19),
                        reader.GetString(2)),
                    ["showInTree"] = reader.GetBoolean(10),
                    ["status"] = reader.IsDBNull(11) ? null : reader.GetString(11),
                    ["isLocked"] = IsLocked(reader.GetString(7), reader.IsDBNull(11) ? null : reader.GetString(11)),
                    ["revisionNumber"] = reader.IsDBNull(12) ? null : reader.GetInt32(12),
                    ["revisionLabel"] = reader.IsDBNull(12) ? null : RevisionLabeling.Label(reader.GetInt32(12)),
                    ["rootPosition"] = reader.GetInt32(13),
                    ["ownerId"] = reader.IsDBNull(14) ? null : reader.GetGuid(14),
                    ["ownerLocked"] = reader.GetBoolean(15),
                    ["ownerDisplayName"] = reader.IsDBNull(16) ? null : reader.GetString(16),
                };
            }

            var tagsByItem = await LoadTagsForItems(conn, new List<Guid> { id });
            result["tags"] = tagsByItem.TryGetValue(id, out var t) ? t : new List<string>();

            return Results.Ok(result);
        });

        // ============================================================
        // PATCH /api/items/{id}/name   body: { "name": "Nowa nazwa" }
        // ============================================================
        app.MapPatch("/api/items/{id:guid}/name", async (Guid id, RenameRequest body, HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(body.Name))
                return Results.BadRequest("The name cannot be empty.");

            var info = await GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var tx = await conn.BeginTransactionAsync();
            if ((await LockForEditAsync(conn, tx, id, user.Id,
                    () => Results.BadRequest("The name can only be changed while the item is In progress."))).Refused is { } refused)
                return refused;

            // Ta sama zasada co przy rodzaju (zob. PropertyEndpoints): makro CAD buduje nazwę
            // pliku z nazwy rekordu, "C0005(płyta).A.sldprt", więc gdy element ma już plik w
            // którymś z wyróżnionych pól, nowa nazwa rozjechałaby się z plikiem na dysku i z
            // tym, czego szukają makra. Wyjątek: element utworzony bez nazwy w nazwie rekordu
            // ("C0005.A.sldprt") -- tam nazwa nie wchodzi do pliku i zmiana niczego nie psuje.
            // Tylko RZECZYWISTA zmiana jest odrzucana, jak przy rodzaju.
            if (info.Value.ItemType is "part" or "assembly")
            {
                await using var nameCmd = new NpgsqlCommand(
                    "SELECT file_name, COALESCE(item_number_with_name, true) FROM items WHERE id = @id;", conn);
                nameCmd.Parameters.AddWithValue("id", id);
                await using var nameReader = await nameCmd.ExecuteReaderAsync();
                var nameInFile = false;
                var currentName = "";
                if (await nameReader.ReadAsync())
                {
                    currentName = nameReader.GetString(0);
                    nameInFile = nameReader.GetBoolean(1);
                }
                await nameReader.CloseAsync();
                if (nameInFile && currentName != body.Name.Trim() && await PropertyEndpoints.HasNamedFileAsync(conn, id))
                    return Results.BadRequest(
                        "The name cannot be changed — the item already has a file in one of the dedicated slots " +
                        "(CAD, drawing, PDF, 3D model), and those file names contain its name.");
            }

            // Tłumaczenia nazwy (properties.nameTexts) tłumaczą DOTYCHCZASOWĄ nazwę -- po jej zmianie
            // "Wspornik" nosiłby dalej angielskie "Cube" po "Kostce". Znikają razem ze starą nazwą;
            // ta sama nazwa przysłana ponownie niczego nie rusza.
            // Jedno zapytanie, więc zmiana nazwy i jej wpis w historii lądują razem. "old" czyta
            // nazwę sprzed UPDATE tego samego zapytania; ta sama nazwa nie dodaje wpisu.
            const string sql = """
                WITH old AS (SELECT id, file_name FROM items WHERE id = @id),
                renamed AS (
                    UPDATE items SET
                        properties = CASE WHEN file_name IS DISTINCT FROM @name THEN properties - 'nameTexts' ELSE properties END,
                        file_name = @name
                    WHERE id = @id
                    RETURNING id
                ),
                logged AS (
                    INSERT INTO item_change_history (item_id, change, old_value, new_value, user_id)
                    SELECT old.id, 'name', old.file_name, @name, @userId FROM old
                    WHERE old.file_name IS DISTINCT FROM @name
                )
                SELECT count(*) FROM renamed;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("name", body.Name.Trim());
            cmd.Parameters.AddWithValue("userId", user.Id);
            var affected = (long)(await cmd.ExecuteScalarAsync())!;
            await tx.CommitAsync();

            return affected == 0 ? Results.NotFound() : Results.Ok();
        });

        // ============================================================
        // GET /api/items/{id}/status-precheck?target=sprawdzany|wydany
        // Odpowiada na pytanie "czy to Złożenie może teraz dostać ten status, a jeśli nie, to
        // co stoi na przeszkodzie" -- BEZ zmieniania czegokolwiek. Front woła to zaraz po
        // kliknięciu przycisku statusu, żeby wiedzieć, które okno pokazać: zwykłe
        // potwierdzenie, propozycję pociągnięcia komponentów w górę, czy komunikat o
        // przeszkodzie. Sam PATCH /status i tak sprawdza wszystko jeszcze raz -- to jest
        // wyłącznie podpowiedź dla interfejsu, nie zabezpieczenie.
        // ============================================================
        app.MapGet("/api/items/{id:guid}/status-precheck", async (Guid id, string target, HttpContext ctx) =>
        {
            if (target != "sprawdzany" && target != "wydany")
                return Results.BadRequest("The check only applies to a change to 'sprawdzany' or 'wydany'.");

            var info = await GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            // Część nie ma BOM-u, więc nie ma czego sprawdzać -- odpowiadamy "można",
            // zamiast błędem, żeby front mógł wołać ten endpoint bez rozróżniania rodzaju.
            if (info.Value.ItemType != "assembly")
                return Results.Ok(new { ok = true, subAssemblies = Array.Empty<object>(), blocked = Array.Empty<object>(), promotable = Array.Empty<object>() });

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            var children = await GetDirectBomChildrenAsync(conn, id);
            var classified = await ClassifyNonConformingChildrenAsync(conn, ctx, user, children, target);

            return Results.Ok(new
            {
                ok = classified.SubAssemblies.Count == 0 && classified.Blocked.Count == 0 && classified.Promotable.Count == 0,
                subAssemblies = classified.SubAssemblies.Select(c => new { id = c.Id, label = c.Label, status = c.Status }),
                blocked = classified.Blocked.Select(b => new { id = b.Child.Id, label = b.Child.Label, status = b.Child.Status, reason = b.Reason }),
                promotable = classified.Promotable.Select(c => new { id = c.Id, label = c.Label, status = c.Status }),
            });
        });

        // ============================================================
        // PATCH /api/items/{id}/status   body: { "status": "...", "comment": "..." (opcjonalnie) }
        // Maszyna stanów dla Części/Złożeń:
        //   w_pracy    -> sprawdzany
        //   sprawdzany -> w_pracy | wydany
        //   wydany     -> w_pracy | anulowana
        //   anulowana  -> w_pracy
        // Wejście "w_pracy" Z "wydany" ALBO "anulowana" podnosi revision_number o 1 —
        // frontend prosi o potwierdzenie (i komentarz, patrz niżej). "Anulowana" wybieralna
        // WYŁĄCZNIE z "wydany" (element musiał zostać wydany, zanim okazał się zbędny);
        // złożenie z anulowanym elementem gdziekolwiek w BOM-ie (na dowolnej głębokości) nie
        // może samo przejść na "wydany" — patrz FindCancelledDescendantLabelsAsync niżej.
        // "comment" ma sens tylko przy podnoszeniu rewizji — opisuje, co się zmieniło w
        // nowej rewizji; tworzony zarówno z aplikacji webowej, jak i z makra FreeCAD. Jest
        // opcjonalny — puste/brak pola nic nie zapisuje.
        // ============================================================
        app.MapPatch("/api/items/{id:guid}/status", async (Guid id, StatusRequest body, HttpContext ctx) =>
        {
            if (body.Status != "w_pracy" && body.Status != "sprawdzany" && body.Status != "wydany" && body.Status != "anulowana")
                return Results.BadRequest("Invalid status — allowed: 'w_pracy', 'sprawdzany', 'wydany', 'anulowana'.");

            var info = await GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            var itemType = info.Value.ItemType;
            var currentStatus = info.Value.Status;

            if (!HasLifecycle(itemType))
                return Results.BadRequest("Only parts, assemblies and drawings have a status.");

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            // Jedyne miejsce w API, gdzie admin OMIJA blokadę właściciela (w odróżnieniu od
            // /lock, /release i edycji właściwości) — świadoma decyzja, żeby powiadomienia o
            // statusie (status_review/status_released/status_regressed/new_revision) miały w
            // ogóle szansę się uruchomić: bez tego wyjątku tylko sam właściciel mógłby zmienić
            // status zablokowanego elementu, więc "ktoś inny zmienił status" nigdy by nie
            // zaszło, dopóki element ma właściciela.
            if (!CanEditOwnerLocked(user.Id, info.Value.OwnerId, info.Value.OwnerLocked) && user.Role != "admin")
                return OwnerLockedForbidden();

            bool isValidTransition = body.Status == currentStatus || (currentStatus, body.Status) switch
            {
                ("w_pracy", "sprawdzany") => true,
                ("sprawdzany", "w_pracy") => true,
                ("sprawdzany", "wydany") => true,
                ("wydany", "w_pracy") => true,
                ("wydany", "anulowana") => true,
                ("anulowana", "w_pracy") => true,
                (null, "w_pracy") => true,
                _ => false
            };
            if (!isValidTransition)
                return Results.BadRequest($"The status cannot change from '{currentStatus}' to '{body.Status}'.");

            // Opcjonalna reguła "wydaje tylko administrator" (Ustawienia -> Użytkownicy).
            // Sprawdzana tutaj, nie tylko w interfejsie, bo status zmieniają też makra CAD.
            // Pociągnięcie komponentów razem ze złożeniem nie omija jej: idzie tym samym
            // żądaniem, więc odmowa dla złożenia zatrzymuje też komponenty.
            if (body.Status == "wydany" && currentStatus != "wydany" && user.Role != "admin"
                && await ReleasePolicy.GetAdminOnlyAsync(conn))
                return Results.Text("Only an administrator can set the status \"Released\".",
                    statusCode: StatusCodes.Status403Forbidden);

            // Transakcja obejmuje pociągnięcie komponentów RAZEM ze zmianą statusu złożenia —
            // "połowa BOM-u wydana, a złożenie nie" byłaby gorsza niż nierobienie niczego.
            // Powiadomienia wysyłamy dopiero PO zatwierdzeniu (niżej), żeby nikt nie dostał
            // wiadomości o zmianie, która finalnie się wycofała.
            //
            // The item is held before the BOM is looked at, and so is everything in it: what is
            // checked here is what gets approved. A component added between the check and the
            // change used to get in unseen, and so did one cancelled in between.
            await using var tx = await conn.BeginTransactionAsync();
            var approvesBom = itemType == "assembly" && body.Status is ("sprawdzany" or "wydany");
            if (approvesBom)
                await StructureEndpoints.LockStructureAsync(conn, tx);
            await LockItemAsync(conn, tx, id);
            if (await GetItemTypeAndStatus(conn, tx, id) is not { } held || held.Status != currentStatus)
                return Results.Conflict("The item's status changed in the meantime — refresh and try again.");
            if (!CanEditOwnerLocked(user.Id, held.OwnerId, held.OwnerLocked) && user.Role != "admin")
                return OwnerLockedForbidden();
            info = held;
            if (approvesBom)
                await LockBomAsync(conn, tx, id);

            // Złożenie z anulowanym elementem w BOM-ie (na dowolnej głębokości, nie tylko
            // bezpośrednie dzieci) nie może zostać wydane — komunikat wskazuje który
            // element trafia bezpośrednio do okna potwierdzenia zmiany statusu na froncie
            // (StatusControl), bez potrzeby osobnego dialogu.
            if (itemType == "assembly" && body.Status == "wydany")
            {
                var cancelledDescendants = await FindCancelledDescendantLabelsAsync(conn, id);
                if (cancelledDescendants.Count > 0)
                    return Results.BadRequest(
                        $"The status \"Released\" cannot be set — the assembly contains cancelled items: {string.Join(", ", cancelledDescendants)}.");
            }

            // === Reguła BOM (0.4.1) ===
            // Złożenie nie może wyprzedzać swoich komponentów. Sprawdzamy tylko bezpośrednie
            // dzieci — zob. ChildSatisfiesParentStatus. Front pyta wcześniej o to samo przez
            // GET /status-precheck, ale tu sprawdzamy NIEZALEŻNIE: to jest miejsce, które
            // faktycznie broni reguły (API wołają też makra CAD, nie tylko przeglądarka).
            var childrenToPromote = new List<BomChild>();
            if (itemType == "assembly" && body.Status != currentStatus
                && (body.Status == "sprawdzany" || body.Status == "wydany"))
            {
                var targetLabel = body.Status == "wydany" ? "Released" : "In review";
                var requiredLabel = body.Status == "wydany" ? "released" : "at least in review";
                var children = await GetDirectBomChildrenAsync(conn, id);
                var classified = await ClassifyNonConformingChildrenAsync(conn, ctx, user, children, body.Status);

                // Podzłożenia idą pierwsze w kolejności komunikatów: dopóki któreś z nich nie
                // jest gotowe, nie ma sensu rozmawiać o pojedynczych częściach.
                if (classified.SubAssemblies.Count > 0)
                    return Results.BadRequest(
                        $"The status \"{targetLabel}\" cannot be set — first deal with the sub-assemblies " +
                        $"that are not yet {requiredLabel}: {string.Join(", ", classified.SubAssemblies.Select(c => c.Label))}.");

                if (classified.Blocked.Count > 0)
                    return Results.BadRequest(
                        $"The status \"{targetLabel}\" cannot be set — these components cannot be changed: " +
                        string.Join(", ", classified.Blocked.Select(b => $"{b.Child.Label} ({BlockedReasonText(b.Reason)})")) + ".");

                if (classified.Promotable.Count > 0)
                {
                    // Bez jawnej zgody nic nie ruszamy — front pokazuje listę i pyta.
                    if (!body.PromoteChildren)
                        return Results.BadRequest(
                            $"The status \"{targetLabel}\" cannot be set — these components are not yet {requiredLabel}: " +
                            string.Join(", ", classified.Promotable.Select(c => c.Label)) + ".");
                    childrenToPromote = classified.Promotable;
                }
            }

            bool bumpRevision = (currentStatus == "wydany" || currentStatus == "anulowana") && body.Status == "w_pracy";

            foreach (var child in childrenToPromote)
            {
                const string childSql = """
                    UPDATE items SET status = @status,
                           owner_id = CASE WHEN @status = 'wydany' THEN NULL ELSE owner_id END,
                           owner_locked = CASE WHEN @status = 'wydany' THEN false ELSE owner_locked END
                    WHERE id = @id AND status IS NOT DISTINCT FROM @expected;
                    """;
                await using var childCmd = new NpgsqlCommand(childSql, conn, tx);
                childCmd.Parameters.AddWithValue("id", child.Id);
                childCmd.Parameters.AddWithValue("status", body.Status);
                childCmd.Parameters.AddWithValue("expected", (object?)child.Status ?? DBNull.Value);
                // Ten sam warunek na poprzedni status co przy złożeniu niżej — jeśli ktoś
                // zmienił komponent między naszym odczytem a tym UPDATE-em, wycofujemy całość.
                if (await childCmd.ExecuteNonQueryAsync() == 0)
                    return Results.Conflict("One of the components' status changed in the meantime — refresh and try again.");

                await using var childHistoryCmd = new NpgsqlCommand("""
                    INSERT INTO item_status_history (item_id, from_status, to_status, changed_by)
                    VALUES (@itemId, @fromStatus, @toStatus, @userId);
                    """, conn, tx);
                childHistoryCmd.Parameters.AddWithValue("itemId", child.Id);
                childHistoryCmd.Parameters.AddWithValue("fromStatus", (object?)child.Status ?? DBNull.Value);
                childHistoryCmd.Parameters.AddWithValue("toStatus", body.Status);
                childHistoryCmd.Parameters.AddWithValue("userId", user.Id);
                await childHistoryCmd.ExecuteNonQueryAsync();

                if (body.Status == "wydany" && child.OwnerId is not null)
                    await LogOwnerHistoryAsync(conn, child.Id, "released", user.Id, tx);
            }

            // Wydany element nie może mieć właściciela ani być zablokowany — zawsze jest zwolniony
            // (patrz też /lock i /release, które odrzucają próby zmiany blokady w tym statusie).
            //
            // WHERE status IS NOT DISTINCT FROM @currentStatus zamyka wyścig: currentStatus
            // przeczytany jest OSOBNYM zapytaniem wyżej (GetItemTypeAndStatus), więc dwa niemal
            // jednoczesne żądania (np. przypadkowy podwójny klik) mogłyby oba przejść walidację
            // przejścia i oba wykonać UPDATE, podwójnie podbijając revision_number. Warunek w
            // WHERE sprawia, że tylko PIERWSZE z nich faktycznie zmieni wiersz — drugie trafia
            // w 0 dopasowanych wierszy i dostaje 409 zamiast cichej podwójnej zmiany.
            string sql = bumpRevision
                ? """
                  UPDATE items SET status = @status, revision_number = COALESCE(revision_number, 0) + 1
                  WHERE id = @id AND status IS NOT DISTINCT FROM @currentStatus
                  RETURNING revision_number;
                  """
                : """
                  UPDATE items SET status = @status,
                         owner_id = CASE WHEN @status = 'wydany' THEN NULL ELSE owner_id END,
                         owner_locked = CASE WHEN @status = 'wydany' THEN false ELSE owner_locked END
                  WHERE id = @id AND status IS NOT DISTINCT FROM @currentStatus
                  RETURNING revision_number;
                  """;
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("status", body.Status);
            cmd.Parameters.AddWithValue("currentStatus", (object?)currentStatus ?? DBNull.Value);

            int? revisionNumber;
            bool rowFound;
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                rowFound = await reader.ReadAsync();
                revisionNumber = rowFound && !reader.IsDBNull(0) ? reader.GetInt32(0) : null;
            }

            if (!rowFound)
                return Results.Conflict("The item's status changed in the meantime — refresh and try again.");

            // Przejście na "wydany" niejawnie zwalnia właściciela (CASE WHEN w UPDATE-cie
            // wyżej) — w odróżnieniu od jawnego POST /release to zdarzenie nigdzie się dotąd
            // nie logowało, więc panel Historii milczał o tym zwolnieniu mimo że faktycznie
            // nastąpiło. info.Value.OwnerId to stan SPRZED tego UPDATE-u (patrz komentarz przy
            // "recipientId" niżej) — poprawny warunek "był właściciel do zwolnienia".
            if (body.Status == "wydany" && info.Value.OwnerId is not null)
                await LogOwnerHistoryAsync(conn, id, "released", user.Id, tx);

            if (bumpRevision && revisionNumber is not null && !string.IsNullOrWhiteSpace(body.Comment))
            {
                const string commentSql = """
                    INSERT INTO item_revision_comments (item_id, revision_number, comment, created_by)
                    VALUES (@itemId, @revisionNumber, @comment, @userId)
                    ON CONFLICT (item_id, revision_number) DO UPDATE SET comment = EXCLUDED.comment, created_at = now(), created_by = EXCLUDED.created_by;
                    """;
                await using var commentCmd = new NpgsqlCommand(commentSql, conn, tx);
                commentCmd.Parameters.AddWithValue("itemId", id);
                commentCmd.Parameters.AddWithValue("revisionNumber", revisionNumber.Value);
                commentCmd.Parameters.AddWithValue("comment", body.Comment!.Trim());
                commentCmd.Parameters.AddWithValue("userId", user.Id);
                await commentCmd.ExecuteNonQueryAsync();
            }

            // Historia (do panelu "Historia") — tylko rzeczywista zmiana, nie zapisujemy
            // wywołań, które nadają ten sam status, co już jest ustawiony.
            if (body.Status != currentStatus)
            {
                const string historySql = """
                    INSERT INTO item_status_history (item_id, from_status, to_status, changed_by)
                    VALUES (@itemId, @fromStatus, @toStatus, @userId);
                    """;
                await using var historyCmd = new NpgsqlCommand(historySql, conn, tx);
                historyCmd.Parameters.AddWithValue("itemId", id);
                historyCmd.Parameters.AddWithValue("fromStatus", (object?)currentStatus ?? DBNull.Value);
                historyCmd.Parameters.AddWithValue("toStatus", body.Status);
                historyCmd.Parameters.AddWithValue("userId", user.Id);
                await historyCmd.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();

            // "Drawn by" (In review) and "approved by" (Released) onto the drawing PDF of the item
            // and the components pulled along with it (DrawingStamp.cs). After the commit and
            // never failing: the status change stands even if a PDF cannot be stamped.
            if (body.Status is "sprawdzany" or "wydany" && body.Status != currentStatus)
            {
                var released = body.Status == "wydany";
                await DrawingStamp.StampTitleBlockAsync(conn, app.Logger, id, released);
                foreach (var child in childrenToPromote)
                    await DrawingStamp.StampTitleBlockAsync(conn, app.Logger, child.Id, released);
            }

            // Komponenty pociągnięte razem ze złożeniem dostają dokładnie takie same
            // powiadomienia, jak gdyby ktoś przestawił je pojedynczo — dla ich autora to
            // ta sama informacja ("Twoja część jest już wydana"), niezależnie od tego, czy
            // padła osobno, czy przy okazji wydawania całości.
            foreach (var child in childrenToPromote)
            {
                var childRecipient = child.OwnerId ?? child.CreatedBy;
                if (childRecipient is null || childRecipient == user.Id)
                    continue;
                await Notifications.NotifyAsync(conn, app.Logger, childRecipient.Value,
                    body.Status == "wydany" ? "status_released" : "status_review",
                    new { itemLabel = child.Label }, itemId: child.Id);
            }

            // Powiadomienia — nigdy o własnej akcji, i tylko gdy jest kogo powiadomić.
            // info.Value.OwnerId to stan SPRZED tego UPDATE-u (dla przejścia na "wydany" SQL
            // wyżej dopiero za chwilę zeruje owner_id, więc to wciąż poprawny odbiorca TEGO
            // przejścia) — ale element w statusie "wydany" ZAWSZE ma owner_id=NULL (nadane przy
            // poprzednim przejściu NA "wydany"), więc przejście "wydany" -> "w_pracy"
            // (jedyne, przy którym bumpRevision w ogóle się zdarza) zastałoby OwnerId puste.
            // Stąd zapasowy odbiorca: created_by (jedyne NIGDY niekasowane pole wskazujące
            // "czyj to element", w odróżnieniu od owner_id) — bez tego "new_revision" nigdy
            // nie miałoby komu się pokazać.
            var recipientId = info.Value.OwnerId ?? info.Value.CreatedBy;
            if (recipientId is not null && recipientId != user.Id)
            {
                var itemLabel = ItemLabel(info.Value.FileName, info.Value.ItemNumber, info.Value.ItemNumberPrefix,
                    info.Value.ItemNumberDigits, info.Value.ItemNumberWithName);
                var notifyData = new { itemLabel };
                // body.Status != currentStatus — tak samo jak zapis do historii wyżej — bez
                // tego zduplikowany/powtórzony request (np. retry po zgubionej odpowiedzi z
                // makra CAD) z tym samym, JUŻ ustawionym statusem ponownie wysyłałby to samo
                // powiadomienie, mimo że faktycznie nic się nie zmieniło.
                if (body.Status != currentStatus && body.Status == "sprawdzany")
                    await Notifications.NotifyAsync(conn, app.Logger, recipientId.Value, "status_review", notifyData, itemId: id);
                else if (body.Status != currentStatus && body.Status == "wydany")
                    await Notifications.NotifyAsync(conn, app.Logger, recipientId.Value, "status_released", notifyData, itemId: id);
                else if (body.Status == "w_pracy" && (currentStatus == "sprawdzany" || currentStatus == "wydany" || currentStatus == "anulowana"))
                    await Notifications.NotifyAsync(conn, app.Logger, recipientId.Value, "status_regressed", notifyData, itemId: id);

                if (bumpRevision && revisionNumber is not null)
                    await Notifications.NotifyAsync(conn, app.Logger, recipientId.Value, "new_revision", notifyData, itemId: id);
            }

            return Results.Ok(new { status = body.Status, revisionNumber, revisionLabel = RevisionLabeling.Label(revisionNumber) });
        });

        // ============================================================
        // POST /api/items/{id}/lock — "Zablokuj". Dostępne dla KAŻDEGO, ale tylko gdy element
        // jest aktualnie zwolniony — zablokowanie ustawia wywołującego jako nowego właściciela.
        // Jeśli element jest już zablokowany przez kogoś innego, odrzucamy — Z WYJĄTKIEM
        // admina, który może "przejąć" cudzą blokadę (np. nieobecny pracownik) i staje się
        // nowym właścicielem. To jedyne dwa miejsca w całym API, gdzie admin omija blokadę
        // właściciela (obok /release poniżej i zmiany statusu) — edycja właściwości nadal
        // wymaga bycia właścicielem nawet dla admina.
        // ============================================================
        app.MapPost("/api/items/{id:guid}/lock", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await LockItemAsync(conn, tx, id);
            var info = await GetItemTypeAndStatus(conn, tx, id);
            if (info is null)
                return Results.NotFound();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            if (!HasLifecycle(info.Value.ItemType))
                return Results.BadRequest("Only parts, assemblies and drawings have an owner lock.");
            if (info.Value.Status == "wydany" || info.Value.Status == "anulowana")
                return Results.BadRequest("Released or cancelled items cannot be locked — they are always unlocked.");

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            var isAdmin = user.Role == "admin";
            if (IsOwnerLocked(info.Value.OwnerId, info.Value.OwnerLocked) && info.Value.OwnerId != user.Id && !isAdmin)
                return OwnerLockedForbidden();

            // The item is held since before it was read, so none of the above can have changed: two
            // people locking it take turns, and one released meanwhile is refused, not left
            // released with an owner.
            await using (var cmd = new NpgsqlCommand("UPDATE items SET owner_id = @ownerId, owner_locked = true WHERE id = @id;", conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("ownerId", user.Id);
                await cmd.ExecuteNonQueryAsync();
            }
            await LogOwnerHistoryAsync(conn, id, "locked", user.Id, tx);
            await tx.CommitAsync();

            return Results.Ok(new { ownerId = user.Id, ownerLocked = true });
        });

        // ============================================================
        // POST /api/items/{id}/release — "Zwolnij". Zwykle tylko AKTUALNY właściciel może
        // zwolnić zablokowany element — WYJĄTEK: admin może zwolnić blokadę należącą do
        // kogokolwiek (np. nieobecny pracownik), tak samo jak w /lock powyżej.
        // ============================================================
        app.MapPost("/api/items/{id:guid}/release", async (Guid id, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await LockItemAsync(conn, tx, id);
            var info = await GetItemTypeAndStatus(conn, tx, id);
            if (info is null)
                return Results.NotFound();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            if (!HasLifecycle(info.Value.ItemType))
                return Results.BadRequest("Only parts, assemblies and drawings have an owner lock.");
            if (info.Value.Status == "wydany" || info.Value.Status == "anulowana")
                return Results.BadRequest("Released and cancelled items are always unlocked.");
            if (!IsOwnerLocked(info.Value.OwnerId, info.Value.OwnerLocked))
                return Results.BadRequest("The item is not locked.");

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            var isAdmin = user.Role == "admin";
            if (info.Value.OwnerId != user.Id && !isAdmin)
                return Results.Text(
                    "Only the owner can unlock this item.", statusCode: StatusCodes.Status403Forbidden);

            // Zwolniony element nie ma właściciela — i tak może go edytować każdy, więc nie ma
            // sensu pamiętać, kto ostatnio go blokował. Nowego właściciela nadaje dopiero
            // kolejne "Zablokuj" (patrz endpoint /lock powyżej).
            //
            // Held since before it was read, see /lock: a late request cannot take away the lock
            // someone else has got in the meantime.
            await using (var cmd = new NpgsqlCommand("UPDATE items SET owner_id = NULL, owner_locked = false WHERE id = @id;", conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                await cmd.ExecuteNonQueryAsync();
            }
            await LogOwnerHistoryAsync(conn, id, "released", user.Id, tx);
            await tx.CommitAsync();

            return Results.Ok(new { ownerId = (Guid?)null, ownerLocked = false });
        });

        // GET /api/items/{id}/revisions — historia komentarzy rewizji (tylko te, które mają
        // komentarz — rewizje bez komentarza nie mają tu wpisu).
        app.MapGet("/api/items/{id:guid}/revisions", async (Guid id, HttpContext ctx) =>
        {
            var info = await GetItemTypeAndStatus(connectionString, id);
            if (info is null)
                return Results.NotFound();

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            // Odczyt historii rewizji — świadomie otwarty dla KAŻDEGO zalogowanego
            // użytkownika, zob. GET /api/items.
            var sql = $"""
                SELECT rc.revision_number, rc.comment, rc.created_at, {UserNames.FullNameSql("u")}
                FROM item_revision_comments rc
                LEFT JOIN users u ON u.id = rc.created_by
                WHERE rc.item_id = @id
                ORDER BY rc.revision_number;
                """;
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);

            var result = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new
                {
                    revisionNumber = reader.GetInt32(0),
                    revisionLabel = RevisionLabeling.Label(reader.GetInt32(0)),
                    comment = reader.GetString(1),
                    createdAt = reader.GetDateTime(2),
                    createdBy = reader.IsDBNull(3) ? null : reader.GetString(3)
                });
            }

            return Results.Ok(result);
        });

        // PATCH /api/items/{id}/visibility   body: { "showInTree": false }
        // Element bez rodzica nie ma relacji do odpięcia — "usuń ze struktury" oznacza wtedy:
        // zostań w projekcie, ale przestań się pokazywać jako korzeń w drzewku.
        app.MapPatch("/api/items/{id:guid}/visibility", async (Guid id, VisibilityRequest body, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await LockItemAsync(conn, tx, id);
            var info = await GetItemTypeAndStatus(conn, tx, id);
            if (info is null)
                return Results.NotFound();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!CanEditOwnerLocked(user.Id, info.Value.OwnerId, info.Value.OwnerLocked))
                return OwnerLockedForbidden();

            const string sql = "UPDATE items SET show_in_tree = @value WHERE id = @id;";
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("value", body.ShowInTree);
            var affected = await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();

            return affected == 0 ? Results.NotFound() : Results.Ok();
        });

        // PATCH /api/items/{id}/project   body: { "projectId": "..." | null }
        // Przenosi Część/Złożenie do innego projektu jako widoczny korzeń jego drzewka — używane,
        // gdy dodajemy "Istniejący element" z całej bazy na poziomie głównym (bez rodzica) projektu,
        // do którego element jeszcze nie należy. Zagnieżdżone odwołania w item_relations (element
        // jako komponent BOM w innych złożeniach) zostają nienaruszone niezależnie od project_id.
        // projectId=null ODPINA element od jakiegokolwiek projektu (zob. "Usuń ze struktury" w
        // aplikacji webowej i synchronizację BOM w makrach CAD) — element pozostaje w pełni
        // widoczny przez "Cała baza", tylko nie należy już do żadnego konkretnego projektu.
        app.MapPatch("/api/items/{id:guid}/project", async (Guid id, MoveToProjectRequest body, HttpContext ctx) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await StructureEndpoints.LockStructureAsync(conn, tx);
            await LockItemAsync(conn, tx, id);
            var info = await GetItemTypeAndStatus(conn, tx, id);
            if (info is null)
                return Results.NotFound();

            if (!await HasProjectAccessAsync(conn, ctx, info.Value.ProjectId))
                return ProjectAccessForbidden();

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            if (!CanEditOwnerLocked(user.Id, info.Value.OwnerId, info.Value.OwnerLocked))
                return OwnerLockedForbidden();

            if (body.ProjectId is not null)
            {
                await using (var checkCmd = new NpgsqlCommand("SELECT 1 FROM projects WHERE id = @projectId;", conn))
                {
                    checkCmd.Parameters.AddWithValue("projectId", body.ProjectId.Value);
                    if (await checkCmd.ExecuteScalarAsync() is null)
                        return Results.NotFound("The target project does not exist.");
                }

                if (!await HasProjectAccessAsync(conn, ctx, body.ProjectId))
                    return ProjectAccessForbidden();
            }

            await StructureHistory.ProjectAsync(conn, tx, [id], body.ProjectId, user.Id);
            const string sql = "UPDATE items SET project_id = @projectId, show_in_tree = true WHERE id = @id;";
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("projectId", (object?)body.ProjectId ?? DBNull.Value);
            var affected = await cmd.ExecuteNonQueryAsync();
            if (affected == 0)
                return Results.NotFound();

            // Zawartość bez projektu idzie razem z elementem -- ta sama zasada co przy
            // podpinaniu pod element z projektem (POST /items/{id}/children). Dotyczy np.
            // folderu wstawianego z powrotem po "Usuń ze struktury": jego pliki i podfoldery
            // też są wtedy bez projektu. Elementy z własnym projektem zostają w swoim, a
            // show_in_tree = false, bo widać je jako zawartość, nie luzem w korzeniu.
            if (body.ProjectId is Guid targetProjectId)
            {
                const string adoptSql = """
                    WITH RECURSIVE subtree AS (
                        SELECT child_id AS id FROM item_relations WHERE parent_id = @id
                        UNION
                        SELECT ir.child_id FROM item_relations ir JOIN subtree s ON ir.parent_id = s.id
                    )
                    SELECT id FROM items WHERE id IN (SELECT id FROM subtree) AND id <> @id AND project_id IS NULL FOR UPDATE;
                    """;
                await using var adoptCmd = new NpgsqlCommand(adoptSql, conn, tx);
                adoptCmd.Parameters.AddWithValue("id", id);
                await StructureEndpoints.AdoptAsync(conn, tx, adoptCmd, targetProjectId, user.Id);
            }
            await tx.CommitAsync();

            return Results.Ok();
        });

        // DELETE /api/items/{id} — usuwa element CAŁKOWICIE, razem z podelementami w drzewku.
        // Element potomny jest usuwany razem z rodzicem tylko wtedy, gdy nie ma innego rodzica
        // spoza usuwanego poddrzewa (współdzielona część w innym złożeniu zostaje nietknięta —
        // zostaje jedynie odpięta od tej gałęzi, którą kasujemy).
        // Tylko administrator — zwykły użytkownik może odpinać ze struktury (visibility/children),
        // ale nie usuwać rekordów całkowicie z bazy.
        app.MapDelete("/api/items/{id:guid}", async (Guid id, HttpContext httpContext) =>
        {
            if ((httpContext.Items["CurrentUser"] as CurrentUser)?.Role != "admin")
                return Results.Text("Only an administrator can delete items from the database completely.", statusCode: StatusCodes.Status403Forbidden);

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            // The structure is held from before it is looked at: nothing is put into the folder being
            // deleted, or taken out of it, between deciding what goes and deleting it.
            await using var tx = await conn.BeginTransactionAsync();
            await StructureEndpoints.LockStructureAsync(conn, tx);
            await using (var checkCmd = new NpgsqlCommand("SELECT 1 FROM items WHERE id = @id;", conn, tx))
            {
                checkCmd.Parameters.AddWithValue("id", id);
                if (await checkCmd.ExecuteScalarAsync() is null)
                    return Results.NotFound();
            }

            // What goes with the item (a folder's contents, but nothing that survives elsewhere
            // in the structure) is decided in RecycleBin.DeletionSetAsync. With the recycle bin
            // on (Settings -> Recycle bin, migration 089) the whole set goes into the bin as one
            // deletion, to be restored or to expire; with it off (0 days) it is deleted for good
            // at once, files included, as before the bin existed.
            var idsToDelete = await RecycleBin.DeletionSetAsync(conn, id, tx);
            // A component cannot be taken out of a BOM in review or released (DELETE .../children), and
            // deleting it would do the same, for an administrator too.
            var approved = await RecycleBin.ApprovedAssembliesUsingAsync(conn, tx, idsToDelete);
            if (approved.Count > 0)
                return Results.Json(new { error = "usedInApproved", assemblies = approved }, statusCode: StatusCodes.Status409Conflict);
            var days = await RecycleBin.GetDaysAsync(conn, tx);
            var userId = (httpContext.Items["CurrentUser"] as CurrentUser)?.Id;
            await StructureHistory.DeletionAsync(conn, tx, idsToDelete, userId);
            if (days <= 0)
            {
                var (deleted, files) = await RecycleBin.DeleteRowsAsync(conn, tx, idsToDelete);
                await tx.CommitAsync();
                RecycleBin.DeleteFiles(files);
                return Results.Ok(new { deletedCount = deleted, recycleBin = false });
            }

            await RecycleBin.MoveToBinAsync(conn, tx, id, idsToDelete, userId);
            await tx.CommitAsync();
            return Results.Ok(new { deletedCount = idsToDelete.Count, recycleBin = true, recycleBinDays = days });
        });
    }

    // Część/Złożenie poza statusem 'w_pracy' ma zablokowaną edycję właściwości/nazwy
    // (wyjątek: Cena/waluta/brutto-netto — patrz PropertyEndpoints). Folder/plik nie mają
    // statusu (null), więc nigdy nie są traktowane jako zablokowane.
    internal static bool IsLocked(string itemType, string? status) =>
        HasLifecycle(itemType) && status != "w_pracy";

    // A status, revisions and an owner; a folder and a file have none.
    internal static bool HasLifecycle(string itemType) => itemType is "part" or "assembly" or "drawing";

    // The key of the drawings' number prefix among the kinds (item_number_prefixes).
    internal const string DrawingPrefixKind = "Rysunek";

    // Co wolno podpiąć jako dziecko pod czym w strukturze:
    //   folder    -> wszystko (folder/część/złożenie/plik)
    //   assembly  -> tylko część i złożenie (BOM)
    //   part      -> nic (Część jest liściem)
    //   file      -> nic (Plik jest liściem)
    internal static bool IsChildTypeAllowed(string parentType, string childType) => parentType switch
    {
        "folder" => true,
        "assembly" => childType is "part" or "assembly",
        _ => false
    };

    internal static async Task<(string ItemType, string? Status, Guid? OwnerId, bool OwnerLocked, Guid? ProjectId, string FileName, int? ItemNumber, string? ItemNumberPrefix, Guid? CreatedBy, int? RevisionNumber, int? ItemNumberDigits, bool? ItemNumberWithName)?> GetItemTypeAndStatus(string connectionString, Guid id)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        return await GetItemTypeAndStatus(conn, null, id);
    }

    // The same within a transaction that holds the item (LockItemAsync): as it is now, not as it
    // was when the request came in.
    internal static async Task<(string ItemType, string? Status, Guid? OwnerId, bool OwnerLocked, Guid? ProjectId, string FileName, int? ItemNumber, string? ItemNumberPrefix, Guid? CreatedBy, int? RevisionNumber, int? ItemNumberDigits, bool? ItemNumberWithName)?> GetItemTypeAndStatus(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id)
    {
        const string sql = "SELECT item_type, status, owner_id, owner_locked, project_id, file_name, item_number, item_number_prefix, created_by, revision_number, item_number_digits, item_number_with_name FROM items WHERE id = @id;";
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", id);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;

        return (
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.GetBoolean(3),
            reader.IsDBNull(4) ? null : reader.GetGuid(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetInt32(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetGuid(8),
            reader.IsDBNull(9) ? null : reader.GetInt32(9),
            reader.IsDBNull(10) ? null : reader.GetInt32(10),
            reader.IsDBNull(11) ? null : reader.GetBoolean(11)
        );
    }

    // Etykieta elementu do zapisania w powiadomieniu (data JSONB) -- ten sam format co
    // itemDisplayLabel() po stronie frontu, zamrożony w momencie zdarzenia (przetrwa
    // późniejszą zmianę nazwy/numeru elementu).
    internal static string ItemLabel(string fileName, int? itemNumber, string? itemNumberPrefix,
        int? digits = null, bool? withName = null) =>
        ItemNumbering.RecordName(itemNumber, itemNumberPrefix, digits, withName, fileName);

    // ============================================================
    // Reguła statusu Złożenia względem jego BOM-u (od 0.4.1).
    // Złożenie nie może wyprzedzać swoich komponentów: idzie "do sprawdzenia" dopiero, gdy
    // każdy komponent jest co najmniej sprawdzany, i "wydany" dopiero, gdy każdy jest wydany.
    // Sprawdzamy WYŁĄCZNIE bezpośrednie dzieci (jeden poziom) -- głębiej pilnuje tego ta sama
    // reguła zastosowana do podzłożenia, kiedy przychodzi jego kolej. Dzięki temu komunikat
    // zawsze wskazuje element, na który użytkownik faktycznie patrzy, zamiast czegoś pięć
    // poziomów niżej, o czym nie ma pojęcia.
    // ============================================================
    internal static bool ChildSatisfiesParentStatus(string? childStatus, string parentTarget) => parentTarget switch
    {
        "sprawdzany" => childStatus is "sprawdzany" or "wydany",
        "wydany" => childStatus is "wydany",
        // Pozostałe przejścia (w_pracy, anulowana) niczego od komponentów nie wymagają --
        // cofnięcie złożenia do pracy nie ma powodu ruszać części, które są już wydane.
        _ => true,
    };

    internal sealed record BomChild(
        Guid Id, string Label, string ItemType, string? Status,
        Guid? OwnerId, bool OwnerLocked, Guid? ProjectId, Guid? CreatedBy);

    // Bezpośrednie komponenty Złożenia (jeden poziom), wyłącznie Części/Złożenia -- tylko one
    // mają status. PRIMARY KEY (parent_id, child_id) na item_relations gwarantuje, że każdy
    // komponent pojawi się tu raz, niezależnie od ilości sztuk w zestawieniu.
    internal static async Task<List<BomChild>> GetDirectBomChildrenAsync(
        NpgsqlConnection conn, Guid assemblyId, NpgsqlTransaction? tx = null)
    {

        const string sql = """
            SELECT i.id, i.file_name, i.item_number, i.item_number_prefix,
                   i.item_type, i.status, i.owner_id, i.owner_locked, i.project_id, i.created_by,
                   i.item_number_digits
            FROM item_relations ir
            JOIN items i ON i.id = ir.child_id
            WHERE ir.parent_id = @id AND i.item_type IN ('part', 'assembly')
            ORDER BY ir.position;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", assemblyId);

        var rows = new List<BomChild>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new BomChild(
                reader.GetGuid(0),
                ItemLabel(reader.GetString(1),
                          reader.IsDBNull(2) ? null : reader.GetInt32(2),
                          reader.IsDBNull(3) ? null : reader.GetString(3),
                          reader.IsDBNull(10) ? null : reader.GetInt32(10)),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetGuid(6),
                reader.GetBoolean(7),
                reader.IsDBNull(8) ? null : reader.GetGuid(8),
                reader.IsDBNull(9) ? null : reader.GetGuid(9)));
        }
        return rows;
    }

    // Powody, dla których komponentu NIE da się pociągnąć w górę razem ze złożeniem.
    // Zwracamy kody, nie zdania -- tekst składa front, bo to trafia na listę w oknie
    // dialogowym, a ta musi być po polsku/angielsku/niemiecku tak samo jak reszta interfejsu.
    internal const string BlockedCancelled = "anulowana";
    internal const string BlockedOwnerLocked = "zablokowany";
    internal const string BlockedNoAccess = "brak_dostepu";

    // Kod powodu -> czytelny fragment zdania. Serwer składa z tego komunikat dla wywołań
    // spoza przeglądarki (makra CAD, curl); przeglądarka tłumaczy sobie sam kod.
    internal static string BlockedReasonText(string reason) => reason switch
    {
        BlockedCancelled => "cancelled",
        BlockedOwnerLocked => "locked by another user",
        BlockedNoAccess => "in a project you cannot access",
        _ => reason,
    };

    internal sealed record ChildClassification(
        List<BomChild> SubAssemblies,
        List<(BomChild Child, string Reason)> Blocked,
        List<BomChild> Promotable);

    // Dzieli komponenty NIESPEŁNIAJĄCE reguły na trzy kubełki:
    //   SubAssemblies -- podzłożenia. Nie ruszamy ich automatycznie, bo każde ma własny BOM i
    //                    własną regułę; użytkownik musi zająć się nimi osobno (i wtedy zobaczy
    //                    ich własne komunikaty, zamiast lawiny zmian, której nie zamawiał).
    //   Blocked       -- komponenty, których nie wolno tknąć: anulowane (przywracanie ich do
    //                    obiegu to decyzja, nie skutek uboczny wydawania złożenia), zablokowane
    //                    przez kogoś innego, albo leżące w projekcie bez dostępu.
    //   Promotable    -- reszta, czyli Części, które można bezpiecznie przestawić.
    // Komponent SPEŁNIAJĄCY regułę nie trafia do żadnego kubełka -- nie ma o czym mówić.
    internal static async Task<ChildClassification> ClassifyNonConformingChildrenAsync(
        NpgsqlConnection conn, HttpContext ctx, CurrentUser user,
        List<BomChild> children, string target)
    {
        var subAssemblies = new List<BomChild>();
        var blocked = new List<(BomChild, string)>();
        var promotable = new List<BomChild>();

        foreach (var child in children)
        {
            if (ChildSatisfiesParentStatus(child.Status, target))
                continue;

            if (child.ItemType == "assembly")
                subAssemblies.Add(child);
            else if (child.Status == "anulowana")
                blocked.Add((child, BlockedCancelled));
            else if (!await HasProjectAccessAsync(conn, ctx, child.ProjectId))
                blocked.Add((child, BlockedNoAccess));
            else if (!CanEditOwnerLocked(user.Id, child.OwnerId, child.OwnerLocked) && user.Role != "admin")
                blocked.Add((child, BlockedOwnerLocked));
            else
                promotable.Add(child);
        }

        return new ChildClassification(subAssemblies, blocked, promotable);
    }

    // Etykiety WSZYSTKICH elementów o statusie "anulowana" w całym poddrzewie BOM-u
    // złożenia @id (na dowolnej głębokości, nie tylko bezpośrednie dzieci) -- ten sam
    // rekurencyjny wzorzec co BomEndpoints.FetchBomRowsAsync (tablica "visited" jako
    // zabezpieczenie przed cyklem), tylko bez ilości/ścieżki, bo tu liczy się wyłącznie
    // istnienie. Wołane z PATCH /status przed dopuszczeniem przejścia na "wydany".
    private static async Task<List<string>> FindCancelledDescendantLabelsAsync(NpgsqlConnection conn, Guid id)
    {

        const string sql = """
            WITH RECURSIVE bom AS (
                SELECT ir.child_id, ARRAY[ir.parent_id] AS visited
                FROM item_relations ir
                WHERE ir.parent_id = @id
                UNION ALL
                SELECT ir.child_id, b.visited || ir.parent_id
                FROM item_relations ir
                JOIN bom b ON ir.parent_id = b.child_id
                WHERE NOT (ir.parent_id = ANY(b.visited))
            )
            SELECT i.file_name, i.item_number, i.item_number_prefix, i.item_number_digits
            FROM bom b
            JOIN items i ON i.id = b.child_id
            WHERE i.status = 'anulowana';
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);

        var labels = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            labels.Add(ItemLabel(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3)));
        }
        return labels;
    }

    // Rodzaj Złożenia -> klucz w item_number_prefixes. Złożenie zakupowe/klienta dzieli
    // prefiks z odpowiednim rodzajem Części (to ten sam towar, tylko złożony), a złożenie
    // wykonywane ma własny, historyczny klucz "Zlozenie". Brak rodzaju (np. złożenie
    // wgrane makrem CAD, które o rodzaj nie pyta) też trafia na "Zlozenie" -- dokładnie
    // to, co ten kod robił dla KAŻDEGO złożenia, zanim złożenia dostały rodzaj.
    // Odpowiednik tego mapowania w SQL jest w InsertDuplicateRowAsync niżej.
    internal static string AssemblyPrefixKind(string? rodzaj) => rodzaj switch
    {
        "Zakupowe" => "Zakupowa",
        "Klienta" => "Klienta",
        _ => "Zlozenie",
    };

    // Wspólne dla wszystkich endpointów operujących na elemencie/projekcie po ID — zwykły
    // użytkownik musi być przypisany do projektu (project_users), administrator zawsze ma
    // dostęp. Używane zarówno dla odczytu, jak i mutacji — nieprzypisany użytkownik nie
    // powinien móc ani przeglądać, ani zmieniać niczego w projekcie, którego nie widzi.
    // Element BEZ projektu (projectId == null) nie należy do żadnego projektu do którego
    // dostęp trzeba by sprawdzać — otwarty dla każdego zalogowanego, także przy zapisie
    // (widoczny wyłącznie przez globalne "Cała baza", które jest jawnie otwarte dla
    // wszystkich, zob. GET /api/items).
    internal static async Task<bool> HasProjectAccessAsync(NpgsqlConnection conn, HttpContext ctx, Guid? projectId)
    {
        if (projectId is null) return true;

        var user = (CurrentUser)ctx.Items["CurrentUser"]!;
        if (user.Role == "admin") return true;

        await using var cmd = new NpgsqlCommand(
            "SELECT 1 FROM project_users WHERE project_id = @projectId AND user_id = @userId;", conn);
        cmd.Parameters.AddWithValue("projectId", projectId.Value);
        cmd.Parameters.AddWithValue("userId", user.Id);
        return await cmd.ExecuteScalarAsync() is not null;
    }

    // Holds an item until the transaction ends. Whatever a decision rests on is read after this,
    // not before. Whoever holds more than one item (an assembly and its BOM, a deletion, a
    // subtree moved to a project) takes StructureEndpoints.LockStructureAsync first, so that two
    // of them never wait for each other.
    internal static async Task LockItemAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id)
    {
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM items WHERE id = @id FOR NO KEY UPDATE;", conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    // Holds everything in an assembly's BOM, at any depth.
    private static async Task LockBomAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid assemblyId)
    {
        await using var cmd = new NpgsqlCommand("""
            WITH RECURSIVE bom AS (
                SELECT child_id AS id FROM item_relations WHERE parent_id = @id
                UNION
                SELECT ir.child_id FROM item_relations ir JOIN bom b ON ir.parent_id = b.id
            )
            SELECT 1 FROM items WHERE id IN (SELECT id FROM bom) ORDER BY id FOR NO KEY UPDATE;
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", assemblyId);
        await cmd.ExecuteNonQueryAsync();
    }

    // Holds the item for the rest of the transaction and asks again whether it may be changed. Every
    // endpoint checks that before it starts, for a quick answer, but by the time it writes someone
    // may have sent the item to review or released it: a STEP or a component would then land in
    // what was just approved. The status change holds the same row (PATCH .../status), so one of
    // the two waits and sees what the other did. `anyStatus`: for what may be changed in any
    // status (the price). Also returns the revision, which may have moved on as well.
    internal static async Task<(IResult? Refused, int? RevisionNumber)> LockForEditAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid userId, Func<IResult> notInProgress, bool anyStatus = false)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT item_type, status, owner_id, owner_locked, revision_number FROM items WHERE id = @id FOR NO KEY UPDATE;", conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return (Results.NotFound(), null);
        if (!CanEditOwnerLocked(userId, reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetBoolean(3)))
            return (OwnerLockedForbidden(), null);
        if (!anyStatus && IsLocked(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)))
            return (notInProgress(), null);
        return (null, reader.IsDBNull(4) ? null : reader.GetInt32(4));
    }

    internal static IResult ProjectAccessForbidden() =>
        Results.Text("You do not have access to this project.", statusCode: StatusCodes.Status403Forbidden);

    // Właściciel (Właściciel/owner_id + owner_locked) — NIEZALEŻNE od statusu 'w_pracy'/IsLocked
    // powyżej. Dopóki element jest zablokowany, tylko owner_id może go edytować — nawet
    // administrator nie omija tej blokady (w odróżnieniu od każdej innej reguły w tym API).
    internal static bool IsOwnerLocked(Guid? ownerId, bool ownerLocked) => ownerLocked && ownerId is not null;

    internal static bool CanEditOwnerLocked(Guid currentUserId, Guid? ownerId, bool ownerLocked) =>
        !IsOwnerLocked(ownerId, ownerLocked) || ownerId == currentUserId;

    internal static IResult OwnerLockedForbidden() => Results.Text(
        "This item is locked by another user — only the owner can edit it.",
        statusCode: StatusCodes.Status403Forbidden);

    // Wpis do panelu "Historia" — kto i kiedy zablokował (przejął na własność) albo zwolnił
    // element (patrz /lock i /release powyżej).
    private static async Task LogOwnerHistoryAsync(NpgsqlConnection conn, Guid itemId, string action, Guid userId, NpgsqlTransaction? tx = null)
    {
        const string sql = """
            INSERT INTO item_owner_history (item_id, action, user_id)
            VALUES (@itemId, @action, @userId);
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("itemId", itemId);
        cmd.Parameters.AddWithValue("action", action);
        cmd.Parameters.AddWithValue("userId", userId);
        await cmd.ExecuteNonQueryAsync();
    }

    // Wspólny insert dla duplikowania — używany zarówno przy wstawianiu kopii "zaraz pod
    // oryginałem" (rootPosition podany explicite) jak i przy zwykłym dopisaniu na koniec listy
    // korzeni projektu (rootPosition = null, wyliczane tu jako MAX+1).
    internal static async Task<(int? ItemNumber, string? ItemNumberPrefix, int? ItemNumberDigits, bool? ItemNumberWithName)> InsertDuplicateRowAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid newId, Guid sourceId, Guid ownerId, int? rootPosition, bool showInTree)
    {
        // Kopia to NOWY rekord — dostaje własnego właściciela (osobę duplikującą), zablokowanego
        // od razu, tak samo jak przy ręcznym tworzeniu Części/Złożenia; nie dziedziczy właściciela
        // oryginału. item_number_prefix liczony na podstawie WŁASNEGO (skopiowanego) rodzaju
        // kopii i BIEŻĄCEGO mapowania w Ustawieniach w momencie duplikacji — nie kopiowany
        // z oryginału (oryginał mógł powstać dawno temu, przy innym mapowaniu). show_in_tree
        // jest false, gdy kopia od razu ląduje jako podelement (żeby nie pokazać się PODWÓJNIE:
        // jako korzeń projektu ORAZ zagnieżdżona pod rodzicem) — patrz wywołania.
        const string sql = $"""
            INSERT INTO items (id, project_id, item_type, file_name, properties, item_number, item_number_prefix, item_number_digits, item_number_with_name, revision_in_file_name, status, revision_number, modified_at, root_position, owner_id, owner_locked, created_by, show_in_tree)
            SELECT @newId, src.project_id, src.item_type, src.file_name || ' (kopia)', src.properties - '{ItemImport.NumberKey}',
                   next_item_number(p.prefix, {ItemNumbering.NewDigitsSql}),
                   p.prefix,
                   {ItemNumbering.NewDigitsSql},
                   (SELECT item_number_with_name FROM system_state WHERE id),
                   {ItemNumbering.NewRevisionInFileNameSql},
                   'w_pracy', 1, now(),
                   COALESCE(@rootPosition, (SELECT COALESCE(MAX(root_position), 0) + 1 FROM items WHERE project_id = src.project_id)),
                   @ownerId, true, @ownerId, @showInTree
            FROM items src
            LEFT JOIN item_number_prefixes p
                ON p.rodzaj = (CASE
                    WHEN src.item_type = 'assembly' THEN (CASE src.properties->>'rodzaj'
                        WHEN 'Zakupowe' THEN 'Zakupowa'
                        WHEN 'Klienta' THEN 'Klienta'
                        ELSE 'Zlozenie' END)
                    ELSE src.properties->>'rodzaj' END)
            WHERE src.id = @sourceId
            RETURNING item_number, item_number_prefix, item_number_digits, item_number_with_name;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("newId", newId);
        cmd.Parameters.AddWithValue("sourceId", sourceId);
        cmd.Parameters.AddWithValue("ownerId", ownerId);
        cmd.Parameters.AddWithValue("rootPosition", (object?)rootPosition ?? DBNull.Value);
        cmd.Parameters.AddWithValue("showInTree", showInTree);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.IsDBNull(0) ? null : reader.GetInt32(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetBoolean(3));
    }

    internal static async Task<Dictionary<Guid, List<string>>> LoadTagsForItems(NpgsqlConnection conn, List<Guid> ids)
    {
        var result = ids.ToDictionary(id => id, _ => new List<string>());

        const string sql = """
            SELECT it.item_id, t.name
            FROM item_tags it
            JOIN tags t ON t.id = it.tag_id
            WHERE it.item_id = ANY(@ids);
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("ids", ids.ToArray());

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var itemId = reader.GetGuid(0);
            result[itemId].Add(reader.GetString(1));
        }

        return result;
    }
}

record CreateNodeRequest(string Name, string ItemType, JsonElement? Properties, Guid? ParentId, Guid? Ticket, bool? ExportStep, bool? ExportPdf);
record AttachExistingTicketRequest(Guid ItemId, bool? ExportStep, bool? ExportPdf, bool? DrawingFile = null);
record ResolveDrawingTicketRequest(Guid ItemId, bool ExportPdf);
record VisibilityRequest(bool ShowInTree);
record RenameRequest(string Name);
// PromoteChildren -- świadoma zgoda użytkownika na pociągnięcie w górę statusu
// bezpośrednich komponentów Złożenia, zob. GET /api/items/{id}/status-precheck.
record StatusRequest(string Status, string? Comment = null, bool PromoteChildren = false);
record MoveToProjectRequest(Guid? ProjectId);
record DuplicateItemRequest(Guid? ParentId = null, bool InsertAfterOriginal = false);
