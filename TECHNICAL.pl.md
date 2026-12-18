# EasyPDM — dokumentacja techniczna

[English](TECHNICAL.md) | **Polski** | [Deutsch](TECHNICAL.de.md)

Ten dokument jest dla administratora, który instaluje/utrzymuje EasyPDM, oraz dla
programistów. Opis samego narzędzia (do czego służy i jak z niego korzystać przy
projektowaniu) jest na [wiki](https://github.com/pawelcel/EasyPDM/wiki) (po angielsku).

## Status

Ręczne tworzenie projektów i elementów przez aplikację webową (upload pliku wprost do
magazynu API) albo przez dodatek FreeCAD ([pawelcel/EasyPDM-FreeCAD-Addon](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon)), makro SolidWorks
([pawelcel/EasyPDM-SolidWorks-Addon](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon)) lub Autodesk Inventor (`EasyPDM.Inventor/`), które wołają to samo
API.
Wcześniejsze podejście ze skanowaniem dysku (`EasyPDM.Core`, `EasyPDM.Indexer`) zostało
usunięte z repo — było niezgodne ze schematem od migracji `002` i nigdy nieużywane przez
`Api`.

Frontend to osobna aplikacja **React 19 + Vite + TypeScript** (`EasyPDM.Web/`) budowana
wprost do `EasyPDM.Api/wwwroot/`. Interfejs jest w pełni przetłumaczony (polski/angielski/
niemiecki) i ma tryb jasny/ciemny. Przetestowane na żywo: CachyOS, .NET 10, PostgreSQL 18.

## Co tu jest

- **`db/schema.sql`** — pełny schemat od zera (aktualny stan po wszystkich migracjach).
- **`db/migrations/`** — migracje `002`–`088` dla już istniejącej bazy: projekty, typy
  elementów, widoczność w drzewku, status/rewizje, materiały (+ grupy/podgrupy), załączniki,
  kolejność BOM, komentarze do rewizji, logowanie i role, właściwości projektu, kaskadowe
  usuwanie, kolejność korzeni drzewka, producenci, zapisane filtry, dostęp do projektów per
  użytkownik, właściciel/blokada elementu, usunięcie martwego schematu rewizji/checkout,
  historia (status/rewizje/załączniki/blokada), harmonogram automatycznej kopii zapasowej,
  śledzenie zastosowanych migracji, rola podglądu/CAD załącznika, literowy prefiks numeru
  elementu per rodzaj, Klienci (katalog + własne drzewko plików), elementy bez projektu
  (element może istnieć bez żadnego projektu, dostępny wyłącznie przez "Cała baza"), adres
  kontaktu producenta/klienta, domyślna wartość/unikalność pozycji BOM, powiadomienia + ich
  preferencje per typ, znacznik przykładowego projektu, mała wewnętrzna tabela flag
  `system_state`, serie/typy producenta wraz z ich podtypami, status "Anulowana",
  zamiana Nazwy 2 klienta z pojedynczej kolumny na listę 1:N oraz własny adres każdej
  Nazwy 2 wraz z `name2_id` przy kontaktach klienta (NULL = kontakt należy do samego
  klienta, odziedziczony tylko do odczytu przez każdą jego Nazwę 2) oraz taki sam
  podział `name2_id` w `client_nodes`, dzięki czemu każda Nazwa 2 może mieć własne
  pliki, niezależne od drzewa plików samego klienta, oraz nowa rola załącznika
  `"drawing"` (obok `pdf`/`step`/`cad`) dla rysunku SolidWorks (.SLDDRW) wgrywanego
  obok własnego pliku CAD Części/Złożenia; dalej Nazwa 2 klienta przy projekcie, zamykanie
  projektów, numer rewizji przy załącznikach, prowadzący projekt po stronie klienta, weryfikacja
  klienta, dokumenty projektu, ustawienia numeracji (cyfry, nazwa w nazwie rekordu), rola
  obrazka modelu, obróbki, języki dokumentacji i tłumaczenia, imiona i nazwiska użytkowników,
  dane firmy, etykiety w dokumentach, tokeny makr, haszowane tokeny sesji, historia zmian
  elementu, reguły uploadu, układ arkusza PDF, (081) każda wersja pliku CAD, jaką miał
  element, i (082, 083) osoby po stronie klienta w projekcie z ich rolami, jedna osoba może mieć kilka, oraz (084) strona firmy: prowadzący projekt spośród użytkowników, zespół z rolami i osoby przypisane do złożeń. Od migracji 027 pliki z tego folderu są wbudowane
  w program (embedded resources) i stosowane **automatycznie przy każdym starcie** — zob.
  `MigrationRunner.cs` i "Jak uruchomić" niżej — nie trzeba ich już odpalać ręcznie przez psql.
- **`EasyPDM.Api/`** — ASP.NET Core (minimal API, Npgsql bez ORM), endpointy podzielone
  po funkcjach w `Endpoints/` — pełna lista niżej w "Endpointy API". Serwuje też zbudowany
  frontend ze swojego `wwwroot/`. Własny `FileLoggerProvider` (bez dodatkowego pakietu NuGet)
  zapisuje logi programu do `logs/` (rotacja dzienna, 30 dni retencji), widoczne w
  Ustawienia → Logi.
- **`EasyPDM.Web/`** — frontend: React 19 + Vite + TypeScript + Tailwind v4 + shadcn/ui
  (komponenty na bazie Base UI, styl „base-nova”), i18n (pl/en/de), motyw jasny/ciemny.
- **`EasyPDM.Api.Tests/`** — testy integracyjne (xUnit + `WebApplicationFactory`),
  uruchamiają CAŁĄ aplikację przeciwko prawdziwemu PostgreSQL (osobny schemat `pdm_test` w
  tej samej bazie, zerowany przed każdą klasą testową). Lokalnie: `dotnet test
  EasyPDM.Api.Tests` (connection string domyślnie wskazuje na lokalny `pdm`/`pdm_user` —
  nadpisywalny zmienną `EASYPDM_TEST_CONNECTION_STRING`, tak jak w CI).
- **FreeCAD** — od 0.9 we własnym repozytorium, [pawelcel/EasyPDM-FreeCAD-Addon](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon): środowisko pracy EasyPDM, którego Upload i Download — do 0.9 makra FreeCAD — to (`upload.py`: element wybrany w przeglądarce, wysyłka ze STEP/PDF/podglądem, zmiana nazwy na nazwę rekordu, arkusz rysunku; `download.py`: element z całym drzewem komponentów, otwarty), plus Zaloguj (zatwierdzane w przeglądarce), Wyloguj, blokada, panel dokumentu i sprawdzanie nieaktualnych komponentów; stąd część tego dokumentu nadal mówi o „makrze FreeCAD”. Jego `tools/build_templates.py` to jedyne źródło arkusza rysunku i zapisuje też `EasyPDMSheetFormat.bas` w EasyPDM-SolidWorks-Addon. Sprawdzone na żywym FreeCAD 1.1.
- **SolidWorks** — we własnym repozytorium, [pawelcel/EasyPDM-SolidWorks-Addon](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon) (wydzielone z `EasyPDM.SolidWorks/` po 0.9.0): makra VBA `EasyPDMUpload.bas`/`EasyPDMDownload.bas`, sprawdzone na żywym SolidWorks 2024 i 2026, `EasyPDMSheetFormat.bas` do arkusza rysunku oraz dodatek COM dla .NET Framework z zakładką EasyPDM, który uruchamia skompilowane makra i dokłada własny panel dokumentu, blokowanie i sprawdzanie nieaktualnych komponentów.
- **`EasyPDM.Inventor/`** — odpowiednik dla Autodesk Inventor (makra VBA `EasyPDMUpload.bas`/`EasyPDMDownload.bas`), port makr SolidWorks; sprawdzony na żywym Inventorze. Bez arkusza rysunku. Nie jest dalej rozwijany, bo nie ma już licencji Inventora do testów; utrzymywany tak, żeby działał z API serwera.
- **SolidCraft** — we własnym repozytorium, [pawelcel/EasyPDM-SolidCraft-Addon](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon) (wydzielone z `EasyPDM.SolidCraft/` i `EasyPDM.Companion/` po 0.9.0): wtyczka (Rust → komponent WebAssembly), której pozycje menu tylko zapisują zlecenia do folderu wymiany, bo wtyczki SolidCraft nie mają sieci, oraz pomocnik na stanowisku CAD, który je obsługuje przez API tego serwera, tak jak makra.
- **`Dockerfile`/`Dockerfile.postgres`/`docker-compose.yml`/`install-easypdm-docker.sh`**,
  **`install-easypdm-linux.sh`/`uninstall-easypdm-linux.sh`** i **`packaging/windows/`**
  (instalator `.exe`, Inno Setup) — trzy ścieżki wdrożenia bez ręcznego składania z osobna
  backendu/frontendu/bazy, zob. "Jak uruchomić" niżej.
- **`.github/workflows/`** — osiem workflowów CI, wszystkie uruchamialne też ręcznie
  (`workflow_dispatch`) albo przez `gh workflow run <plik>`:
  - `build.yml` — przy każdym pushu/PR: build backendu + testy integracyjne
    (`EasyPDM.Api.Tests`, przeciwko usłudze `postgres` w CI) i typy/lint/build frontendu.
  - `build-windows-installer.yml` — buduje `EasyPDM_Windows_v<wersja>.exe` (zob. wyżej) i dodatkowo
    **realnie go instaluje** na windowsowym runnerze (PostgreSQL przez Chocolatey,
    `/VERYSILENT`), sprawdzając dwukrotnie (świeża instalacja + symulacja aktualizacji), że
    usługa startuje i serwer odpowiada — jedyny sposób, żeby to sprawdzić bez posiadania
    fizycznego/wirtualnego Windows. Zadeklarowany też jako reużywalny `workflow_call` (zob.
    `create-release-draft.yml` niżej).
  - `build-linux-package.yml` — buduje `EasyPDM-Linux-x64_v<wersja>.tar.gz` (self-contained
    backend + zbudowany frontend + skrypty instalacyjne + `db/schema.sql`) i realnie instaluje
    go na czystym runnerze Ubuntu, żeby sprawdzić, że usługa startuje. Też zadeklarowany jako
    reużywalny `workflow_call`.
  - `test-linux-installer.yml` — uruchamia `install-easypdm-linux.sh` naprawdę na czystym
    Ubuntu (świeża instalacja, "aktualizacja", `uninstall-easypdm-linux.sh`), czego lokalne
    środowisko deweloperskie (bez hasła do `sudo` w tej sesji) nie pozwalało zrobić.
  - `publish-docker-image.yml` — buduje i publikuje obrazy `api` i `postgres` (ten drugi
    z wbudowanym `db/schema.sql`) do GitHub Container Registry (`ghcr.io/pawelcel/easypdm-api`,
    `ghcr.io/pawelcel/easypdm-postgres`) z tagiem `:edge` (+ SHA commita) przy każdym pushu
    dotykającym kodu serwera — do sprawdzenia najnowszego stanu `main` przed wydaniem, zob.
    "Docker" niżej.
  - `publish-docker-release.yml` — te same dwa obrazy, ale tylko przy wypchnięciu taga
    wersji (`v*`); to jedyny workflow aktualizujący `:latest` (to, co realnie ściąga
    `docker-compose.yml`), plus pasujący tag `:vX.Y.Z`. Zob. "Docker" niżej.
  - `create-release-draft.yml` — też przy wypchnięciu taga wersji (`v*`), niezależnie od
    `publish-docker-release.yml`: najpierw sprawdza, czy `MyAppVersion` (`EasyPDM.iss`) i
    `APP_VERSION` (`version.ts`) faktycznie zgadzają się z tagiem (inaczej od razu przerywa),
    potem woła `build-windows-installer.yml`/`build-linux-package.yml` jako reużywalne
    workflowy i tworzy **szkic** (draft) Release'a na GitHubie z dołączonymi obydwoma
    instalatorami i makrami Inventora (integracje FreeCAD, SolidWorks i SolidCraft wychodzą
    z własnych repozytoriów) oraz notatkami wyciągniętymi z pasującej sekcji `## [X.Y]` w `CHANGELOG.md`.
    Świadomie nigdy nie publikuje go automatycznie — ktoś musi przejrzeć szkic i kliknąć
    "Publish release".
  - `reset-demo-db.yml` — codziennie o 02:00 UTC (albo ręcznie): czyści bazę publicznego dema
    (Neon) i restartuje aplikację dema (Deploy Hook z Render), żeby odtworzyła konto
    `admin`/`admin` i przykładowy projekt jak przy pierwszym starcie. Wymaga sekretów repo
    `RESET_PSQL_URL` i `RENDER_DEPLOY_HOOK_URL`.

### Model danych — elementy i struktura

Cztery typy elementów (`item_type`): **Folder** (czysty kontener), **Część**/**Złożenie**
(mają numer z globalnej sekwencji, status, rewizję i właściciela), **Inny plik** (dowolny
plik bez struktury pod sobą). Struktura drzewa/BOM-u to osobna tabela `item_relations`
(`parent_id`, `child_id`, `quantity`, `position`) — pozwala tej samej Części/Złożeniu być
współdzielonym komponentem w wielu złożeniach/projektach jednocześnie.

Foldery i Pliki są współdzielone tak samo: „Istniejący element” w oknie dodawania pokazuje pod Folderem albo w korzeniu projektu każdy folder i plik w bazie (pod Złożeniem tylko Części i Złożenia, bo BOM nic innego nie trzyma), dodanie dokłada tylko relację, a folder wstawiany do własnego poddrzewa odrzuca ta sama kontrola cyklu, która pilnuje złożeń. `hasParent` w `GET /api/items` odróżnia element korzenia ukryty przez „Usuń ze struktury” od pokazanego wewnątrz folderu.

Element bez projektu bierze projekt ze struktury. Gdy `POST /items/{id}/children` podpina element bez projektu pod element z projektem, dziecko — i każdy element bez projektu pod nim — dostaje ten projekt z `show_in_tree = false`, więc widać je jako pozycję BOM, a nie dodatkowo luzem w korzeniu. `PATCH /project` robi to samo z zawartością bez projektu przenoszonego elementu — folder wstawiony z powrotem po „Usuń ze struktury” przynosi swoje pliki i podfoldery. Elementy z własnym projektem go zachowują, więc część współdzielona między projektami nigdy nie jest przenoszona. Dzięki temu makra CAD tworzą komponenty złożenia w ogóle bez projektu (`component: true` w prośbie CAD chowa w formularzu wybór projektu i rodzica): o miejscu decyduje drzewo z CAD-a, a projekt elementu głównego dociera do nich przy podpinaniu.

Co wolno dodać pod czym (wymuszane i backendowo, i we froncie):

| Rodzic | Dozwolone dzieci |
|---|---|
| Projekt / Folder | wszystko (Folder, Część, Złożenie, Plik) |
| Złożenie | tylko Część i Złożenie (BOM) |
| Część / Plik | nic — to liście struktury |

Usuwanie elementu ma dwa tryby: **„Usuń ze struktury”** (odpina relację / chowa korzeń,
rekord zostaje) i **„Usuń całkowicie”** (tylko administrator). Ten drugi schodzi w dół
**wyłącznie przez Foldery** — Folder swoją zawartość *posiada*, więc usuwa się razem z nią,
natomiast Złożenie swoich komponentów tylko *używa* (relacja BOM znaczy „wchodzi w skład”,
nie „należy do”), więc usunięcie Złożenia kasuje TYLKO ten jeden rekord, a komponenty
zostają, tracąc jedynie tę jedną relację. Część/Złożenie to samodzielny byt katalogowy
(własny numer, rewizje, historia, właściciel, załączniki) i może wejść w skład dowolnego
innego złożenia także później, więc nigdy nie jest kasowane jako efekt uboczny usunięcia
złożenia, w którym akurat było użyte. Wewnątrz usuwanego poddrzewa Folderów przeżywa
dodatkowo wszystko, co ma rodzica także poza nim (zob. `survivors` w `RecycleBin.cs`).

Całkowite usunięcie kasuje też **pliki elementu z magazynu**, nie tylko jego wiersze.
`ON DELETE CASCADE` czyści bazę, ale dysku nie rusza, więc endpoint zbiera wszystkie ścieżki
*przed* `DELETE`: własny plik elementu, całą zawartość `item_attachments` (plik CAD, rysunek,
PDF, STEP, zrzut podglądu, zwykłe załączniki) oraz załączniki wiszące przy jego weryfikacjach
klienta — te leżą we własnej tabeli, kluczowanej weryfikacją, a nie elementem, i właśnie
dlatego zostały najpierw przeoczone i zostawały na dysku, bez żadnego wiersza, po którym dałoby
się je odnaleźć. Usunięcie Projektu robi to samo z `project_attachments`, już po zatwierdzeniu
transakcji, żeby nieudane usunięcie nie zabrało plików projektu, który nadal istnieje.

**Kosz** (migracja 089, `RecycleBin.cs`). Przy włączonym koszu „Usuń całkowicie” już nie
kasuje: ten sam zestaw elementów trafia do kosza jako jedno usunięcie (wiersz
`recycle_bin_batches`; elementy noszą jego id w `deleted_batch`, razem z
`deleted_at`/`deleted_by`), a administrator przywraca go dokładnie albo usuwa na dobre w
Ustawieniach → Kosz. Po `system_state.recycle_bin_days` (domyślnie 30)
`RecycleBinPurgeService` usuwa go na dobre — sprawdza przy starcie i co godzinę; to
ostateczne usunięcie jest tym opisanym wyżej, razem z plikami. 0 dni wyłącza kosz i
usuwanie kasuje od razu, jak dawniej; to, co już jest w koszu, zostaje wtedy, dopóki
administrator go nie opróżni albo nie przywróci.

Tabela nazywa się `items_all`, a `items` to widok elementów spoza kosza — automatycznie
aktualizowalny, więc każde istniejące zapytanie dalej czyta i pisze `items`
(INSERT/UPDATE/DELETE/RETURNING/FOR UPDATE przechodzą do tabeli z jej wartościami
domyślnymi) i po prostu przestaje widzieć elementy w koszu. Powiązania struktury elementów
w koszu przenoszone są z `item_relations` do `recycle_bin_relations`, więc drzewa, BOM-y,
„gdzie użyty” i korzenie zachowują się jak po prawdziwym usunięciu, bez filtra
gdziekolwiek; cała reszta (załączniki, historia, tagi, osoby, pliki) zostaje na miejscu i
dlatego przywrócenie jest dokładne. Przywrócenie odkłada każde powiązanie tam, gdzie oba
końce znów istnieją, na kolejną wolną pozycję, jeśli dawna została w międzyczasie zajęta;
powiązanie z elementem wciąż w koszu z innego usunięcia przechodzi do tamtego usunięcia i
wraca razem z nim. `items_all` świadomie czytają tylko trzy miejsca: cofanie numeracji
(element w koszu nadal ma swój numer — błąd zdublowanych numerów we wcześniejszym PR z
koszem), przenoszenie magazynu (`StoragePaths.FileTables`, żeby pliki elementów w koszu
przenosiły się też — jego drugi błąd) i czyszczenie bazy.

Migracja zmieniająca kolumny elementów musi wykonać `ALTER TABLE items_all` i utworzyć
widok na nowo: `SELECT *` w widoku rozwija się raz, przy tworzeniu. Baza utworzona z
`db/schema.sql` odtwarza migracje po 046, więc 055 i 056 zmieniają tę z
`items`/`items_all`, która jest tabelą.

Część/Złożenie da się też **zduplikować** (kopia dostaje nowy numer, świeży status i
właściciela) — z poziomu drzewka kopia ląduje zaraz pod oryginałem.

Sam Projekt też da się usunąć (`DELETE /api/projects/{id}`, tylko administrator) — NIE
usuwa to jego elementów: `project_id` ustawia się na `NULL` u wszystkich (bez kaskady), więc
Części/Złożenia przetrwają z plikami, załącznikami, tagami, historią i relacjami BOM
nienaruszonymi, dostępne później wyłącznie przez "Cała baza". Chroni to też elementy
współdzielone w BOM-ie innego projektu przez `item_relations` — usunięcie macierzystego
projektu nie psuje już struktury tego innego projektu.

Część ma cztery **rodzaje** (`properties.rodzaj`), każdy z innym zestawem pól i inną ikoną
w drzewku: **Wykonywana** (Materiał, Cena, Dodatkowe informacje), **Zakupowa** (Producent,
Seria/Typ, Podtyp, Numer zamówieniowy 1/2, Cena, Dodatkowe informacje), **Normalia**
(Materiał, Norma, Dodatkowe informacje), **Klienta** (Klient, Nazwa 2, Dodatkowe informacje).
**Masa** (`properties.mass`) to jedno pole nad nimi, wspólne dla każdego rodzaju i dla
Złożeń; wypełniają ją integracje CAD przy wysyłce, a zmiana rodzaju jej nie rusza.

Złożenie ma trzy własne rodzaje w tym samym `properties.rodzaj`: **Wykonywane**,
**Zakupowe** (Producent, Seria/Typ, Podtyp) i **Klienta** (Klient). Napisy są CELOWO inne niż dla Części
("Zakupowe" vs "Zakupowa"), bo ta sama wartość jest kluczem prefiksu numeracji — jedynym
wspólnym napisem jest "Klienta", które i prefiks ma wspólny. Poza polami swojego rodzaju
Złożenie ma Masę i Dodatkowe informacje, jak Część. Generyczny edytor klucz–wartość pokazuje
się tylko przy złożeniu, które ma już własne klucze (wpisane w ten edytor w starszej wersji),
żeby ich nie schować; można je tam dalej poprawić albo usunąć. Złożenia
sprzed tej wersji nie mają rodzaju i pokazują podpowiedź, żeby go wybrać.

**Klient** (`properties.client`, tabela `clients`) — dla rodzaju Klienta, Część lub
Złożenie, wybierany z katalogu Klientów (zakładka Klienci) tym samym wzorcem co
Producent/Materiał: powiązanie po nazwie, nie klucz obcy. Obok niego **Nazwa 2**
(`properties.clientName2`) — jedna z drugich nazw/wariantów handlowych TEGO klienta z
katalogu (tabela `client_name2`, relacja 1:N do klienta — jeden klient może mieć ich kilka,
np. różne spółki-córki handlujące pod tą samą nazwą główną, nie kolumna 1:1) —
zablokowana, dopóki nie wybrano klienta; lista opcji zawiera wszystkie Nazwy 2 tego
klienta, pustą gdy nie ma żadnej. Zmiana klienta czyści wcześniej wybraną Nazwę 2. Sama
lista po lewej w zakładce Klienci to odzwierciedla wprost — płaska tabela Nazwa/Nazwa 2,
jeden wiersz na każdą Nazwę 2 (klient bez żadnej dostaje jeden wiersz z kreską), więc
każdy wariant widać bez wchodzenia w danego klienta, z przyciskiem usuwania od razu przy
wierszu. Pole nazwy w oknie "Dodaj klienta" jest samo pickerem po tym samym katalogu i
jest "dynamiczne": wpisanie/wybranie nazwy, która już istnieje, przełącza je z zakładania
duplikatu klienta na dodanie temu istniejącemu klientowi nowej Nazwy 2 (potwierdzane
jednym "OK" zamiast "Dodaj") — to właśnie chroni przed rozdrobnieniem jednego klienta (np.
"Bosch") na kilka niemal identycznych wpisów w katalogu, zakładanych tylko po to, żeby
zapisać różne warianty Nazwy 2.

Niezależnie od `properties.client` powyżej, **katalog Klientów** (tabela `clients`,
zakładka Klienci) jest samodzielnym bytem pierwszej klasy: nazwa/lokalizacja, lista Nazw 2
(`client_name2`), osoby kontaktowe (`client_contacts`) i własne drzewko dokumentów
(`client_nodes`), np. na normy czy pliki referencyjne, niezależne od `items`/
`item_relations`. Projekt można opcjonalnie powiązać z jednym z nich (`projects.client_id`)
— panel szczegółów tego klienta wypisuje wtedy każdy przypisany do niego Projekt (w
zakresie dostępnym aktualnemu użytkownikowi), z przyciskiem do bezpośredniego przejścia.
Projekt może też opcjonalnie wskazać jedną konkretną Nazwę 2 tego klienta
(`projects.client_name2_id`), wybieraną tuż obok pola Klient we własnym formularzu projektu
— czyszczoną przy zmianie klienta, i zerowaną (nie kasującą projektu), gdy ta Nazwa 2
zostanie później usunięta. Rozwijana lista wyboru projektu i pierwszy wiersz struktury
samego projektu pokazują wtedy "Projekt (Klient, Nazwa 2)", a wszędzie lista projektów jest
sortowana po nazwie klienta, potem Nazwie 2, na końcu po nazwie samego projektu.

Projekt może też wskazywać **Prowadzącego projekt** (`projects.lead_contact_id`) — jedną
konkretną osobę z listy kontaktów tego klienta (`client_contacts`), pokazywaną obok
Klient/Nazwa 2 we własnych właściwościach projektu. Albo kontakt należący bezpośrednio do
klienta, albo kontakt należący dokładnie do tej Nazwy 2, z którą powiązany jest projekt
(nigdy kontakt INNEJ Nazwy 2 tego samego klienta — pilnowane w
`ProjectEndpoints.ValidateLeadContactAsync`, tą samą zasadą "musi faktycznie należeć razem"
co przy `client_name2_id`). Czyszczony przy zmianie klienta lub wybranej Nazwy 2, i zerowany
(nie kasujący projektu), gdy ten kontakt zostanie później usunięty.

Projekt niesie też flagę `closed`, przełączaną przyciskiem we własnych właściwościach.
Zamknięty projekt znika z list "aktywnych" (selektor, "Moje projekty", picker projektu przy
dodawaniu elementu), ale poza tym nic się nie zmienia -- jego elementy nadal są w pełni
wyszukiwalne przez "Cała baza", a ten sam przycisk otwiera go z powrotem.
`GET /api/projects` zawsze zwraca wszystkie projekty niezależnie od `closed` -- każda lista
sama decyduje, czy odfiltrować zamknięte (widok szczegółów projektu, osiągany bezpośrednio po
id, celowo tego nie robi, żeby zamknięty projekt zostawał osiągalny i przełączalny z powrotem
po dotarciu do niego).

**Seria/Typ** (`properties.productType`, tabela `manufacturer_product_types`) i
**Podtyp** (`properties.productSubtype`, tabela `manufacturer_product_subtypes` z kluczem
obcym do serii) tworzą dwupoziomowy katalog per producent (zakładka Producenci).
Powiązanie z elementem jest wyłącznie po nazwie, jak przy producencie i materiale, więc
usunięcie pozycji z katalogu nie zmienia niczego w opisanych już elementach. Cały łańcuch
Producent → Seria/Typ → Podtyp jest kaskadowy w obie strony, ale inaczej w dwóch miejscach,
gdzie się pojawia: we właściwościach elementu (`ProductTypeAndSubtypeFields`,
property-fields.tsx) oba pola są widoczne ZAWSZE, tylko zablokowane, dopóki poziom wyżej
jest pusty (Seria/Typ bez producenta, Podtyp bez serii) — celowo, żeby nie wyglądało, jakby
pole "znikało"; w filtrach "Całej bazie" (`ProductTypeFilterSelect`/
`ProductSubtypeFilterSelect`) filtr niższego poziomu pojawia się dopiero, gdy wyższy jest
ustawiony. W obu miejscach zmiana wyższego poziomu (albo, w filtrach, cofnięcie go)
czyści/chowa niższe. Podtyp jest opcjonalny — seria bez podtypów zwyczajnie ma pustą listę
do wyboru.

Część/Złożenie mają maszynę stanów: `w_pracy → sprawdzany → (w_pracy | wydany) → w_pracy`,
a z `wydany` dodatkowo `→ anulowana → w_pracy` (powrót z `wydany` LUB `anulowana` podnosi
numer rewizji, z opcjonalnym komentarzem do rewizji). `anulowana` wybieralna WYŁĄCZNIE z
`wydany` — element musiał zostać wydany, zanim okazał się zbędny. Złożenie z anulowanym
elementem gdziekolwiek w BOM-ie (rekurencyjnie, na dowolnej głębokości —
`FindCancelledDescendantLabelsAsync` w `ItemEndpoints.cs`, ten sam wzorzec CTE co
`BomEndpoints.FetchBomRowsAsync`) nie może samo przejść na `wydany`; `PATCH /status`
odrzuca to z 400 wymieniającym anulowane elementy, co ląduje wprost w oknie potwierdzenia
zmiany statusu na froncie (`StatusControl`) bez osobnego dialogu. `anulowana`, tak samo
jak `wydany`, zawsze jest bez właściciela — `/lock`/`/release` odrzucają obie te wartości
statusu identycznie. Poza statusem `w_pracy` edycja nazwy/właściwości jest zablokowana —
wyjątek: cena/waluta/typ ceny zawsze edytowalne. Ikonka elementu w drzewku/liście jest
czerwona dla statusu `anulowana` (`STATUS_ICON_COLOR` w `item-visuals.ts`). Na dole panelu
właściwości Części/Złożenia pokazuje się
**Historia**: kiedy i kto utworzył element, każda zmiana statusu (kiedy/kto/z-na), każda
rewizja z komentarzem (kiedy/kto/opis), każde dodanie/usunięcie załącznika
(kiedy/kto/nazwa pliku) i każde zablokowanie/zwolnienie właściciela (kiedy/kto), połączone
w jedną chronologiczną listę.

**Właściciel i blokada** (`owner_id`/`owner_locked`) — niezależne od statusu. Twórca
Części/Złożenia staje się od razu jej właścicielem i element jest zablokowany: dopóki trwa
blokada, tylko właściciel może go edytować (właściwości, nazwa, widoczność, przeniesienie
do innego projektu, załączniki, struktura BOM pod nim) — **nawet administrator jej nie
omija**. Każdy może zablokować zwolniony element, stając się jego nowym właścicielem;
zwolnienie może wykonać tylko aktualny właściciel — **z wyjątkiem administratora, który
może też przejąć (`POST /lock`) albo wymusić zwolnienie (`POST /release`) cudzej blokady,
oraz zmienić status zablokowanego elementu (`PATCH /status`) niezależnie od tego, kto jest
właścicielem** — na wypadek np. nieobecności pracownika. Element w statusie `wydany`
zawsze jest zwolniony i bez właściciela — nie da się go zablokować. W drzewku pokazuje to
ikona kłódki: zielona (zablokowane przez Ciebie), żółta (przez kogoś innego), otwarta
(zwolnione).

BOM złożenia pokazuje: L.p. (edytowalne wpisaniem liczby całkowitej — musi być unikalna
w tym BOM-ie — albo przeciągnięciem wiersza), Nazwa, Ilość, Materiał, Obróbka, Norma, Producent,
Seria/Typ, Podtyp, Numer zamówieniowy 1/2 (brakujące pola jako „-”), razem z zagłębionymi elementami (części
zagnieżdżonych złożeń, L.p. w formie `2.1`). Eksport do CSV w dwóch wariantach: pełny
(każde wystąpienie osobno) i zsumowany (ten sam komponent użyty kilka razy w różnych
miejscach — jeden wiersz z łączną, rozwiniętą przez cały łańcuch ilością).

Dostępny jest też widok odwrotny (`GET /api/items/{id}/used-in`) — każde złożenie, na
dowolnej głębokości i w dowolnym projekcie, które zawiera dany element, pokazywane na
panelu szczegółów elementu nad Historią.

Załączniki (`item_attachments`) to osobny mechanizm od struktury — dowolny plik (np. CAD)
można dopiąć do Części/Złożenia/Pliku z panelu właściwości; nie da się ich dodać ani usunąć
przez drzewko po lewej. Z poziomu Projektu/Złożenia/Części da się pobrać **dokumentację** —
ZIP zebrany ze wszystkich załączników w danym zakresie (cały projekt albo dane
Złożenie/Część razem z poddrzewem), z wyborem, które rozszerzenia plików uwzględnić.

Dedykowane role są dwojakie. `pdf`, `step`, `image` i `mesh` mają jedno miejsce: nowy plik zastępuje poprzedni. `cad` i `drawing` się kumulują, żeby zostały wcześniejsze rewizje — ale makra nazywają pliki `nazwa rekordu.REWIZJA.rozszerzenie`, więc ta sama nazwa pliku na tym samym elemencie to ta sama rewizja wysłana ponownie i ten wiersz jest zastępowany, a nie dokładany drugi (`ReplaceExistingRoleAttachmentAsync`). Stary plik jest kasowany tylko wtedy, gdy nie jest ścieżką nowego wiersza, bo `/register` przy wspólnym magazynie najpierw kopiuje nowy plik w to samo miejsce. Wcześniej każda ponowna wysyłka części w pracy dokładała wiersz, a przy wspólnym magazynie wszystkie wskazywały jeden plik, więc usunięcie któregokolwiek kasowało go spod pozostałych.

Dodatek FreeCAD zawsze wysyła plik przez HTTP. Ścieżka z `GET /api/config` nie dowodzi, że klient i serwer widzą ten sam dysk: przy FreeCAD-zie na Windowsie i serwerze w Dockerze `os.makedirs` zakładało lokalny `C:\data\storage`, kopia trafiała tam, a `/register` kończył się błędem; gdy wpis już istniał, ponowna wysyłka meldowała sukces, choć nic nie wysłała. Makra SolidWorks i Inventor nadal próbują najpierw `/register`, ale tworzą tylko ostatni poziom folderu, więc katalog magazynu, którego nie ma u klienta, kieruje je na HTTP. Makro SolidWorks po skopiowaniu pliku o tej samej nazwie na stary rejestruje go ponownie, ze znacznikiem wersji (`contentVersion`, zob. `POST /api/items/cad-versions`), żeby serwer zapisał nowy plik; serwer starszy niż 0.7 tego odmawia i kopia zostaje wtedy jak jest.

Numer elementu (`item_number`) pochodzi z jednej, globalnej sekwencji PostgreSQL —
usunięcie elementu NIE zwalnia jego numeru automatycznie (standardowe zachowanie
sekwencji). Administrator może ręcznie cofnąć sekwencję do wskazanego numeru (Ustawienia
→ Numeracja) — działa tylko, gdy żaden istniejący element nie ma już takiego numeru lub
wyższego, więc pozwala odzyskać "ogon" numeracji po usuniętych elementach testowych bez
ryzyka kolizji.

To, co widzi użytkownik, to ten numer ubrany w trzy rzeczy, wszystkie trzymane **na
elemencie** i zamrażane przy jego tworzeniu: literowy prefiks rodzaju (`item_number_prefix`,
z `item_number_prefixes`), minimalną szerokość dopełnienia zerami (`item_number_digits`) oraz
to, czy nazwa samego elementu w ogóle dochodzi w nawiasie (`item_number_with_name`) — dwa
ostatnie z `system_state`. Zmiana któregokolwiek ustawienia dotyczy więc wyłącznie elementów
tworzonych później. To nie jest ostrożność dla samej ostrożności: makra CAD budują
z tego numeru nazwę pliku, więc nazwa ta żyje na dysku i w `item_attachments`, gdzie nic jej
wstecz nie przepisze. `ItemNumbering.Label` składa te trzy części w jednym miejscu, a API
podaje wynik jako `itemNumberLabel` obok `itemNumber`/`itemNumberPrefix` — tym samym wzorcem
co `revisionLabel`, żeby frontend i integracje CAD nigdy nie składały tego same (i nigdy się
nie rozjechały).

Jedyny wyjątek to pomyłka złapana wcześnie: zmiana rodzaju Części/Złożenia przelicza prefiks
dopóty, dopóki element nie ma załącznika w żadnym z wyróżnionych pól (`preview_role`
= `cad`, `drawing`, `pdf`, `step`, `image`, `mesh`). To są pliki, których nazwy makra wyprowadzają z numeru;
zwykłe załączniki zachowują własne nazwy i niczego nie blokują. Gdy wyróżnione pole jest już
zajęte, `PATCH /properties` ODRZUCA zmianę rodzaju, zamiast przyjąć ją ze starym prefiksem, a
obiekt elementu niesie `kindLocked`, żeby interfejs mógł wyszarzyć przyciski. Odrzucana jest
wyłącznie rzeczywista zmiana — ponowne przysłanie tego samego rodzaju przechodzi. Sam numer
nie zmienia się nigdy.

Nazwa elementu podlega tej samej zasadzie, bo jest częścią nazwy rekordu, a więc i nazwy pliku: `C0005(płyta).A.sldprt`. `PATCH /name` odrzuca rzeczywistą zmianę, gdy któreś wyróżnione pole jest zajęte, a obiekt elementu niesie `nameLocked`. Wyjątkiem jest element zamrożony bez nazwy w nazwie rekordu (`item_number_with_name = false`, `C0005.A.sldprt`): tam nazwa nie trafia do pliku, więc zostaje edytowalna.

Pełna nazwa elementu — jego **nazwa rekordu**, składana raz przez `ItemNumbering.RecordName`
i podawana jako `recordName` — to `prefiks + dopełniony numer` i zaraz za nim nazwa w
nawiasie: `C0001(płyta)`, albo samo `C0001` przy wyłączonej nazwie. Dla pliku na dysku
dochodzi jeszcze litera rewizji i rozszerzenie: `C0001(płyta).A.sldprt`. Dopasowywanie nazw w
każdym makrze traktuje i nazwę w nawiasie, i spację, z którą powstawały starsze pliki, jako
opcjonalne — rozpoznaje więc pliki zapisane pod każdą wcześniejszą konwencją.

Ponieważ nazwy może w nazwie pliku nie być, oba makra VBA zapisują ją dodatkowo jako
właściwość dokumentu `EasyPDM_Name`, obok trzymanych tam już właściwości powiązania — wtedy
to jedyne miejsce w dokumencie, gdzie nazwa w ogóle występuje, i stamtąd mogą ją wciągnąć
szablony rysunku. Oba zapisują też `EasyPDM-Mass` i `EasyPDM_Material`, a tuż po zapisie
odczytują je z powrotem i jednym PATCH-em wpisują do właściwości `mass`/`material` elementu.

W SolidWorksie żadna z tych dwóch nie trzyma wartości, tylko wyrażenie —
`"SW-Mass@@Default@<nazwa pliku>"` i `"SW-Material@@Default@<nazwa pliku>"` — które SolidWorks
rozwiązuje przy przebudowie/zapisie, więc obie same nadążają za modelem; makro odczytuje
wartość *rozwiązaną*. Otaczające cudzysłowy są CZĘŚCIĄ WARTOŚCI, a nie zapisem: bez nich
SolidWorks zostawia tekst w spokoju i nigdy go nie wylicza. Wartość, która wraca wciąż
wyglądając jak wyrażenie (nierozwiązana, np. Część bez przypisanego materiału), trafia do logu
i jest odrzucana zamiast wysyłana — tak właśnie `SW-Material@@Default@C0014.A.SLDPRT` trafił
raz do pola materiału elementu. Inventor nie ma odpowiednika takiego wyrażenia, więc tam
obie trzymają
migawkę odczytaną z `ComponentDefinition` w chwili wysyłki i odświeżają się dopiero przy
kolejnej. Rysunki są pomijane w całości, materiał zapisywany wyłącznie dla Części (złożenie
nie ma własnego), a masa pusta albo niebędąca zwykłą liczbą trafia do logu i jest pomijana —
najpierw normalizowana do cyfr i jednej kropki dziesiętnej, bo bywa z jednostką i przecinkiem
dziesiętnym.

FreeCAD nie przechowuje żadnej z nich, więc jego dodatek liczy obie przy wysyłce i wysyła je od razu do `PATCH /properties`, bez właściwości dokumentu po drodze (`part_material_and_mass`). Patrzy tylko na końcowe bryły części — widoczne obiekty `Part::Feature`, których nie zużywa żaden inny `Part::Feature` i które mają objętość — więc szkice, cechy pośrednie i ukryte bryły pomocnicze się nie liczą. Materiał idzie tylko wtedy, gdy wszystkie te bryły mają ten sam i nie jest to „Default” FreeCAD-a; masa (objętość × gęstość) tylko wtedy, gdy każda bryła ma materiał z gęstością, bo suma częściowa byłaby wiarygodnie wyglądającą złą liczbą. Bardzo mała masa jest zapisywana zwykłymi cyframi, nie jako `1.58e-05`. Złożenia są pomijane, jak w pozostałych dwóch.

FreeCAD pokazuje też nazwy wewnątrz pliku, więc sama zmiana nazwy pliku nie wystarcza: wstawianie komponentu pokazuje etykiety obiektów, a drzewo złożenia etykiety linków, skopiowane z obiektu przy wstawieniu („Body”, potem „Body001”). Dlatego `_label_main_object` nadaje jedynej końcowej bryle części albo najbardziej zewnętrznemu `App::Part`, w którym siedzi, nazwę rekordu bez rewizji, a `_label_links` nadaje linkom złożenia nazwy rekordów ich komponentów. Dokument linkowany uchodzi za plik z PDM, gdy jego etykieta równa się nazwie pliku i zawiera rewizję, bo tę parę ustawia samo makro, więc serwer nie jest potrzebny. Etykieta, która już jest nazwą rekordu albo tą nazwą z numeryczną końcówką FreeCAD-a dla kolejnego egzemplarza, zostaje. Do PDM trafia plik z dysku, więc `_save_local_as_pdm_name` zapisuje dokument także wtedy, gdy ścieżka się nie zmienia; bez tego ponownie wysłane złożenie szło ze starymi etykietami.

Zanim do tego dojdzie, otwierając przeglądarkę w celu utworzenia nowego elementu makro
przekazuje materiał dokumentu w deep-linku (`&material=`), odczytany wprost z API CAD-a, a nie
z `EasyPDM_Material` — w tym momencie nic jeszcze nie zostało zapisane, więc wyrażenie nie
istnieje. `pending-create-ticket.ts` go odbiera, a `AddNodeDialog` pokazuje go w polu Materiał,
dzięki czemu widać go już przy tworzeniu elementu, zamiast żeby pojawiał się sam zaraz po
wysyłce. Duplikat zachowuje właściwości elementu źródłowego: tam wybór był świadomy.

To pole jest wtedy **tylko do odczytu** (`materialLocked`, przekazywane do `MaterialField`):
makro i tak zapisuje materiał na elemencie z `EasyPDM_Material` zaraz po wysyłce, więc wybór
zrobiony tutaj zostałby po chwili nadpisany — i to właśnie dawanie takiego wyboru myliło.
Świadomą zmianę robi się na już utworzonym elemencie, gdzie pole jest normalnie edytowalne.
Materiał duplikatu zostaje edytowalny, bo pochodzi z elementu, który ktoś wskazał. Zablokowany
wariant to zwykły wyłączony `Input`, a nie wyłączony `Combobox`: materiału może jeszcze nie być
w katalogu w chwili otwarcia okna, a `Combobox` nie pokazuje wartości spoza swojej listy.

Materiał, którego katalog jeszcze nie zna, zakłada `MaterialCatalog`
(`INSERT … ON CONFLICT (name) DO NOTHING`, więc dwa makra wysyłające równolegle ten sam nie
mogą się zderzyć), wołany z **obu** ścieżek, którymi materiał może przyjść: `PATCH /properties`
(makro po wysyłce) oraz `POST /nodes` (tworzenie, gdzie materiał pochodzi z okna wypełnionego
przez makro). Dopóki robił to tylko `PATCH`, element utworzony z materiałem z CAD-a nosił
nazwę, której katalog nie miał aż do zakończenia wysyłki. Makra czytają materiał z dokumentu,
a nie z listy wyboru, więc bez tego element miałby materiał, którego nie da się ani wybrać
ponownie, ani użyć jako filtr. Zakładana jest sama nazwa; grupa i podgrupa zostają puste.

**Obróbki** (`processes`, migracje 061 i 062, menu „Obróbka”) to katalog na wzór materiałów: nazwa i opcjonalny opis w każdym języku dokumentacji (zob. niżej) oraz `for_parts`/`for_assemblies`, z czego co najmniej jedno prawdziwe. Nazwy nie są unikalne (062 usunęła indeks `lower(name)` z 061): „Hartowanie” do 50 HRC i „Hartowanie” indukcyjne to jeden proces z dwiema specyfikacjami, a odróżnia je opis. Dlatego Część „Wykonywana” albo Złożenie „Wykonywane” zapisuje wybór w `properties.processes` jako obiekty `{id, name, description}`: identyfikator rozróżnia warianty, a skopiowana nazwa i opis zatrzymują element wydany przy specyfikacji, z którą go wydano, gdy wpis w katalogu się zmieni albo zniknie. Obróbka już wybrana zachowuje swoją kopię; nowo wybrana bierze aktualny tekst z katalogu. Wpisy, których identyfikatora nie ma już w katalogu, zostają widoczne, żeby dało się je odznaczyć, a zwykły napis (format sprzed wariantów) czyta się jako nazwę. Zmiana rodzaju z wykonywanego czyści listę razem z innymi polami tego rodzaju. Wybór to combobox wielokrotnego wyboru, który otwiera się po kliknięciu i filtruje po nazwie i opisie; wybrane pozycje nie są pokazywane w polu jako etykiety, tylko wypisane pod nim zwykłą czcionką, każda z × (Escape, który w trybie wielokrotnym Base UI czyści wybór, jest ignorowany). Widok katalogu filtruje tekstem i tym, czego obróbka dotyczy. Pole nazwy w oknie dodawania podpowiada istniejące obróbki i informuje, że nazwa już jest, nie blokując nowego wariantu. BOM pokazuje obróbki w kolumnie po Materiale, a oba eksporty CSV mają je w ostatniej kolumnie jako `Nazwa (opis)` po przecinku, żeby istniejące kolumny nie zmieniły pozycji. Czyszczenie bazy w Ustawieniach ma katalog obróbek jako osobną kategorię.

**Języki dokumentacji** (`project_languages`, migracja 063, Ustawienia → Język) są
niezależne od języka interfejsu zapisanego w przeglądarce. Skrót to 1–3 litery A–Z —
pilnuje tego CHECK, a API podnosi wpisane litery — bo trafi do nazw pól i kolumn; nazwy są
unikalne bez względu na wielkość liter. Dokładnie jeden wiersz ma `is_default`: częściowy
indeks unikalny nie dopuszcza dwóch, zmiana idzie w jednej transakcji, a domyślnego nie da
się usunąć. Lista startuje z English (domyślny) i Polish.

Projekt (migracja 064) ma `main_language_id` z wartością domyślną przez
`default_project_language_id()`, więc dostaje go każdy INSERT, także projekt startowy. To
migawka: późniejsza zmiana domyślnego języka nie przestawia istniejących projektów.
`multilingual` z `project_language_links` to języki projektu wielojęzycznego, zawsze z
głównym (dokłada go API); jednojęzyczny ma listę pustą. Zapisuje je osobny `PATCH
/api/projects/{id}/languages`, z tego samego powodu co `/closed`. Języka użytego w
projekcie nie da się usunąć (`ON DELETE RESTRICT`, który PostgreSQL zgłasza jako 23001,
zamieniany na 409).

Nazwy i opisy obróbek są w `process_texts`, po wierszu na język. Migracja 065 przeniosła
dawne `processes.name`/`description` do języka domyślnego w chwili migracji i usunęła te
kolumny; ponieważ 061 i 062 zakładają `processes.name`, `db/schema.sql` oznacza je razem z
065 jako zastosowane, żeby świeża instalacja nie wykonywała ich na schemacie bez tej
kolumny. Katalog pokazuje tekst w domyślnym języku albo z innego języka, a `languageId`
mówi z którego; okno dodawania i edycji zapisuje język domyślny, a `PUT
/api/processes/{id}/texts` zastępuje wszystkie języki naraz. Języka, w którym jakaś
obróbka ma jedyną nazwę, nie da się usunąć. Wybrana obróbka kopiuje też `texts` do swojego
wpisu w `properties.processes`, więc panel elementu, BOM i eksporty CSV pokazują ją w
głównym języku projektu, w którym element jest oglądany (dla CSV — projektu elementu, od
którego liczony jest BOM), z zachowaniem zasady migawki; front przekazuje ten język przez
mały kontekst ustawiany przez panel elementu i okno dodawania.

Nazwa elementu jest w głównym języku jego projektu; tłumaczenia trafiają do
`properties.nameTexts` (`{languageId, name}`), więc podlegają zwykłym zasadom właściwości.
`GET /api/item-names?languageId=&itemType=` zbiera nazwy wszystkich części lub złożeń we
wszystkich językach i zwraca te w żądanym języku, z pozostałymi jako tłumaczeniami; okno
dodawania je podpowiada i kopiuje tłumaczenia, gdy wpisana nazwa jest równa podpowiedzi.

**Podpisy w dokumentach** (`document_labels`, migracja 069, Ustawienia → Język) to tekst,
który program wstawia do generowanych dokumentów — na razie nagłówki CSV z BOM-u, później
pola tabelki rysunkowej. Wiersz istnieje tylko dla podpisu zmienionego przez
administratora; w pozostałych `DocumentLabels` bierze tekst wbudowany dla skrótu języka
(PL/EN/DE), a potem angielski, bo języki dokumentacji zakłada się pod dowolnym skrótem.
Zapis pustego tekstu albo równego wbudowanemu usuwa wiersz, więc podpis dalej podąża za
wbudowanym.

Lista dzieci złożenia jest częścią tego, co się wydaje: `POST/DELETE .../children`,
endpointy pozycji i kolejności oraz tworzenie elementu z `parentId` odrzucają rodzica poza
`w_pracy` (`StructureEndpoints.StructureLocked`). Liczy się tylko status rodzica, więc
wydany element dalej może zostać komponentem złożenia w pracy. `GET /api/items` przyjmuje
opcjonalny `limit` (widok całej bazy wysyła 500) i ustawia `X-Truncated: true`, gdy
pasowało więcej; bez niego lista jest pełna, czego oczekują makra i listy wyboru. Migracja
070 dopisuje `texts` z katalogu do obróbek elementów w `w_pracy`, które ich nie miały;
panel elementu pozwala ręcznie odświeżyć obróbkę różniącą się od katalogu.

### Zaznaczanie wielu elementów w drzewie

Wiersze zaznacza się Ctrl (Cmd) + klikiem, obok starszego przycisku „Zaznacz wiele" i jego checkboxów — przycisk zostaje, bo na tablecie nie ma klawisza Ctrl. Ctrl+klik sam włącza tryb zaznaczania: checkboxy i belka akcji istnieją tylko w nim, więc pierwszy taki klik zaznaczałby inaczej coś, czego nie widać.

Zaznaczenie zapamiętuje **rodzica klikniętego wiersza**, nie sam identyfikator elementu. Ten sam element potrafi wisieć w drzewie w kilku miejscach naraz — jako korzeń projektu i pod złożeniem — a „usuń ze struktury" odpina jedno, wskazane miejsce: `removeChild(parent, id)` plus `moveItemToProject(id, null)` dla dziecka albo zgaszenie `showInTree` dla korzenia. Bez rodzica wiersza nie dałoby się powiedzieć, które z tych miejsc miało na myśli zaznaczenie. To dokładnie to, co robi akcja pojedynczego elementu, wykonane dla każdego zaznaczonego wiersza.

Dopóki cokolwiek jest zaznaczone, belki akcji bieżącego elementu i projektu ustępują. Obie są pozycjonowane absolutnie nad belką zaznaczenia i obie niosą przycisk nazwany jak jeden z masowych: obok siebie stały dwa „Usuń ze struktury" — jeden działający na element z podglądu, drugi na całe zaznaczenie — i nic w wyglądzie ich nie odróżniało. Masowy nazywa się przy tym „Usuń zaznaczone ze struktury", spójnie z sąsiednim „Usuń zaznaczone". Gdy element z podglądu był wśród odpinanych, panel wraca na projekt, tak samo jak po pojedynczym odpięciu — sprzątanie „zniknął z drzewa" tego nie łapie, bo rekord dalej istnieje, tylko bez projektu.

### Podgląd modelu to obrazek, a nie renderowany STEP

Box podglądu nad właściwościami elementu pokazuje **zrzut PNG**, który makro CAD robi w chwili
wysyłki i wysyła jako załącznik z `preview_role = 'image'`. Plik STEP eksportuje się i wgrywa
dokładnie jak dotąd (`preview_role = 'step'`) — jest do pobrania, po prostu nie zasila już
wyświetlania.

Kiedyś zasilał. Przeglądarka pobierała STEP, parsowała go przez `occt-import-js` (OpenCascade
skompilowany do WebAssembly), teselowała każdą powierzchnię, puszczała `THREE.EdgesGeometry` po
każdej powstałej bryle i renderowała całość przez three.js. Wszystko po to, żeby otrzymać
**nieruchomy obraz**: jedno `renderer.render()`, bez pętli animacji, bez obracania, bez niczego,
co dałoby się przeciągnąć. Cena była płacona przy każdym otwartym elemencie, przez każdego
użytkownika, i nie zależała od rozmiaru pliku STEP, tylko od złożoności geometrii — plik 40 kB
pełen zaokrągleń i powierzchni swobodnych teseluje się na setki tysięcy trójkątów. Usunięcie
tego zabrało **7,8 MB** z publikowanej paczki, w tym 7,6 MB samego binarnego OpenCascade
`.wasm`, który każda przeglądarka pobierała i kompilowała.

Zrobienie zrzutu wymaga, żeby dokument był **aktywny**: zapis obrazu łapie aktywny widok, a nie
dokument wskazany w wywołaniu, a w trakcie wysyłki złożenia aktywnym dokumentem jest złożenie —
więc każdy komponent dostawał obrazek złożenia, z którego pochodzi. SolidWorks i Inventor
aktywują więc dokument, robią zrzut i aktywują z powrotem poprzedni; FreeCAD potrafi wziąć widok
wskazanego z nazwy dokumentu bez żadnego przełączania, więc tam nic nie rusza się na ekranie.

Z tego, skąd bierze się zrzut, wynikają dwie rzeczy:

- **Nie ma STEP-a, nie ma obrazka.** Makro robi zrzut wewnątrz swojego kroku wysyłki STEP-a,
  więc odznaczenie opcji „eksportuj STEP" zostawia element bez podglądu, a box wprost to mówi
  zamiast pokazywać pustą ramkę.
- **Usunięcie STEP-a kasuje zrzut.** Istnieje on wyłącznie po to, żeby przedstawić ten model,
  więc `DELETE /api/attachments/{id}` na załączniku `step` usuwa też załącznik `image` tego
  elementu (`DeleteRoleAttachmentsAsync`). Bez tego w magazynie zbierałyby się obrazki, których
  nic nie wyświetla i których nie da się powiązać z żadnym modelem.

`image` jest jednoslotowe jak `pdf`/`step` (nie kumuluje się jak `cad`/`drawing`): zrzut
przedstawia bieżącą postać modelu, więc nowa wysyłka zastępuje poprzedni.

Elementy wgrane przed tą zmianą zachowują swój STEP i tracą podgląd do czasu ponownej wysyłki —
nie ma już renderera, do którego można by się cofnąć. To była świadoma decyzja: zostawienie go
oznaczałoby trzymanie tej zależności 7,6 MB dla wszystkich.

STEP/IGES/STL nie są więc już podglądalne nigdzie w aplikacji, łącznie z okienkiem podglądu
załącznika — dostają przycisk pobierania. `previewKindOf` rozpoznaje teraz wyłącznie PDF-y i
obrazy rastrowe.

### Obracanie modelu w 3D: GLB z dodatku CAD

Podglądem zostaje zrzut, ale element może też mieć **lekki plik GLB** (`preview_role = 'mesh'`,
migracja 087), który przeglądarka obraca myszą. Zasada z poprzedniej sekcji obowiązuje: przeglądarka
nigdy nie czyta STEP-a. Dodatek CAD, który ma model otwarty i już stesselowany, zapisuje GLB przy
wysyłce obok STEP-a i zrzutu — companion SolidCraft własnym eksportem glTF SolidCraft, dodatek
FreeCAD przez `glb.py` z tego samego połączonego kształtu co STEP (każda ściana teselowana osobno,
więc ściany są gładkie, a krawędzie ostre).

- **Jak `image`:** jedno miejsce, zastępowany nową wysyłką, kasowany razem ze STEP-em, niewidoczny
  na listach załączników. Przyjmowany wyłącznie `.glb`. Serwer z listą dozwolonych typów musi mieć
  na niej `.glb` (jest wśród podpowiedzi dla CAD); dodatki traktują odmowę jako „brak widoku 3D” i
  kończą wysyłkę.
- **STL jest zamieniany** (`StlToGlb.cs`) dla programów CAD, które zapisują STL, ale nie glTF (makro SolidWorks): binarny lub tekstowy, wierzchołki zgrzewane po położeniu, a normalne uśredniane w obrębie 30° przy każdym narożniku, więc zakrzywione ściany są gładkie, a krawędzie ostre; zapisywany pod nazwą `.glb`. STL traktowany jako Y do góry, jak zapisuje go SolidWorks.
- **Zmniejszany raz, na serwerze** (`GlbQuantizer.cs`): pozycje 16-bitowo w sześcianie
  otaczającym każdą siatkę, normalne 8-bitowo (`KHR_mesh_quantization`, three.js czyta to bez
  dekodera), indeksy 16-bitowo, gdy się mieszczą. Powrót z sześcianu trafia do nowego węzła
  potomnego, bo transformacja węzła przesuwa też jego dzieci. Czego nie rozumie w pełni, zostawia
  tak, jak przyszło, i nigdy nie przerywa przez to wysyłki. Pobranie siatki idzie przez gzip; GLB
  z SolidCraft o wadze 111 kB zajmuje na dysku 57 kB i przesyła się jako 37 kB.
- **Przeglądarka** (`model-viewer.tsx`) to doładowywany kawałek three.js, ok. 170 kB po gzip,
  ładowany dopiero po kliknięciu „Obracaj w 3D”; przycisk najpierw pokazuje rozmiar pliku. Renderuje
  przy ruchu kamery, nie w pętli, dekoduje GLB skompresowane Draco dekoderem dołączonym do three.js, pobieranym tylko dla takiego pliku, i rysuje krawędzie (powyżej 25°) do 1,5 mln trójkątów. Ustawienia
  → Wygląd pozwalają ją wyłączyć w danej przeglądarce na słabszych komputerach.

### Prośba o formularz bez otwierania karty

Wysyłka złożenia potrzebuje formularza dla każdego nowego komponentu. Dotąd makro otwierało na to osobną kartę, a przed każdą pokazywało natywne okno — nie dla potwierdzenia, lecz dlatego, że ochrona Windows przed kradzieżą fokusu przepuszcza tylko **pierwsze** programowe otwarcie przeglądarki w danym biegu, a każde kolejne otwiera po cichu w tle. Bez kliknięcia pomiędzy formularz pojawiał się w karcie, której nikt nie widział, a `WaitForTicket` czekał na dane, których nie dało się wpisać. Przy złożeniu na czterdzieści części to czterdzieści kliknięć i czterdzieści kart.

Przeglądarka jest już otwarta i już odpytuje serwer, więc żadna nowa karta nie jest potrzebna. Makro zostawia prośbę w `CadRequestStore` (w pamięci, kluczowane użytkownikiem, to samo uzasadnienie co przy `CreateTicketStore`), a otwarta karta podejmuje ją przez `use-cad-requests.ts` i podaje dokładnie temu samemu `PendingTicketBanner` i `AddNodeDialog`, które obsługują bilet z adresu URL. W samym formularzu nic się nie zmieniło.

Prośba jest adresowana do **jednego biegu makra**, nie do konta. CAD generuje identyfikator biegu, przekazuje go przeglądarce w adresie, a karta trzyma go w `sessionStorage` — co przeżywa odświeżenie, ale nie dociera do żadnej innej karty ani do innego komputera. Karta podejmuje prośbę wyłącznie wtedy, gdy identyfikator się zgadza. Kluczowanie samym użytkownikiem zakładało jeden bieg na osobę, a to przestaje być prawdą w chwili, gdy to samo konto jest zalogowane w przeglądarce na drugim komputerze: prośba z jednego komputera trafiała do karty na drugim, która pokazywała formularz komuś zupełnie innemu. Zdarzyło się to w praktyce i to jest powód, dla którego identyfikator istnieje.

Z tego samego wynika, że **pierwszy** komponent biegu nadal otwiera kartę: to otwarcie jest jedynym sposobem, żeby karta na tej maszynie poznała identyfikator biegu, a dopóki żadna go nie zna, makro nie ma komu podać prośby. To pierwsze otwarcie nie pokazuje już okna, bo pierwsze otwarcie przeglądarki w biegu i tak przejmuje fokus — reguła Windows opisana wyżej gryzie dopiero od drugiego. Normalny bieg to więc jedna karta i zero kliknięć, zamiast jednej karty i jednego kliknięcia na komponent.

Dokument główny, wysyłany na końcu, idzie tą samą drogą, bez flagi `component`, więc jego formularz zachowuje wybór projektu i rodzica. Wcześniej za każdym razem budował głęboki link, przez co każda wysyłka złożenia kończyła się drugą kartą tylko dla tego jednego formularza. Pojedyncza część nie ma jeszcze karty swojego biegu, więc otwiera ją jak dotąd. Lista wyboru w tym oknie, tak samo jak przy pobieraniu, jest sortowana w `PendingTicketBanner` od najwyższego numeru; `GET /api/items` zwraca nadal kolejność po nazwie dla ekranów, które na niej polegają.

Gdy karta podejmie prośbę, makro oddaje fokus przez `AppActivate "EasyPDM"`. CAD wychodzi w międzyczasie na wierzch nie bez powodu — dla poprzedniego komponentu zapisywał plik, eksportował STEP i przerysowywał okno graficzne na potrzeby zrzutu — ale teraz potrzebny jest formularz. Działa to, bo Windows pozwala oddać fokus aplikacji, która *aktualnie* go ma: ta sama reguła, która wymuszała klikanie, użyta w drugą stronę. Dopasowanie idzie po początku tytułu okna, więc gdy EasyPDM siedzi w karcie w tle, nic się nie dzieje, a błąd jest połykany — to wygoda, a nie część wysyłki. We FreeCAD problem był odwrotny: niczego nie trzeba było wyciągać, bo karta wychodzi na wierzch sama, gdy podejmie prośbę — fokus odbierało jej dopiero własne okno oczekiwania makra, tworzone chwilę potem, bo Qt aktywuje nowe okno przy tworzeniu. `WA_ShowWithoutActivating` tego nie powstrzymało: pod Wayland o tym, czy nowe okno dostanie fokus, decyduje kompozytor, a nie aplikacja. Okna więc nie ma — FreeCAD czeka tak, jak makra SolidWorks i Inventor zawsze czekały: odpytując serwer z komunikatem na pasku stanu, a `processEvents` utrzymuje interfejs przy życiu. Próba przez `wmctrl`/`xdotool` zostaje jako zapas wyłącznie dla X11.

Ta sama zasada tłumaczy, czemu nawet *pierwsze* otwarcie nie wyciągało przeglądarki. Pod Wayland uruchomiony program dostaje fokus tylko wtedy, gdy uruchamiający przekaże mu token xdg-activation, a Pythonowy `webbrowser.open` po prostu woła `xdg-open` bez żadnego. FreeCAD otwiera teraz adresy przez `QDesktopServices.openUrl` (`open_in_browser`), który od Qt 6.6 sam prosi kompozytor o token w imieniu FreeCAD-a i przekazuje go dalej — ważny w tej chwili, bo użytkownik właśnie uruchomił makro i fokus ma FreeCAD. `webbrowser.open` zostaje jako zapas.

Token pomaga jednak tylko przeglądarce *uruchamianej*. Działająca dostaje adres od krótkiego procesu pośredniczącego i to od niej zależy, czy z tokenu skorzysta — w praktyce zamknięta przeglądarka wychodziła na wierzch, otwarta nie. Dlatego na Linuksie, po otwarciu karty, makro prosi też wprost kompozytor: `_raise_via_kwin` zapisuje mały skrypt KWin, wczytuje go przez DBus (`org.kde.KWin /Scripting`), uruchamia i zdejmuje — tą samą drogą co `kdotool`, na którą Wayland pozwala, bo okno aktywuje sam kompozytor. Próbuje przy pierwszych trzech odpytaniach, bo strona potrzebuje chwili, żeby się załadować i ustawić tytuł, i ani razu więcej, żeby nie wyrywać fokusu komuś, kto świadomie wrócił do FreeCAD-a. Okno jest rozpoznawane po pełnym `<title>` aplikacji na początku tytułu: dopasowanie po samym „EasyPDM” odpadło po sondzie na żywej sesji, gdzie na wierzch wyszedłby projekt Shotcuta o nazwie `EasyPDM2.mlt`. Poza KDE zostaje `wmctrl`/`xdotool` (X11), a na Windowsie nic z tego się nie uruchamia.

Ta sama droga przez KWin działa w drugą stronę w Download dodatku. Jego podsumowanie otwiera się tuż po wyborze elementu w przeglądarce, więc jako okno bez rodzica zostawało schowane za nią. `_show_on_top` najpierw prosi KWin o aktywację okna FreeCAD-a, wskazanego po numerze procesu, a dla FreeCAD-a w piaskownicy, którego pid KWin nie widzi, po klasie okna, i dopiero wtedy otwiera komunikat z głównym oknem jako rodzicem.

Dlatego też aplikacja potrafi zawołać człowieka sama: gdy prośba zostaje podjęta, a karta nie ma fokusu, pokazuje powiadomienie systemowe, którego kliknięcie na nią przełącza. Kliknięcie to jedyny mechanizm, którego nie odrzuca żaden system okien — bo przełącza się sam użytkownik. O zgodę pytamy raz, z przycisku w oknie prośby z makra (przeglądarki odrzucają pytanie bez świeżej interakcji), a karta z fokusem nie pokazuje nic, bo nie ma od czego wołać.

Jednego nie da się założyć: że ktokolwiek patrzy. Przeglądarka może być zamknięta, serwer nieosiągalny. Dlatego makro publikuje prośbę, a potem przez kilka sekund odpytuje `GET /api/cad-requests/taken`; karta oznacza prośbę jako podjętą w chwili, gdy ją przejmuje. Brak sygnału znaczy, że nikogo nie ma — i makro wraca do starej ścieżki, z oknem i nową kartą, zamiast czekać na formularz, którego nikt nie zobaczy. W tej ścieżce awaryjnej okno nadal żyje — przed kartą, którą otwiera, i tylko od drugiego komponentu w górę, czyli tam, gdzie reguła fokusu obowiązuje.

`taken` wraca jako płaskie `1`/`0`, a nie wartość logiczna w zagnieżdżonym obiekcie, bo parsery JSON w makrach VBA mają tylko `JsonGetString` i `JsonGetLong` — płaska liczba to jedyna postać, którą potrafią odczytać bez dokładania im parsera.

### Lista postępu wysyłki i pobierania

Gdy makro CAD wysyła albo pobiera, aplikacja pokazuje po prawej listę plików i odhacza je w trakcie. Stan siedzi w `TransferProgressStore` — w pamięci, bez tabeli, ten sam wybór i to samo uzasadnienie co przy `CreateTicketStore`: żyje sekundy do minut, po fakcie nikomu niepotrzebny, a utrata przy restarcie nic nie kosztuje, bo postęp jest informacją O pracy, a nie jej częścią.

Kluczem jest **użytkownik**, nie identyfikator sesji. Dzięki temu przeglądarka pyta po prostu „co robi moje makro?" (`GET /api/progress`), nie musząc skądkolwiek poznać identyfikatora — działa to też wtedy, gdy kartę otwarto przed uruchomieniem makra. Jeden bieg na osobę w danej chwili to założenie bezpieczne (nikt nie klika „Upload" w dwóch CAD-ach naraz), a nowy bieg po prostu zastępuje poprzedni.

Makro zgłasza **całą listę z góry** i dopiero potem odhacza pozycje. Bez pełnej listy od początku licznik by kłamał: „3 z 3" zamieniałoby się w „3 z 9", gdy znalazłby się kolejny poziom drzewa.

- **Wysyłka** zna listę: `DiscoverComponentTree` przechodzi złożenie, zanim poleci pierwszy plik, a kolejność jest liśćmi do góry, bo rodzic nie może dostać relacji BOM do dziecka, którego jeszcze nie ma w PDM.
- **Pobieranie** nie znało. `DownloadChildrenRecursive` schodzi poziom po poziomie i na starcie nie wie, ile plików będzie — stąd `GET /items/{id}/descendants`: jedno zapytanie rekurencyjne zwracające element i całe jego poddrzewo. Deduplikacja po stronie serwera odpowiada zbiorowi `seen` w makrze, więc część użyta w kilku złożeniach liczy się raz i licznik dochodzi do końca. Lista jest uporządkowana rodzic-przed-dzieckiem, bo w takiej kolejności makro FAKTYCZNIE pobiera; posortowanie inaczej sprawiłoby, że pozycje odhaczałyby się nie po kolei. Przy pobieraniu kolejność i tak nie wpływa na poprawność — wszystkie pliki lądują na dysku, zanim cokolwiek zostanie otwarte.

**Raportowanie postępu nie ma prawa przerwać transferu.** Całość idzie własną, cichą ścieżką HTTP w każdym makrze, a nie przez `ApiPostJson`/`api_post_json`, które rzucają wyjątkiem. Brak połączenia, restart serwera czy starszy serwer bez tych endpointów nie mogą zatrzymać tego, o co użytkownik faktycznie poprosił. Z tego samego powodu serwer na nieznany klucz odpowiada `matched: false`, a nie błędem.

Przeglądarka odpytuje co 1,5 s zwykłym `setInterval` — wzorcem sprawdzonym już w `use-notifications.ts`. Pierwsze podejście dobierało interwał dynamicznie przez `setTimeout` planujący sam siebie; okazało się mierzalnie kruche (jedno przemontowanie urywało łańcuch i nic go nie wznawiało), a oszczędność nie była tego warta, bo jedno odpytanie to odczyt ze słownika i kilkadziesiąt bajtów, bez dotykania bazy. Zakończony bieg przestaje być wydawany po dwóch minutach, żeby lista sprzed godziny nie witała kolejnej osoby otwierającej aplikację.

**Ułożenie w drzewo.** Lista złożenia jest pokazana w kolejności jego struktury, każdy poziom z wcięciem pod rodzicem, choć pliki są przetwarzane od liści — odhaczanie idzie po kluczu, nie po miejscu na liście, więc te dwie kolejności nie muszą się zgadzać. Robi to raz, na serwerze, `ProgressTree.Arrange`, wspólnie dla trzech CAD-ów. Makra wysyłki przysyłają pary rodzic–dziecko, które i tak trzymają do podpinania BOM (`edges` w `PUT /api/progress`); innego źródła nie ma, bo nowych komponentów jeszcze nie ma w PDM, a kluczami są lokalne ścieżki plików. Pobieranie nie wymaga zmian w makrach: kluczami są tam identyfikatory elementów, więc serwer sam czyta relacje między nimi z `item_relations`. Plik i wiersz to nie to samo: `Arrange` zwraca pliki po razie (`Entries`, w kolejności pierwszego wystąpienia — po nich idzie odhaczanie, licznik „x z y” i raport) oraz wiersze do wyświetlenia (`Rows`), w których część użyta w kilku złożeniach, albo całe podzłożenie użyte dwa razy, stoi pod każdym rodzicem. Każdy wiersz sprawdza status swojego pliku, więc jedna wysyłka odhacza wszystkie jego wiersze. Przed cyklem chroni ścieżka przodków, a nie „już umieszczony”, bo plik może stać w wielu gałęziach, ale nigdy pod samym sobą; powyżej 2000 wierszy dokładane są już tylko pierwsze wystąpienia, żeby mocno powtarzane podzłożenia nie rozdęły listy. Bez żadnych relacji lista zostaje dokładnie taka, jak przyszła, płaska; to, czego nie da się osiągnąć przez cykl w danych, ląduje płasko na końcu, zamiast zniknąć. Żadnych ikon złożenia czy części: ikona sugerowałaby rodzaj elementu (wykonywana, zakupowa…), a tego lista nie wie.

Panel zwija gałąź, której własny wiersz i wszystkie wiersze pod nim są gotowe albo pominięte, do jednej linii z licznikiem „+N”, żeby oko zostało na tym, co jeszcze trwa; błąd w dowolnym miejscu zostawia gałąź rozwiniętą. Wiersze przychodzą spłaszczone w kolejności drzewa, więc gałąź to po prostu kolejne wiersze z głębszym wcięciem — klientowi nic więcej nie trzeba. Kliknięcie strzałki nadpisuje stan automatyczny do końca biegu. Pojedynczy dokument bez komponentów też dostaje listę z jedną pozycją — bez niej panel się nie pojawiał, a raport nie trafiał do powiadomień.

**Anulowanie.** Przycisk „Anuluj" w panelu nie może niczego zatrzymać sam — makro działa w programie CAD na innej maszynie. `POST /api/progress/cancel` tylko zapisuje prośbę, a każde makro pyta `GET /api/progress/cancelled` (płaskie `1`/`0`, dla parserów VBA) w dwóch miejscach, w których zatrzymanie jest bezpieczne: przy każdym odpytaniu o formularz i przed każdym kolejnym plikiem. Plik, który akurat leci, jest zawsze dokończony — przerwanie w połowie zapisu zostawiłoby go uszkodzonego. Pierwsze „tak" jest zapamiętywane do końca biegu, żeby nie pytać serwera ponownie; każdy błąd znaczy „nie anulowano". W makrach VBA flaga jest zerowana na starcie `main`, bo zmienne modułu potrafią tam przeżyć bieg, a pozostawione `True` zatrzymywałoby każdy kolejny od razu.

Anulowany bieg i tak kończy się `finish`, więc panel się zamyka, a raport mówi „przerwano", zamiast wyglądać na awarię — pozycje, do których nie doszło, liczą się jako `pending`, nie `failed`. Żeby to była prawda, trzeba było zmienić dwie rzeczy: dokument nadrzędny był odhaczany jako wysłany bezwarunkowo po powrocie z funkcji wysyłki, nawet gdy wysyłkę porzucono, a ścieżki anulowania we FreeCAD w ogóle nie wołały `finish`, więc anulowany bieg FreeCAD-a zostawiał panel do wygaśnięcia. Pobrane złożenie po anulowaniu nie jest otwierane — jego odnośniki wskazywałyby na pliki, które nie doszły.

Potwierdzenie siedzi w samym panelu, a nie w oknie dialogowym: panel stoi nad oknami (`z-60`), więc okno na `z-50` otworzyłoby się pod nim, i to możliwe, że przy formularzu z makra już na ekranie. Gdy taki modalny formularz jest otwarty, okno oznacza panel jako `aria-hidden` — panel zostaje na wierzchu i da się go kliknąć myszką, ale z klawiatury do „Anuluj" nie da się dojść, dopóki formularz nie zniknie.

### Bieg sam się raportuje w powiadomieniach

Na koniec biegu serwer składa raport i zostawia go w dzwonku (`cad_transfer_finished`). Makra kończyły dotąd blokującym oknem — „wysłano jako element nr X" — co było w porządku, dopóki człowiek siedział w CAD-zie. Odkąd po każdym komponencie fokus wraca do przeglądarki, to okno tworzy program stojący W TLE, więc powstaje ZA przeglądarką i wisi, czekając na kliknięcie, którego nikt nie widzi. Raport idzie więc tam, gdzie człowiek i tak patrzy — i w odróżnieniu od okna zostaje, żeby dało się go później odszukać.

Składa go `POST /api/progress/finish` z biegu, który magazyn postępu i tak trzyma — a nie makro. To ten sam wybór co liczenie postępu po stronie serwera: jedno miejsce na trzy CAD-y, więc raport czyta się tak samo niezależnie od tego, z czego wysyłano, a makro nie potrzebuje na to ani linijki ponad `finish`, które i tak wołało.

`Finish` oddaje bieg **tylko przy pierwszym wywołaniu**, które go kończy. Makro ma prawo zawołać `finish` dwa razy — raz ze ścieżki błędu, raz z normalnej — a dwa identyczne raporty w dzwonku byłyby zwykłym szumem.

W danych siedzą liczby i lista: `kind`, `total`, `done`, `skipped`, `failed`, `pending` oraz do czterdziestu pozycji z etykietami. `done` celowo NIE obejmuje `skipped`: pominięty komponent to taki, który już był w PDM i nie trzeba go było wysyłać, więc policzenie go jako wysłanego zawyżałoby raport. `pending` jest osobno od `failed`, bo przerwany bieg niczego nie zepsuł — po prostu do tych pozycji nie doszedł. Dzwonek pokazuje osiem pozycji, najpierw nieudane: przy dwudziestu plikach i jednym błędzie pokazanie ośmiu pierwszych z listy zostawiłoby jedyną ważną pozycję poza kadrem.

Dzwonek odpytuje co 30 s, czyli stanowczo za rzadko jak na coś, co dzieje się na oczach użytkownika — panel postępu wysyła więc zdarzenie w chwili, gdy serwer pierwszy raz odda „zakończony", a `use-notifications` odświeża się na nim. Panel stoi przy tym nad modalami (`z-60`), więc rozwijany panel dzwonka musiał pójść jeszcze wyżej: inaczej przykrywał dokładnie to powiadomienie, które sam zapowiedział.

Jedno okno zostaje świadomie: komponenty już podpięte do PDM ze statusem „sprawdzany" albo „wydany". Takich makro nigdy nie aktualizuje, więc lokalna zmiana w którymś z nich NIE poszła na serwer — a lista plików tego nie powie, bo z jej punktu widzenia nic się nie wydarzyło.

### Logowanie, role i dostęp do projektów

Każde żądanie do `/api/*` wymaga zalogowania, poza drogami wejścia: `/api/auth/login`,
`/api/auth/macro-login`, `/api/auth/browser-login` i dwoma anonimowymi krokami logowania przez
przeglądarkę, `/api/auth/device/start` i `/api/auth/device/token` (`DeviceLoginEndpoints.IsAnonymous`).
Sesja przeglądarki to losowy token w ciasteczku httpOnly (`pdm_session`, 30 dni ważności);
tabela `sessions` trzyma tylko jego skrót SHA-256, więc odczyt tabeli nie daje działającej
sesji. Programy CAD dostają zamiast tego **token makra** (`macro_tokens`, też jako skrót, ważny
rok), z logowania hasłem albo przez przeglądarkę, wysyłany w tym samym ciasteczku; każdy jest
widoczny ze swoim programem w Ustawienia → Użytkownicy i można go tam unieważnić.
Hasła trzymane jako PBKDF2 (własna implementacja w `PasswordHasher.cs`, tylko
`System.Security.Cryptography` — bez dodatkowych pakietów NuGet).

Dwie role (`users.role`): **administrator** (pełny dostęp, widzi wszystkie projekty) i
**użytkownik** (dostęp tylko do przypisanych mu projektów — `project_users`, zarządzane w
Ustawienia → Użytkownicy; nieprzypisany projekt jest dla niego niewidoczny na liście i bez
struktury). Zwykły użytkownik może odpinać elementy ze struktury, ale nie usuwać ich
całkowicie z bazy ani zarządzać kontami. System pilnuje, żeby zawsze zostawał co najmniej
jeden administrator (nie da się usunąć ani zdegradować ostatniego). Ustawienia Języka i
Wyglądu są dostępne dla każdego; Użytkownicy, Magazyn plików i Logi tylko dla administratora.

`system_state.release_admin_only` (Ustawienia → Użytkownicy, domyślnie wyłączone) ogranicza przejście na „wydany” do administratorów. Pilnuje tego `PATCH /status`, a nie tylko interfejs, bo status zmieniają też makra CAD; pociągnięcie komponentów złożenia idzie tym samym żądaniem, więc odmowa dla złożenia zatrzymuje i je. `GET /api/settings/release-policy` czyta każdy zalogowany, żeby przyciski statusu mogły wyszarzyć „Wydany” z wyjaśnieniem zamiast kończyć się błędem po kliknięciu; tylko `PATCH` jest dla administratora. Elementy już wydane zostają nietknięte.

**Osoby wpisywane do PDF rysunku** (`DrawingStamp.cs`). „Narysował” to osoba, która wysłała bieżącą rewizję do sprawdzenia, a „zatwierdził” — osoba, która ją wydała (`TitleBlockEndpoints.SignaturesAsync`, te same dane, które dostają makra): za rysunek odpowiada ten, kto go skończył i przekazał dalej. Żadnej z nich nie znamy przy eksporcie rysunku, a wydanego elementu nie da się wgrać ponownie, więc makra Upload zostawiają NARYSOWAŁ puste, a oba pola wypełnia serwer: gdy `PATCH /status` przenosi element (i komponenty pociągnięte razem z nim) na `sprawdzany` albo `wydany`, wpisuje znane mu nazwiska i daty do najnowszego załącznika `pdf` elementu, w pola tabelki EasyPDM, czcionką osifont osadzoną w aplikacji (PDFsharp, bez czcionek systemowych). To, co pola pokazywały, jest najpierw zamalowywane na biało, więc ponowne sprawdzenie albo wartość ze starszego makra zostaje zastąpiona, a nie nadrukowana. Dotyka tylko PDF, który makra oznaczyły jako wyeksportowany z arkusza EasyPDM: `item_attachments.sheet_layout` (`easypdm-A3` / `-A2` / `-A1`, migracja 080), wysyłane jako pole formularza `sheetLayout` obok `role=pdf` i ignorowane dla innej roli lub wartości; oznaczenie znika po pieczątce wydania, więc wydany plik nie jest pieczętowany ponownie. Pieczątkę dostaje każda strona tego formatu (jedna tabelka na arkusz); strona obrócona lub innego rozmiaru zostaje bez zmian. Opieczętowany plik **zastępuje** oryginał (kopia bez pieczątki nie jest trzymana), a `file_size` / `file_hash` idą za nim. Działa po zatwierdzeniu zmiany statusu i na zasadzie „jeśli się da”: PDF, którego nie da się opieczętować, trafia do logu i zostaje jak był, a zmiana statusu obowiązuje. Sam plik CAD się nie zmienia — w FreeCAD arkusz nadal wypełnia Download dodatku przy otwarciu.

`users.first_name`/`last_name` (migracja 066) są oddzielone od `display_name` z myślą o
tabelce rysunkowej. `POST /api/users` ich wymaga; konta sprzed 066 i domyślny `admin` mają
NULL, dopóki ich nie uzupełnić, a pusta wartość jest odrzucana zamiast czyścić imię lub
nazwisko.

`system_state.catalogs_admin_only` (Ustawienia → Użytkownicy, domyślnie wyłączone)
ogranicza zmiany w katalogach do administratorów. Middleware w `Program.cs` odrzuca każde
żądanie inne niż GET pod `/api/materials`, `/api/processes`, `/api/manufacturers` i
`/api/clients` od zwykłego użytkownika (`CatalogPolicy`), więc nowy endpoint pod tymi
ścieżkami jest chroniony bez pamiętania o warunku; `StartsWithSegments` porównuje całe
segmenty, dzięki czemu `/api/client-verifications` tu nie wpada. Opisywanie elementów
zostaje bez zmian — element sam zapisuje swój materiał i obróbki. `GET
/api/settings/catalog-policy` czyta każdy, żeby widoki katalogów mogły schować przyciski
edycji.

Makra CAD logują się przez `POST /api/auth/macro-login` (`macro_tokens`, migracja 071):
losowy token `pdmm_…`, w bazie tylko jako skrót SHA-256, ważny rok, widoczny i odwoływalny
w Ustawienia → Użytkownicy i usuwany przy zmianie hasła użytkownika. Odpowiedź ma ten sam
kształt co `/auth/login`, a token jedzie tym samym ciasteczkiem `pdm_session`, więc makra
zmieniły tylko adres logowania (z powrotem do `/auth/login` przy 404 na starszym
serwerze); middleware przyjmuje sesję albo token makra. `/auth/logout` odwołuje też token
makra. Bilet mostu do przeglądarki wydany dla tokenu makra sprawia, że
`/auth/browser-login` zakłada osobną sesję przeglądarki, więc token makra nigdy nie trafia
do przeglądarki.

**Logowanie urządzenia** (`DeviceLoginEndpoints.cs`) loguje program bez pokazywania mu hasła: program woła `POST /api/auth/device/start` (bez logowania) i dostaje tajny, 256-bitowy kod urządzenia oraz krótki kod użytkownika (`ABCD-EFGH`, bez 0/O/1/I), po czym otwiera przeglądarkę na `/?deviceLogin=<kod użytkownika>`. Aplikacja webowa pokazuje, który program prosi i jaki kod (okno przetrwa ekran logowania, jak bilety makr), a **Zezwól** wydaje zwykły token makra dla zalogowanej osoby przez to samo `AuthEndpoints.IssueMacroTokenAsync` co `macro-login`. Program odpytuje `POST /api/auth/device/token` i dostaje token raz (202 w oczekiwaniu, 403 po odmowie, 410 po wygaśnięciu lub odebraniu). Prośby żyją w pamięci dziesięć minut, najwyżej 500 naraz, bo rozpoczęcie nie wymaga logowania; z middleware'u logowania zwolnione są tylko `start` i `token`. Tak loguje się każda integracja CAD: dodatek FreeCAD, makra SolidWorks i Inventora (`LoginInBrowser`, uruchamiane też przez dodatek SolidWorks) i pomocnik SolidCraft.

Jeśli tabela `users` jest pusta przy starcie API, samo zakłada domyślne konto
**`admin` / `admin`** (patrz konsola przy pierwszym uruchomieniu) — zmień to hasło od razu
po zalogowaniu (`PATCH /api/auth/password`, albo z poziomu aplikacji webowej).

### Powiadomienia

Powiadomienia (tabele `notifications`/`notification_preferences`) są adresowane do
konkretnego użytkownika i wyzwalane dla trzynastu typów zdarzeń: własny element wchodzi w
sprawdzanie/zostaje wydany/cofnięty do w_pracy (`status_review`/`status_released`/
`status_regressed`), nowa rewizja (`new_revision`), wynik weryfikacji klienta przy elemencie,
który utworzyłeś (`client_verification_needs_work`/`client_verification_verified`), raport z
zakończonej wysyłki lub pobierania CAD (`cad_transfer_finished`), przypisanie do lub usunięcie z
projektu (`project_assigned`/`project_unassigned`), usunięcie przypisanego projektu
(`project_deleted`), zmiana Twojego hasła przez administratora (`password_changed`), mało
miejsca na dysku magazynu (`low_disk_space`, tylko administratorzy) oraz jednorazowa
notatka o przykładowym projekcie (`sample_project`, wyzwalana, gdy zupełnie pusta baza
zakłada przy pierwszym starcie jeden demonstracyjny projekt/złożenie/dwie części —
zabezpieczona flagą `system_state.sample_project_seeded`, więc nigdy nie wystąpi ponownie,
nawet po ręcznym wyczyszczeniu w Strefie zagrożenia). Każdy typ można osobno wyłączyć per
użytkownik (Ustawienia → Powiadomienia); powiadomienie można oznaczyć jako przeczytane albo
usunąć (`DELETE /api/notifications/{id}`).

### Endpointy API

Komunikaty błędów zwracane przez serwer (tekstowa treść odpowiedzi 400/403/404/409) i logi
serwera są po angielsku, niezależnie od języka interfejsu. Aplikacja webowa pokazuje
własny, przetłumaczony tekst tam, gdzie rozpoznaje przypadek (np. 409 przy powtórzonej
nazwie), a w pozostałych komunikat serwera; makra CAD pokazują komunikat serwera bez
zmian.

| Metoda | Ścieżka | Co robi |
|---|---|---|
| POST | `/api/auth/login` \| `/logout` | logowanie / wylogowanie — logowanie, jak pozostałe drogi wejścia (`macro-login`, `browser-login`, `device/start`, `device/token`), nie wymaga sesji |
| GET/PATCH | `/api/auth/me` \| `/password` | dane zalogowanego użytkownika / zmiana WŁASNEGO hasła |
| POST | `/api/auth/browser-bridge-ticket` | wystawia jednorazowy, krótkotrwały bilet logowania dla bieżącej sesji wołającego |
| GET | `/api/auth/browser-login` | zamienia bilet logowania (nie sam token sesji) na ciasteczko przeglądarki, dla makr CAD (otwiera przeglądarkę już zalogowaną) |
| POST | `/api/auth/macro-login` | logowanie makra CAD — osobny, odwoływalny token makra, w tym samym kształcie odpowiedzi co `/auth/login` |
| POST | `/api/auth/device/start` \| `/api/auth/device/token` | logowanie urządzenia, bez sesji: rozpoczęcie prośby (kod urządzenia + kod użytkownika), potem odpytywanie o token makra po zatwierdzeniu |
| GET / POST | `/api/auth/device/{userCode}` \| `/approve` \| `/deny` | strona przeglądarki w logowaniu urządzenia: który program prosi, zezwolenie (wydaje mu token makra zalogowanego użytkownika), odmowa |
| GET/DELETE | `/api/macro-tokens[/{id}]` | tokeny zalogowanych makr — administrator widzi i odwołuje wszystkie, użytkownik tylko swoje |
| GET/POST/PATCH/DELETE | `/api/users[/{id}]` | zarządzanie kontami — **tylko administrator** |
| GET/POST/PATCH/DELETE | `/api/projects[/{id}]` | lista/tworzenie/edycja/usunięcie projektu (zapis — tylko administrator; lista filtrowana wg dostępu) |
| PATCH | `/api/projects/{id}/closed` | zamknięcie / ponowne otwarcie projektu (osobny endpoint, żeby nie ścigał się z zapisem formularza projektu) |
| GET/POST | `/api/projects/{projectId}/attachments` | dokumenty zamówienia projektu: oferta, potwierdzenie zamówienia (po kilka plików) i pozostałe |
| GET/POST | `/api/projects/{projectId}/contacts` | osoby po stronie klienta w projekcie z ich rolami; dodawane z kontaktów klienta i Nazwy 2 projektu (POST: administrator) |
| PATCH/DELETE | `/api/projects/{projectId}/contacts/{id}` | zmiana roli jednego wpisu (wiersza: osoba może być w projekcie kilka razy z różnymi rolami) / jego usunięcie (administrator); zmiana klienta lub Nazwy 2 projektu usuwa osoby, które już do niego nie należą |
| GET | `/api/projects/{projectId}/team` | strona firmy w projekcie: prowadzący, osoby biorące udział z rolami i użytkownicy do wyboru (z dostępem do projektu albo administratorzy) |
| PUT | `/api/projects/{projectId}/lead-user` | ustawienie / wyczyszczenie prowadzącego projekt w firmie (administrator) |
| POST/PATCH/DELETE | `/api/projects/{projectId}/team[/{id}]` | dodanie osoby z rolą / zmiana roli jednego wpisu / usunięcie (administrator); utrata dostępu do projektu zdejmuje osobę z zespołu i ze złożeń |
| GET/POST | `/api/items/{itemId}/assignees` | osoby pracujące nad złożeniem, z zespołu projektu lub jego prowadzący; `canEdit` tylko dla prowadzącego projekt, który je przypisuje; przypisana osoba dostaje powiadomienie `assembly_assigned` (migracja 085) |
| PUT/DELETE | `/api/items/{itemId}/assignees/{userId}[/lead]` | ustawienie lidera złożenia (jeden naraz) / odpięcie osoby |
| GET | `/api/my-work` | „Moje informacje”: projekty, w których wołający bierze udział, przypisane złożenia (w projektach, które prowadzi — wszystkie z przypisanymi osobami) i wpisy postępu, z `canDelete` / `canReport` |
| POST | `/api/items/{itemId}/progress` | dodanie wpisu postępu (opis, procent) — przez osobę przypisaną do złożenia |
| DELETE | `/api/progress/{id}` | ostatni wpis autora, w czasie `progress_delete_minutes` i przed oceną |
| PUT | `/api/progress/{id}/review` | prowadzący akceptuje wpis albo dodaje uwagi (wymagany komentarz); autor dostaje powiadomienie `progress_reviewed` |
| GET/PATCH | `/api/settings/progress-policy` | ile minut autor może usunąć swój ostatni wpis (PATCH: administrator; migracja 086) |
| PUT | `/api/items/{itemId}/milestones/{milestoneId}/skip` | `{ skipped }`: etap „nie dotyczy” tego złożenia albo z powrotem (osoba przypisana albo prowadzący projekt; migracja 088) |
| GET/PATCH | `/api/settings/milestones` | kamienie milowe z nazwami w językach dokumentacji (nazwa w domyślnym, pozostałe to tłumaczenia) i czy są włączone; `GET /api/my-work` podaje je w języku przewodnim każdego projektu (PATCH `{ enabled }`: administrator) |
| POST, PUT/DELETE `/{id}`, PUT `/order` | `/api/settings/milestones` | dodanie (na końcu), zmiana nazw, usunięcie, kolejność — **tylko administrator**. Przy włączonych etapach `POST /api/items/{id}/progress` wymaga `milestoneId`; `GET /api/my-work` zwraca dla złożenia `progress`: ostatni procent każdego etapu, średnią z etapów, które go dotyczą, bieżący etap i `done` (każdy dotyczący na 100% i zaakceptowany), liczone w `MyWorkEndpoints.cs` |
| GET; POST, PUT/DELETE/PATCH `/{id}`, PUT `/order` | `/api/projects/{id}/milestones` | lista projektu (migracja 090): etapy firmy, z których każdy projekt może u siebie wyłączyć (`PATCH { disabled }`), potem własne etapy projektu (POST/PUT `{ name }` w języku przewodnim projektu, DELETE), wszystkie w jednej kolejności przeciąganej w projekcie (`/order` z każdym etapem projektu, migracja 091 — własny może stać między etapami firmy); każdy może mieć termin (`PATCH { dueDate: "YYYY-MM-DD" }`, `""` go usuwa). Na tej liście złożenia projektu raportują postęp w „Mojej pracy”, a ich postęp to średnia z niej. Czyta każdy z dostępem (`canEdit` mówi, kto może zmieniać); zmienia kierownik projektu albo administrator |
| GET | `/api/items/{id}/progress` | etapy złożenia (z listy jego projektu), `progress` i wpisy z „Mojej pracy” z ocenami, od najnowszego, oraz `assigned` (czy ktoś jest przydzielony) — dla panelu elementu, tylko do odczytu: wpisy powstają, są oceniane i usuwane wyłącznie w „Mojej pracy”. Każdy z dostępem do projektu |
| PATCH | `/api/projects/{id}/milestones-enabled` | `{ enabled }`: etapy włączone lub wyłączone w tym projekcie (migracja 092; kierownik projektu albo administrator). Działają tylko, gdy włączone i tu, i w Ustawieniach — wyłączone gdziekolwiek, złożenia projektu raportują jeden procent, a `GET .../milestones` podaje `enabled`, `companyEnabled` i `projectEnabled` |
| GET | `/api/projects/{id}/milestone-progress` | każdy etap w całym projekcie: średnia ze złożeń, których dotyczy, ile ma go ukończonego i zaakceptowanego, i `late`, gdy termin minął, zanim wszystkie skończyły; oraz `progress` każdego złożenia jako drzewo — podzłożenie (przez BOM) pod złożeniem, w którym jest użyte |
| GET/DELETE | `/api/project-attachments/{id}/download`, `/api/project-attachments/{id}` | pobranie / usunięcie jednego z nich |
| GET | `/api/projects/{projectId}/client-verifications` | przegląd weryfikacji klienta w projekcie (do poprawy / w toku / zweryfikowane) |
| GET/POST | `/api/projects/{projectId}/items/{itemId}/client-verifications` | historia weryfikacji elementu w tym projekcie / dodanie wpisu (wynik, komentarz, załączniki) |
| GET/DELETE | `/api/client-verification-attachments/{id}/download`, `/api/client-verifications/{id}` | pobranie załącznika wpisu / usunięcie wpisu — tylko administrator |
| GET/POST | `/api/items/{itemId}/problems` | problemy zgłoszone przy Części/Złożeniu, nierozwiązane pierwsze / zgłoszenie nowego (`multipart/form-data`: `description`, `files`) — każdy zalogowany, w każdym statusie (migracja 094) |
| PATCH | `/api/problems/{id}` | `{ status, comment }`: `to_fix`, `fixed` (zapisuje bieżącą rewizję elementu) albo `rejected` (komentarz wymagany) — osoba trzymająca element, jego autor lub administrator; `withdrawn` — tylko zgłaszający. 409, gdy już zamknięty. Nigdy nie zmienia statusu elementu |
| GET | `/api/problems/open-counts`, `/api/my-work/problems` | liczba nierozwiązanych problemów na element (znaczniki, ostrzeżenie przy wydaniu) / te, które czekają na wołającego |
| GET | `/api/problem-attachments/{id}/download` | plik zgłoszenia |
| GET/POST/DELETE | `/api/project-users`, `/api/projects/{projectId}/users/{userId}` | zarządzanie przypisaniami użytkowników do projektów — **tylko administrator** |
| GET | `/api/items?search=&tag=&tag=&projectId=` | lista elementów z filtrami (filtrowana wg dostępu do projektu); `tag` może się powtarzać, a element musi mieć wszystkie |
| GET | `/api/items/{id}` | szczegóły elementu |
| GET | `/api/items/by-number/{itemNumber}` | szczegóły elementu po numerze zamiast guidzie — używane przez makro SolidWorks do rozwiązania, do której Części/Złożenia należy rysunek (.SLDDRW) |
| POST | `/api/projects/{projectId}/nodes` | tworzy Folder/Część/Złożenie/Plik bez uploadu (opcjonalnie z ticketem dla makra CAD) |
| POST | `/api/nodes` | to samo bez projektu — element dostępny tylko przez „Cała baza” albo komponent złożenia z CAD dołączany do rodzica przez `parentId` |
| POST | `/api/projects/{projectId}/items` | **multipart/form-data**: upload pliku (opcjonalnie `parentId`) |
| GET | `/api/items/{id}/file` | pobranie wgranego pliku |
| POST | `/api/items/{id}/duplicate` | duplikuje Część/Złożenie (nowy numer, status, właściciel) |
| PATCH | `/api/items/{id}/name` \| `/visibility` \| `/status` \| `/project` | zmiana nazwy / widoczności w drzewku / statusu / przeniesienie do innego projektu. Złożenie przechodzące na `sprawdzany`/`wydany` dostaje odmowę, dopóki jego BEZPOŚREDNIE komponenty są w tyle; `promoteChildren: true` przestawia je razem ze złożeniem w jednej transakcji |
| GET | `/api/items/{id}/status-precheck?target=` | co stoi na przeszkodzie tej zmianie statusu: podzłożenia do osobnego załatwienia, komponenty, których nie wolno tknąć (anulowane / zablokowane przez kogoś / w projekcie bez dostępu) i komponenty, które da się pociągnąć. Tylko odczyt — `PATCH /status` sprawdza tę samą regułę niezależnie |
| POST | `/api/items/{id}/lock` \| `/release` | zablokowanie (przejęcie na własność) / zwolnienie elementu |
| DELETE | `/api/items/{id}` | usunięcie całkowite (rekurencja tylko przez Foldery — komponenty Złożenia nigdy nie są kasowane razem z nim): do kosza, gdy jest włączony (`recycleBin: true` w odpowiedzi), inaczej na dobre — **tylko administrator** |
| GET, POST `/{id}/restore`, DELETE `[/{id}]` | `/api/recycle-bin` | usunięcia w koszu (najnowsze pierwsze, z `expiresAt`), przywrócenie jednego, usunięcie jednego albo wszystkich na dobre — **tylko administrator** |
| PATCH | `/api/settings/recycle-bin` | dni w koszu, 0–3650 (0 = wyłączony) — **tylko administrator** |
| GET | `/api/projects/{projectId}/relations` | relacje rodzic-dziecko (struktura/BOM) danego projektu |
| GET | `/api/items/{id}/children` \| `/descendants` | bezpośrednie dzieci elementu / element z całym poddrzewem, każdy raz, rodzic przed dziećmi (to, co pobiera Download; zasila listę transferu od początku) |
| POST | `/api/items/cad-versions` | czy lokalne kopie komponentów u klienta CAD to bieżący plik CAD: dla każdego `current` / `older` / `unknown` / `none`, po znaczniku wersji zapisanym w pliku (`contentVersion`) albo, bez niego, po SHA-256 (`fileHash`), z rewizją, autorem i datą bieżącego pliku |
| POST/DELETE | `/api/items/{parentId}/children[/{childId}]` | dodanie/odpięcie podelementu |
| PATCH | `/api/items/{parentId}/children/{childId}/position` \| `/reorder` | zmiana L.p. w BOM-ie (pojedyncza pozycja albo cała nowa kolejność) |
| PATCH | `/api/projects/{projectId}/roots/reorder` | zmiana kolejności korzeni drzewka projektu |
| GET | `/api/items/{id}/bom` \| `/bom/csv` \| `/bom/aggregated-csv` | zagłębiony BOM (JSON) / eksport CSV (pełny / zsumowany) |
| GET | `/api/items/{id}/used-in` | każde złożenie, na dowolnej głębokości, które zawiera ten element — odwrotność BOM-u |
| GET | `/api/items/{id}/documentation/extensions`, `/documentation` | rozszerzenia plików dostępne do pobrania / ZIP z załącznikami (element + poddrzewo) |
| GET | `/api/projects/{projectId}/documentation/extensions`, `/documentation` | to samo, dla całego projektu |
| GET | `/api/tags` | lista tagów |
| POST/DELETE | `/api/items/{id}/tags[/{tagName}]` | zarządzanie tagami |
| GET | `/api/settings/tags` | wszystkie tagi z liczbą elementów (tylko administrator) |
| DELETE | `/api/settings/tags/{tagName}` | usunięcie tagu z całej bazy, także z elementów wydanych (tylko administrator) |
| PATCH/DELETE | `/api/items/{id}/properties[/{key}]` | zarządzanie właściwościami (zablokowane poza statusem `w_pracy` i poza blokadą właściciela — wyjątek: pola ceny) |
| GET | `/api/items/{id}/revisions` | historia komentarzy rewizji (tylko rewizje z komentarzem) |
| GET | `/api/items/{id}/title-block` | dane do tabelki rysunkowej w głównym języku projektu elementu: podpisy pól, nazwa (+ tłumaczenia, jeśli projekt jest wielojęzyczny), numer rysunku, rewizja, materiał, narysował / zatwierdził z datami (tylko bieżąca rewizja), obróbki, tabela rewizji (B, C, …), nazwa i logo firmy |
| GET | `/api/items/{id}/history` | pełna historia: utworzenie, zmiany statusu, rewizje, dodanie/usunięcie załącznika, blokada/zwolnienie właściciela (kiedy/kto/opis), chronologicznie |
| GET/POST/PATCH/DELETE | `/api/materials[/{id}]` | katalog materiałów (nazwa + grupa/podgrupa) |
| GET/POST/PATCH/DELETE | `/api/processes[/{id}]` | katalog obróbek (nazwa, opis, `forParts`/`forAssemblies`) |
| PUT | `/api/processes/{id}/texts` | nazwa i opis obróbki we wszystkich językach naraz |
| GET/POST/PATCH/DELETE | `/api/project-languages[/{id}]` | języki dokumentacji — odczyt dla każdego, zapis dla administratora |
| PUT | `/api/project-languages/{id}/default` | ustawia domyślny język dokumentacji — tylko administrator |
| PATCH | `/api/projects/{id}/languages` | główny język projektu, flaga wielojęzyczności i języki — tylko administrator |
| GET | `/api/item-names?languageId=&itemType=&search=` | istniejące nazwy części/złożeń w danym języku z ich tłumaczeniami |
| GET/PUT | `/api/document-labels/{languageId}` | podpisy w dokumentach (nagłówki CSV) dla jednego języka — odczyt dla każdego, zapis dla administratora; pusty tekst przywraca wbudowany |
| GET/PATCH | `/api/settings/company` | nazwa firmy i czy jest logo — odczyt dla każdego, zmiana dla administratora |
| GET/PUT/DELETE | `/api/settings/company/logo` | samo logo (PNG/JPEG do 2 MB, rodzaj sprawdzany po zawartości; zapisane w bazie) — zapis tylko administrator |
| GET/POST/PATCH/DELETE | `/api/manufacturers[/{id}]`, `/api/manufacturers/{id}/contacts[/{contactId}]`, `/api/manufacturers/{id}/product-types[/{typeId}][/subtypes[/{subtypeId}]]` | katalog producentów + osoby kontaktowe + serie/typy i ich podtypy |
| GET/POST/PATCH/DELETE | `/api/clients[/{id}]`, `/api/clients/{id}/contacts[/{contactId}]`, `/api/clients/{id}/name2[/{name2Id}]` | katalog klientów + osoby kontaktowe + ich lista Nazw 2 |
| GET/POST/PATCH/DELETE | `/api/clients/{id}/nodes[/{nodeId}]`, `/nodes/folder`, `/nodes/file`, `/nodes/{nodeId}/file`, `/nodes/search` | własne drzewko dokumentów klienta (foldery/pliki — upload/pobranie/zmiana nazwy/usunięcie/wyszukiwanie) |
| GET/POST/DELETE | `/api/items/{itemId}/attachments[/{id}]`, `/register`, `/api/attachments/{id}/file` | załączniki (upload/rejestracja istniejącego pliku/lista/pobranie/usunięcie) |
| GET/POST/DELETE | `/api/saved-filters[/{id}]` | zapisane zestawy filtrów widoku „Cała baza” (prywatne per użytkownik) |
| GET/POST/DELETE | `/api/notifications[/{id}]`, `/{id}/read`, `/read-all` | lista powiadomień / oznaczenie jako przeczytane (jedno lub wszystkie) / usunięcie — dla zalogowanego użytkownika |
| GET/PATCH | `/api/notification-preferences` | wyłączenie powiadomień per typ dla zalogowanego użytkownika |
| GET/POST | `/api/create-tickets/{ticket}`, `/attach-existing` | korelacja makro CAD ↔ przeglądarka (zob. `docs/DEVELOPMENT.md` dodatku FreeCAD) |
| GET/POST | `/api/drawing-tickets/{ticket}`, `/resolve` | korelacja makro SolidWorks ↔ przeglądarka dla "do którego elementu należy ten rysunek", gdy jego widoki wskazują na więcej niż jeden już podlinkowany element |
| PUT/GET/DELETE | `/api/cad-requests` | program CAD zostawia prośbę o formularz dla otwartej karty zamiast otwierać nową / karta jej wypatruje / obsłużona lub porzucona |
| POST/GET | `/api/cad-requests/take` \| `/taken` | karta bierze prośbę / program CAD pyta, czy została wzięta (płaskie `1`/`0`) |
| PUT/PATCH/GET/DELETE | `/api/progress` | lista transferu: program CAD zgłasza swoje pliki / odhacza je / przeglądarka odpytuje / użytkownik zamyka listę |
| POST/GET | `/api/progress/finish` \| `/cancel` \| `/cancelled` | bieg się skończył (raport trafia do powiadomień) / użytkownik prosi o przerwanie / program CAD pyta, czy przerwać (płaskie `1`/`0`) |
| GET | `/api/config` | lokalizacja magazynu plików (używana przez makra SolidWorks i Inventor) |
| GET/POST | `/api/items/{id}/name-texts/others` | inne elementy tego samego projektu i rodzaju o dokładnie tej samej nazwie, którym brakuje części tłumaczeń nazwy tego elementu (`{ count }`); POST dopisuje im brakujące (`{ updated }`) — ich własne tłumaczenia zostają, tylko elementy w pracy i niezablokowane przez innego właściciela, z wpisem w historii każdego. Okno tłumaczeń nazwy proponuje to po zapisie |
| GET/PATCH | `/api/settings/bom` | opcjonalne kolumny BOM i czy każda jest widoczna (`PATCH { hidden: [...] }`: administrator; migracja 093 trzyma listę ukrytych, więc kolumna dodana później jest widoczna). L.p., nazwa, rewizja i ilość są zawsze; stosują się do tego BOM w panelu elementu i oba eksporty CSV |
| GET/POST | `/api/settings/storage`, `/storage/move`, `/backup`, `/restore` | lokalizacja/statystyki magazynu, przeniesienie, backup (pg_dump + pliki w ZIP), przywrócenie z backupu — **tylko administrator** |
| POST | `/api/settings/storage/clear-database` | Ustawienia → Magazyn plików → Strefa niebezpieczna: czyści wybrane kategorie (projekty i elementy, materiały, obróbki, producentów, klientów, dane firmy); konta i ustawienia serwera zostają — **tylko administrator** |
| GET/PUT | `/api/settings/upload-rules` | limity rozmiaru uploadu per rozszerzenie — **tylko administrator** |
| GET/PATCH | `/api/settings/backup-schedule` | harmonogram automatycznej kopii zapasowej (włącz/wyłącz, częstotliwość, dzień, godzina, liczba przechowywanych kopii) — **tylko administrator** |
| GET/PATCH | `/api/settings/item-number-prefixes[/{rodzaj}]` | prefiksy-litery numeru elementu per rodzaj (4 rodzaje Części + `Zlozenie` = złożenie wykonywane; złożenie zakupowe/klienta używa prefiksu rodzaju Części) — **tylko administrator** |
| GET/PATCH | `/api/settings/item-number-format` | format numeru dla elementów tworzonych od teraz: `digits` (minimalna szerokość dopełnienia zerami, 0 = bez dopełniania) i `withName` (czy dochodzi nazwa elementu w nawiasie). Oba opcjonalne przy PATCH i zapisywane niezależnie, bo w interfejsie to dwie osobne sekcje; zamrażane na elemencie przy jego tworzeniu — **tylko administrator** |
| GET/PATCH | `/api/settings/release-policy` | czy status „wydany” nadaje tylko administrator (`adminOnly`); odczyt dla każdego, zmiana tylko dla administratora |
| GET/PATCH | `/api/settings/catalog-policy` | czy katalogi zmienia tylko administrator (`adminOnly`); odczyt dla każdego, zmiana dla administratora |
| GET/POST | `/api/settings/item-number-sequence`, `/reset` | podgląd/cofnięcie sekwencji numerów elementów — **tylko administrator** |
| GET | `/api/settings/logs`, `/logs/{date}`, `/logs/{date}/download` | lista dni z zapisanym logiem, ostatnie N wierszy z danego dnia, pobranie pełnego pliku — **tylko administrator** |

## Jak uruchomić

Backend czyta prawdziwe dane dostępowe (hasło do bazy, ścieżka magazynu) z
`EasyPDM.Api/appsettings.Local.json` — **plik NIE jest w repozytorium** (gitignored, bo
zawiera hasło), więc na nowym klonie trzeba go założyć z wzoru:

```bash
cp EasyPDM.Api/appsettings.Local.json.example EasyPDM.Api/appsettings.Local.json
# ...i wpisać tam prawdziwe ConnectionString/StorageRoot dla tej maszyny.
```

Program **sam stosuje nowe migracje bazy przy każdym starcie** (wbudowane w plik
wykonywalny jako embedded resources, śledzone w tabeli `schema_migrations` — zob.
`MigrationRunner.cs`) — więc na już istniejącej, znanej bazie wystarczy zwyczajnie ją
uruchomić, bez ręcznego dogania `db/migrations/`. Jedyny przypadek, kiedy trzeba coś zrobić
ręcznie, to zupełnie **świeży, pusty** PostgreSQL — wtedy najpierw:

```bash
# Jeśli nie istnieje jeszcze rola/baza (świeży PostgreSQL):
sudo -u postgres psql -c "CREATE ROLE pdm_user LOGIN PASSWORD 'twoje-haslo';"
sudo -u postgres createdb -O pdm_user pdm

# ...i podstawowy schemat (od tego miejsca program dogania resztę sam):
psql -h localhost -U pdm_user -d pdm -f db/schema.sql

# Backend (serwuje też zbudowany frontend z wwwroot/)
cd EasyPDM.Api
dotnet restore && dotnet build && dotnet run
```

Frontend — do pracy nad UI z podglądem na żywo (proxy `/api` → `http://localhost:5000`):

```bash
cd EasyPDM.Web
npm install
npm run dev      # http://localhost:5173
```

Do wdrożenia: `npm run build` w `EasyPDM.Web/` nadpisuje `EasyPDM.Api/wwwroot/` —
`dotnet run` serwuje wynik pod `http://localhost:5000` bez dodatkowej konfiguracji.

### Dozwolone typy plików (opcjonalnie)

Domyślnie serwer przyjmuje każdy typ i rozmiar pliku. Ustawienia → Magazyn plików → **Dozwolone
typy plików** (administratorzy) włącza limity dla każdego endpointu, który zapisuje plik —
elementów, załączników elementów i projektów, plików klienta i dowodów weryfikacji klienta:

- Gdy na liście jest choć jedno rozszerzenie, przyjmowane są tylko te typy; każdy inny typ
  i plik bez rozszerzenia jest odrzucany z kodem 415.
- Każde rozszerzenie ma własny limit w MB (puste = bez limitu); większy plik jest odrzucany
  z kodem 413. Ciało żądania większe niż największy limit z listy (plus 16 MB na formularz)
  jest odrzucane przed odczytem, więc za duży plik nie trafia najpierw do pliku tymczasowego.
  Jeśli któryś typ nie ma limitu, ciało żądania też go nie ma.
- „Dodaj typy używane przez makra CAD” dopisuje rozszerzenia wysyłane przez makra (pliki modeli
  i rysunków, STEP, PDF, obraz podglądu), żeby lista nie odcięła makr przez przypadek.

Reguły są w tabeli `upload_rules` (migracja 079), za `GET`/`PUT /api/settings/upload-rules`.
Odtwarzanie kopii zapasowej jest wyłączone z limitów: tylko dla administratora i zawiera cały
magazyn plików.

### Docker (zalecane do wdrożenia serwerowego)

**Najprościej**: `./install-easypdm-docker.sh` — zakłada `.env` (generuje losowe hasło do
bazy, jeśli nie podasz własnego), sam wybiera WOLNY port hosta (próbuje od 5000 wzwyż —
przydatne na serwerze, gdzie inne usługi mogą już coś tam trzymać, co w praktyce jest częstym
przypadkiem), buduje i uruchamia kontenery. Komunikaty idą w języku systemu (polski, niemiecki, w pozostałych przypadkach angielski;
`LC_ALL`, potem `LC_MESSAGES`, potem `LANG`, a `LANGUAGE` ma pierwszeństwo, o ile locale nie jest
`C`), a `EASYPDM_LANG=en|pl|de` wymusza wybrany język. Uruchom ten sam skrypt ponownie po `git pull`,
żeby zaktualizować — wykrywa istniejący `.env` i niczego w nim nie nadpisuje.

Albo ręcznie:

```bash
cp .env.example .env      # ustaw prawdziwe PDM_DB_PASSWORD
docker compose up -d --build
```

Uruchamia dwa kontenery: `postgres` (obraz `postgres:18`, dane na wolumenie `pgdata`, schemat
z `db/schema.sql` zakładany automatycznie przy pustym wolumenie) i `api` (budowany z
`Dockerfile` w korzeniu repo — buduje frontend, publikuje backend, doinstalowuje
`postgresql-client-18` dla funkcji backup/restore w Ustawieniach). Magazyn plików,
automatyczne kopie zapasowe i logi trzymane są na wolumenie `pdm-data` (`/data` w
kontenerze) — przetrwają przebudowanie obrazu przy aktualizacji. Po starcie:
`http://localhost:5000`. Jeśli port 5000 jest już zajęty na tej maszynie, ustaw
`PDM_HOST_PORT=inny_port` w `.env` (NIE przez `docker-compose.override.yml` — Compose
DOKLEJA listy jak `ports` między plikami zamiast je zastępować, więc override z innym
portem i tak próbowałby zbindować oba naraz i padłby na tym zajętym).

**Aktualizacja**: `git pull && docker compose up -d --build` — nowy obraz `api` dostaje nowy
kod, kontener się odtwarza, a migracje stosują się automatycznie przy starcie, jak wyżej —
nic więcej nie trzeba robić ręcznie. `docker-entrypoint-initdb.d`
z `schema.sql` odpala się TYLKO przy pierwszym, zupełnie pustym starcie wolumenu `pgdata`
(świeża instalacja); przy aktualizacji nie jest w ogóle dotykany, bo wolumen już istnieje.

#### Wdrożenie BEZ klonowania repo (tylko gotowy obraz)

Dwa workflowy publikują gotowe obrazy do GitHub Container Registry —
`ghcr.io/pawelcel/easypdm-api` i `ghcr.io/pawelcel/easypdm-postgres` (ten drugi to zwykły
`postgres:18` z wbudowanym `db/schema.sql` — bez tego świeża baza zostałaby pusta, bo
`MigrationRunner.cs` świadomie nie tworzy sam podstawowego schematu):

- `publish-docker-image.yml` — przy każdym pushu na `main` dotykającym kodu serwera,
  taguje oba obrazy jako `:edge` (+ SHA commita). Do sprawdzenia najnowszego stanu `main`
  przed wydaniem (`docker pull ghcr.io/pawelcel/easypdm-api:edge`) — nigdy nie rusza
  `:latest`.
- `publish-docker-release.yml` — tylko przy wypchnięciu taga wersji (`v0.1.2`, zgodnego
  z `EasyPDM.Web/src/version.ts` i `MyAppVersion` w `packaging/windows/EasyPDM.iss`),
  taguje oba obrazy jako `:latest` ORAZ `:v0.1.2`. To JEDYNY workflow ruszający
  `:latest` — więc `docker-compose.yml` (który ściąga `:latest`) zawsze dostaje
  świadomie wydaną wersję, nigdy przypadkowy commit z `main`. Żeby wydać nową wersję:
  ```bash
  git tag v0.1.2
  git push origin v0.1.2
  ```

Więc do samego wdrożenia NIE trzeba klonować całego repo (ze wszystkimi makrami CAD/
instalatorami/testami, których serwer w ogóle nie potrzebuje). Wystarczą dwa pliki:

```bash
mkdir easypdm-deploy && cd easypdm-deploy
curl -O https://raw.githubusercontent.com/pawelcel/EasyPDM/main/docker-compose.yml
curl -O https://raw.githubusercontent.com/pawelcel/EasyPDM/main/.env.example
cp .env.example .env      # ustaw prawdziwe PDM_DB_PASSWORD
docker compose pull
docker compose up -d
```

> Repozytorium i oba obrazy są publiczne, więc ani `curl`, ani `docker compose pull` nie
> wymagają logowania. (Nowo opublikowany pakiet w GHCR startuje jako prywatny niezależnie od
> widoczności repo; oba zostały raz przełączone na publiczne w zakładce **Packages** przy repo →
> pakiet → **Package settings** → **Change visibility**. Nowy pakiet wymagałby tego samego.)

**Aktualizacja** tą ścieżką: `docker compose pull && docker compose up -d` — bez `git pull`
(nie ma czego pullować, nie masz tu repo), po prostu ściąga to, na co aktualnie wskazuje
`:latest` — czyli najnowsze WYDANE wydanie, niekoniecznie najnowszy commit na `main`.

### Linux — instalacja natywna jako usługa systemd (bez Dockera)

```bash
sudo ./install-easypdm-linux.sh
```

Jeden skrypt: instaluje PostgreSQL, jeśli go jeszcze nie ma (rozpoznaje `pacman`/`apt`/`dnf`
— na Arch/CachyOS dodatkowo sam inicjalizuje klaster, bo tamtejszy pakiet, w odróżnieniu od
Debiana/Fedory, nie robi tego automatycznie), zakłada własną rolę i bazę `easypdm` (losowe hasło, chyba że podasz je przez
`sudo PDM_DB_PASSWORD=...`; aktualizacja zostaje przy bazie, roli i haśle, których instalacja
już używa — odczytanych z `/etc/easypdm/easypdm.env`; `PDM_DB_NAME`/`PDM_DB_USER` wskazują inne.
Do 0.6 nazwy brzmiały `pdm`/`pdm_user`, tak jak w środowisku deweloperskim, więc na maszynie
programisty instalator przejmował tamtą bazę i zmieniał hasło jej roli),
buduje frontend i publikuje backend jako **self-contained pojedynczy plik wykonywalny**
(`dotnet publish -r linux-x64 --self-contained -p:PublishSingleFile=true` — gotowa usługa
NIE wymaga już zainstalowanego .NET-a, tylko sam czas budowy), zakłada dedykowane,
nieuprzywilejowane konto systemowe `easypdm`, i instaluje usługę systemd
(`easypdm.service`, autostart, `ProtectSystem=strict` + `ReadWritePaths` ograniczone do
`/var/lib/easypdm` — usługa nie może pisać nigdzie indziej w systemie). Po instalacji:
adres podany przez instalator (zwykle `http://localhost:5000`), status przez `systemctl status easypdm`, logi na żywo przez
`journalctl -u easypdm -f` (niezależnie od własnego dziennika aplikacji w Ustawienia ->
Logi). Odinstalowanie: `sudo ./uninstall-easypdm-linux.sh` na początku pyta, czy usunąć też bazę,
rolę i całą zawartość `/var/lib/easypdm` — domyślnie nie, z dodatkowym ostrzeżeniem, gdy baza nie
nazywa się `easypdm`, bo wtedy może służyć czemuś innemu. Bez terminala dane zostawia;
`sudo PDM_REMOVE_DATA=yes|no` rozstrzyga bez pytania. Samego PostgreSQL nie usuwa nigdy.

Schemat i migracje nadają uprawnienia `TO CURRENT_USER`, a nie roli o konkretnej nazwie — dzięki temu instalacja natywna może mieć własną rolę: każde wdrożenie wykonuje je rolą aplikacji. Kopia zapasowa zachowuje uprawnienia pod nazwą roli instalacji, z której pochodzi, więc przywrócenie jej w instalacji z rolą o innej nazwie (`pdm_user` z Dockera do instalacji z `easypdm` albo odwrotnie) nie jest jeszcze obsługiwane.

**Port, język, uwierzytelnianie PostgreSQL.** Świeża instalacja słucha na pierwszym wolnym porcie od 5000 (zwykle na samym 5000); aktualizacja zostawia port, na którym usługa już działa, żeby zakładki, makra CAD i inne komputery dalej trafiały; `sudo PDM_PORT=8080 ./install-easypdm-linux.sh` ustawia go jawnie, także przy aktualizacji. Sukces jest ogłaszany dopiero wtedy, gdy na tym porcie odpowiada samo EasyPDM — sprawdzany jest tytuł strony, więc inny program trzymający port się nie liczy. Do wersji 0.7 port był na sztywno 5000, a skrypt pisał, że usługa działa, nawet gdy padła na porcie zajętym przez kogoś innego. Komunikaty idą w języku systemu (polski, niemiecki, w pozostałych przypadkach angielski, według tych samych reguł co instalator dockerowy), a `sudo EASYPDM_LANG=en ./install-easypdm-linux.sh` wymusza język — zmienna stoi po `sudo`, które przepuszcza `LANG`, `LANGUAGE` i `LC_*`, ale inne odrzuca. Na Archu/CachyOS klaster zakładany przez instalator używa `peer` dla połączeń lokalnych i `scram-sha-256` przez TCP; gołe `initdb` ustawia `trust`, przy którym każdy użytkownik maszyny mógł się połączyć jako dowolna rola, łącznie z `postgres`. Klastry założone przed 0.7 zostają bez zmian — sprawdź `/var/lib/postgres/data/pg_hba.conf`.

**Aktualizacja**: `git pull`, potem `sudo ./install-easypdm-linux.sh` ponownie — wykrywa istniejącą
bazę/konto (pomija ich zakładanie), przebudowuje i podmienia tylko aplikację, jawnie
**restartuje usługę** (`systemctl restart`, nie tylko `enable --now`, które na już
uruchomionej usłudze nic by nie zrobiło). Nowe migracje bazy program stosuje sam
automatycznie przy starcie — nic dodatkowego nie trzeba robić ręcznie.

> Z klonu repozytorium skrypt buduje ze źródeł (jak `run.sh`, tylko jako trwała usługa zamiast
> procesu na pierwszym planie); gotowa paczka niżej pomija budowanie. Obie drogi przechodzą w
> CI na czystym Ubuntu od początku do końca — instalacja, sprawdzenie, że usługa odpowiada,
> aktualizacja, odinstalowanie (`test-linux-installer.yml` dla klonu, `build-linux-package.yml`
> dla paczki).

#### Gotowa paczka (bez lokalnego .NET SDK/Node.js)

`.github/workflows/build-linux-package.yml` buduje frontend i self-contained backend na
runnerze Ubuntu GitHuba i pakuje je razem z
`install-easypdm-linux.sh`/`uninstall-easypdm-linux.sh`/`db/schema.sql` w jeden plik
`EasyPDM-Linux-x64_v<wersja>.tar.gz` (numer wersji z `MyAppVersion` w
`packaging/windows/EasyPDM.iss`). Paczka jest dołączana do każdego wydania. Maszyna docelowa
potrzebuje wtedy tylko `sudo`, bez `.NET SDK` i `Node.js`:

```bash
mkdir easypdm
tar xzf EasyPDM-Linux-x64_v<wersja>.tar.gz -C easypdm   # archiwum nie ma folderu nadrzędnego
cd easypdm
sudo ./install-easypdm-linux.sh
```

`install-easypdm-linux.sh` wykrywa dołączony, już zbudowany folder `publish/`
(`PACKAGE_MODE=1`) i pomija budowanie — cała reszta (PostgreSQL, usługa systemd, aktualizacja
przez ponowne uruchomienie skryptu z nowszej paczki) działa tak, jak opisano wyżej.

### Windows — instalator (`.exe`, Inno Setup)

**Najprościej: `.github/workflows/build-windows-installer.yml`** buduje gotowy
`EasyPDM_Windows_v<wersja>.exe` (numer wersji z `MyAppVersion`/`OutputBaseFilename` w
`packaging/windows/EasyPDM.iss`) automatycznie na windowsowym runnerze GitHuba (ma Inno
Setup Compiler fabrycznie) przy każdym pushu dotykającym backendu/frontendu/instalatora —
nie trzeba mieć Windows ani Inno Setup lokalnie. Uruchom ręcznie przez `gh workflow run
build-windows-installer.yml`, poczekaj (`gh run watch`), pobierz artefakt (`gh run download
<id> -n EasyPDM_Windows_v<wersja>`).

Alternatywnie, do zbudowania lokalnie na maszynie z Windows (.NET 10 SDK + Node.js +
[Inno Setup Compiler](https://jrsoftware.org/isinfo.php)):

```powershell
powershell -ExecutionPolicy Bypass -File packaging\windows\build.ps1
iscc packaging\windows\EasyPDM.iss
```

Powstaje `packaging\windows\Output\EasyPDM_Windows_v<wersja>.exe`. Instalator: sprawdza, czy
PostgreSQL jest już zainstalowany (jeśli nie — kieruje na stronę pobierania i przerywa,
świadomie NIE próbuje cicho doinstalować kilkusetmegabajtowego instalatora PostgreSQL w
tle), pyta o hasło superużytkownika `postgres` (jednorazowo, do założenia własnej roli
i bazy `easypdm` — samo hasło nigdzie nie jest zapisywane; do 0.6 nazwy brzmiały
`pdm`/`pdm_user`, tak jak w środowisku deweloperskim, więc na maszynie programisty instalator
przejmował jego bazę i zmieniał hasło jego roli), zakłada schemat, zapisuje
`appsettings.Production.json` z resztą ustawień (magazyn/kopie/logi w
`%ProgramData%\EasyPDM`), rejestruje `EasyPDM.Api.exe` jako **usługę Windows**
(autostart, działa w tle bez okna konsoli) i tworzy skrót otwierający
`http://localhost:5000`. Odinstalowanie zatrzymuje i usuwa usługę (standardowy deinstalator
Inno Setup), ale celowo zostawia bazę danych i `%ProgramData%\EasyPDM`: w odróżnieniu od
Linuksa usunięcie bazy wymagałoby hasła superużytkownika `postgres`. Na koniec mówi, co
zostało i jak to usunąć ręcznie (`DROP DATABASE` i `DROP ROLE` z nazwami tej instalacji).

**Aktualizacja**: zbuduj nowy `EasyPDM_Windows_v<wersja>.exe` (jak wyżej) i uruchom go
ponownie. Istniejąca instalacja jest wykrywana po stałym `AppId` (klucz Uninstall w
rejestrze), więc Inno podmienia ją W MIEJSCU zamiast instalować obok. Aktualizacja **nie
pyta o hasło superużytkownika `postgres`** — instalator odczytuje bazę, rolę i jej hasło z
`appsettings.Production.json` poprzedniej instalacji i w ogóle nie dotyka roli ani bazy,
więc hasło roli ZOSTAJE bez zmian (nic, co łączy się do tej bazy poza EasyPDM — skrypty
kopii, pgAdmin — nie przestaje działać). `PrepareToInstall` zatrzymuje usługę PRZED podmianą
plików (inaczej Windows zablokowałby nadpisanie działającego `.exe`) i uruchamia ją z
powrotem zamiast rejestrować od nowa. Nowe migracje bazy program stosuje sam przy starcie, a
ustawienia zmienione w aplikacji (np. lokalizacja magazynu plików) przeżywają aktualizację —
siedzą w `appsettings.Local.json`, a instalator pisze tylko `Production.json`.

Instalacja **starszej** wersji na nowszej jest odrzucana z komunikatem: migracje bazy idą
wyłącznie w przód, więc starszy program nie umiałby odczytać już zmigrowanego schematu.

> Skrypt `.iss` faktycznie się kompiluje (zweryfikowane prawdziwym Inno Setup Compilerem w
> CI, nie tylko przeglądem kodu) — po drodze złapane i poprawione 5 realnych błędów
> specyficznych dla dialektu Pascal Script Inno Setup (m.in. brak lokalnych sekcji `const`
> w funkcjach, `LoadStringFromFile` wymagające `AnsiString`, brak `Randomize`/`RandSeed`/
> `GetTickCount` — nie ma żadnego udokumentowanego sposobu na ręczne zasianie wbudowanego
> `Random`, więc korzysta z niego wprost). `build-windows-installer.yml` instaluje też wynik na
> runnerze Windows z PostgreSQL, dwa razy (świeża instalacja i symulowana aktualizacja), i
> sprawdza, że usługa startuje, a serwer odpowiada.

Pierwsze logowanie: **`admin` / `admin`** (konto zakładane automatycznie, jeśli tabela
`users` jest pusta — zob. "Logowanie, role i dostęp do projektów" wyżej). Zmień hasło od
razu po zalogowaniu.

## Znane ograniczenia

1. **Upload domyślnie nie jest ograniczony** — przechodzi każdy typ i rozmiar pliku, dopóki
   administrator nie ustawi „Dozwolonych typów plików” (zob. wyżej).
2. **Magazyn plików (`storage/`) to zwykły folder na dysku serwera.** Backup/restore z
   poziomu Ustawień pakuje `pg_dump` bazy razem z magazynem plików w jeden ZIP; można go
   pobrać ręcznie albo włączyć automatyczną kopię (Ustawienia -> Magazyn plików ->
   Automatyczna kopia zapasowa) z wyborem częstotliwości (codziennie/co tydzień/co miesiąc)
   oraz dnia i godziny — sprawdzane co minutę przez `ScheduledBackupService` w tle, zapisywane
   do osobnego katalogu `backups/` (niezależnego od `storage/`, żeby kopia nie pakowała samej
   siebie), z konfigurowalną liczbą przechowywanych ostatnich kopii (domyślnie 14 — starsze
   są automatycznie kasowane). Przywracanie uruchamia `pg_restore` rolą z connection stringa
   z `--no-owner --no-privileges` (kopia z innego wdrożenia ma innego właściciela i inne
   GRANT-y), po czym od razu wykonuje zaległe migracje, więc kopia ze starszej wersji działa
   bez restartu. Ścieżki plików w bazie są bezwzględne, dlatego ZIP kopii zawiera
   `storage-root.txt`, a przywracanie przepisuje każdą kolumnę ścieżek z
   `StoragePaths.FileTables` na magazyn tego serwera; w starszych kopiach bez tego pliku
   każda ścieżka jest odnajdywana po końcówce w przywróconym magazynie. Przenoszenie magazynu
   korzysta z tej samej listy tabel. Jeden plik CAD na rewizję wynika z nazw nadawanych przez makra
   (`nazwa rekordu.REWIZJA.rozszerzenie`, w każdej integracji CAD, przy wysyłce HTTP albo, w
   makrach SolidWorks i Inventor, przy rejestracji w `storage/components/`): ta sama nazwa zastępuje plik tej rewizji, a nowa
   staje obok. Plik dołączony ręcznie do miejsca CAD pod tą samą nazwą zastępuje poprzedni,
   niezależnie od jego rewizji.
3. **Historia obejmuje tylko elementy.** Utworzenie elementu, zmiany statusu, komentarze do
   rewizji, załączniki, blokada/zwolnienie właściciela oraz zmiany nazwy, właściwości i tagów
   (`item_change_history`, migracja 077) zapisują, kto to zrobił — widać to w „Historii";
   edycja BOM, przenoszenie w strukturze i zmiany projektu czy klienta — nie. Zmiana
   właściwości lub nazwy trafia do historii tylko wtedy, gdy wartość naprawdę się zmienia
   (porównanie `jsonb`, więc `1.50` to `1.5`), więc masa i materiał wysyłane przez makro CAD
   przy każdym zapisie niczego nie dodają.
4. **W Dockerze „Zmień lokalizację” magazynu plików (Ustawienia -> Magazyn plików) nie
   przetrwa przebudowania obrazu** — ta operacja zapisuje nową ścieżkę do
   `appsettings.Local.json` w folderze aplikacji kontenera `api` (poza wolumenem `pdm-data`), więc po
   `docker compose up --build` wraca do wartości ze zmiennej środowiskowej `StorageRoot`
   ustawionej w `Dockerfile`. Sama zmiana lokalizacji API działa poprawnie w trakcie życia
   kontenera — problem dotyczy tylko trwałości tego ustawienia między przebudowaniami.
