-- Uprawnienia nadawane są roli, która WYKONUJE ten plik (GRANT ... TO CURRENT_USER), a nie roli
-- o wpisanej na sztywno nazwie. Każde wdrożenie ładuje schemat rolą aplikacji — Docker jako
-- POSTGRES_USER=pdm_user, Windows przez "psql -U pdm_user", instalacja natywna Linux jako swoja
-- rola "easypdm" — a migracje wykonuje MigrationRunner na połączeniu aplikacji. Do 0.6 było tu
-- "TO pdm_user", przez co własna rola instalacji natywnej nie mogła działać: migracje przy starcie
-- padały na nieistniejącej roli, a usługa nie wstawała.
-- Schemat bazy danych systemu PDM
-- Uruchom jako: psql -U <user> -d <database> -f schema.sql

CREATE EXTENSION IF NOT EXISTS "pgcrypto"; -- dla gen_random_uuid()

-- The time of a history entry: when its transaction made the first one, after it got hold of the
-- item. now() is when the transaction began, and put changes made at once in the wrong order.
CREATE OR REPLACE FUNCTION change_time() RETURNS timestamptz
LANGUAGE plpgsql VOLATILE AS $$
DECLARE
    t text := current_setting('easypdm.change_time', true);
BEGIN
    IF t IS NULL OR t = '' THEN
        t := clock_timestamp()::text;
        PERFORM set_config('easypdm.change_time', t, true);
    END IF;
    RETURN t::timestamptz;
END
$$;

-- ============================================================
-- Użytkownicy
-- ============================================================
CREATE TABLE users (
    id            UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    username      TEXT NOT NULL UNIQUE,
    display_name  TEXT NOT NULL,
    -- Imię i nazwisko (do tabelki rysunkowej) — wymagane przy zakładaniu konta przez API;
    -- NULL tylko na kontach sprzed migracji 066 i na domyślnym "admin", dopóki ich nie uzupełnić.
    first_name    TEXT,
    last_name     TEXT,
    email         TEXT,
    password_hash TEXT NOT NULL,
    role          TEXT NOT NULL DEFAULT 'user' CHECK (role IN ('admin', 'user'))
);

-- Sesje logowania. Ciasteczko httpOnly "pdm_session" trzyma losowy token; tabela tylko jego
-- skrót SHA-256 (zob. migracja 073), więc odczyt tabeli nie daje działających sesji.
CREATE TABLE sessions (
    token_hash TEXT PRIMARY KEY,
    user_id    UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    created_at TIMESTAMPTZ DEFAULT now(),
    expires_at TIMESTAMPTZ NOT NULL
);

CREATE INDEX idx_sessions_user ON sessions (user_id);
GRANT SELECT, INSERT, UPDATE, DELETE ON sessions TO CURRENT_USER;

-- ============================================================
-- Projekty (kontener grupujący elementy)
-- ============================================================
CREATE TABLE projects (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name        TEXT NOT NULL UNIQUE,
    description TEXT,
    client      TEXT,  -- wolny tekst, historyczny -- nowe projekty łączy się z klientem przez client_id (patrz sekcja Klienci, kolumna dołożona niżej przez ALTER TABLE, bo clients jest zdefiniowane dalej w pliku)
    start_date  DATE,
    end_date    DATE,
    created_at  TIMESTAMPTZ DEFAULT now(),
    is_sample   BOOLEAN NOT NULL DEFAULT false  -- projekt startowy zasiany przez EnsureSampleProjectAsync (Program.cs)
);

-- Tokeny makr CAD: osobne od sesji przeglądarki, odwoływalne, w bazie tylko skrót SHA-256
-- (zob. migracja 071).
CREATE TABLE macro_tokens (
    id            UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id       UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    token_hash    TEXT NOT NULL UNIQUE,
    client        TEXT NOT NULL,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    last_used_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    expires_at    TIMESTAMPTZ NOT NULL
);

CREATE INDEX macro_tokens_user_idx ON macro_tokens (user_id);

-- Przypisania użytkowników do projektów — zwykły użytkownik ("user") widzi i może
-- przeglądać strukturę tylko przypisanych projektów; administrator zawsze widzi wszystko
-- (sprawdzane w kodzie aplikacji, nie tutaj).
CREATE TABLE project_users (
    project_id UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    user_id    UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    PRIMARY KEY (project_id, user_id)
);

GRANT SELECT, INSERT, DELETE ON project_users TO CURRENT_USER;

-- ============================================================
-- Elementy (pliki CAD i powiązane dokumenty)
-- ============================================================
-- Text GET /api/items searches in (migration 097); items_all.search_text below keeps it.
-- One line per searchable value: the name, the number as typed (C14), the number as shown with
-- the name (C000014(Shaft), ItemNumbering.RecordName) and every string VALUE in the properties, nested ones included -- never
-- the keys, or "name" and "text" would find nearly every item.
-- Only pg_catalog functions here: pg_restore runs it with an empty search_path.
-- The collation is named, so that "śruba" finds "Śruba" also under the C locale (migration 098);
-- fold_case() is the same comparison for queries.
DO $do$
DECLARE
    -- pg_c_utf8 is part of PostgreSQL 17+; older servers have ICU's und-x-icu. A server with
    -- neither (or a database that is not UTF-8) keeps lower() as its locale has it.
    coll text := (
        SELECT ' COLLATE pg_catalog.' || quote_ident(collname)
        FROM pg_catalog.pg_collation
        WHERE collnamespace = 'pg_catalog'::regnamespace AND collname IN ('pg_c_utf8', 'und-x-icu')
          AND collencoding IN (-1, (SELECT encoding FROM pg_catalog.pg_database WHERE datname = current_database()))
        ORDER BY collname = 'pg_c_utf8' DESC LIMIT 1);
BEGIN
    EXECUTE format($f$
CREATE OR REPLACE FUNCTION fold_case(value text)
RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$ SELECT lower(value%s) $$
    $f$, coll);

    EXECUTE format($f$
CREATE OR REPLACE FUNCTION item_search_text(file_name text, prefix text, number integer, digits integer, properties jsonb)
RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT lower((
        COALESCE(file_name, '')
        || COALESCE(E'\n' || COALESCE(prefix, '') || CASE WHEN digits < 0 THEN to_hex(number) ELSE number::text END, '')
        || COALESCE(E'\n' || COALESCE(prefix, '')
               || CASE WHEN digits < 0 THEN lpad(to_hex(number), GREATEST(-digits, length(to_hex(number))), '0')
                       ELSE lpad(number::text, GREATEST(COALESCE(digits, 0), length(number::text)), '0') END
               || '(' || COALESCE(file_name, '') || ')', '')
        || COALESCE(E'\n' || (
               SELECT string_agg(v #>> '{}', E'\n')
               FROM jsonb_path_query(COALESCE(properties, '{}'::jsonb), 'strict $.**') v
               WHERE jsonb_typeof(v) = 'string'), ''))%s)
$$
    $f$, coll);
END
$do$;

-- The number as shown, the counterpart of ItemNumbering.Label; a negative `digits` means
-- hexadecimal (migration 102).
CREATE OR REPLACE FUNCTION item_number_label(prefix text, number integer, digits integer)
RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT COALESCE(prefix, '') || CASE
        WHEN digits < 0 THEN lpad(upper(to_hex(number)), GREATEST(-digits, length(to_hex(number))), '0')
        ELSE lpad(number::text, GREATEST(COALESCE(digits, 0), length(number::text)), '0') END
$$;

-- Tabela nazywa się items_all, a `items` to widok elementów SPOZA kosza (migracja 089) --
-- cały kod czyta i pisze `items`; items_all nazywa tylko to, co musi widzieć kosz.
CREATE TABLE items_all (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    project_id          UUID REFERENCES projects(id) ON DELETE CASCADE, -- NULL = element bez projektu, widoczny tylko przez "Cała baza"
    item_type           TEXT NOT NULL DEFAULT 'file'
                            CONSTRAINT items_item_type_check CHECK (item_type IN ('folder', 'part', 'file', 'assembly', 'drawing')),
    item_number         INTEGER,                -- numer nadawany automatycznie Częściom i Złożeniom (item_number_seq)
    item_number_prefix  TEXT,                    -- opcjonalny prefiks-litera, zamrożony przy tworzeniu wg rodzaju + item_number_prefixes
    item_number_digits  INTEGER,                 -- dopełnienie numeru zerami, zamrożone przy tworzeniu wg system_state.item_number_digits; NULL = bez dopełniania; ujemne = zapis szesnastkowy (migracja 102)
    item_number_with_name BOOLEAN,               -- czy nazwa elementu wchodzi w nazwę rekordu, zamrożone przy tworzeniu; NULL = wchodzi
    file_path           TEXT UNIQUE,             -- ścieżka w wewnętrznym magazynie API; puste dla folderów/Części (to kontenery bez własnego pliku)
    file_name           TEXT NOT NULL,           -- nazwa pliku (dla typu 'file') albo nazwa folderu/Części
    file_type           TEXT,                    -- sldprt, sldasm, slddrw, step, dxf... — puste dla folderów/Części
    file_hash           TEXT,
    file_size           BIGINT,
    created_at          TIMESTAMPTZ DEFAULT now(),
    modified_at         TIMESTAMPTZ,
    last_scanned_at     TIMESTAMPTZ,            -- zostaje na przyszłość: wypełni to skaner/wtyczka CAD, nie wypełniane przy ręcznym dodaniu
    properties          JSONB DEFAULT '{}',
    show_in_tree        BOOLEAN NOT NULL DEFAULT true,  -- dla elementów bez rodzica: czy pokazywać jako korzeń w drzewku
    status              TEXT CHECK (status IN ('w_pracy', 'sprawdzany', 'wydany', 'anulowana')),  -- tylko dla part/assembly
    revision_number     INTEGER,                    -- tylko dla part/assembly, rośnie przy przejściu wydany -> w_pracy
    root_position       INTEGER NOT NULL DEFAULT 1,  -- kolejność wśród korzeni tego samego projektu (przeciąganie w drzewku)
    owner_id            UUID REFERENCES users(id) ON DELETE SET NULL,  -- właściciel part/assembly — patrz owner_locked
    owner_locked        BOOLEAN NOT NULL DEFAULT false,  -- gdy true, tylko owner_id może edytować (nawet admin nie omija)
    created_by          UUID REFERENCES users(id) ON DELETE SET NULL,  -- kto utworzył element (niezmienne, w odróżnieniu od owner_id)
    -- Kosz (migracja 089): kiedy, kto i w którym usunięciu element trafił do kosza; NULL = nie w koszu.
    deleted_at          TIMESTAMPTZ,
    deleted_by          UUID REFERENCES users(id) ON DELETE SET NULL,
    deleted_batch       UUID,
    search_text         TEXT GENERATED ALWAYS AS (item_search_text(file_name, item_number_prefix, item_number, item_number_digits, properties)) STORED,
    revision_in_file_name BOOLEAN             -- whether the CAD files carry the revision in their name, fixed at creation (migration 106); NULL = they do
);

CREATE SEQUENCE item_number_seq START 1;

CREATE INDEX idx_items_number_label
    ON items_all (fold_case(item_number_label(item_number_prefix, item_number, item_number_digits)));

-- The next number whose label nobody has. Item 16 written in hexadecimal is "10", which item 10
-- may be called already, and two items of one name would share one file name in a CAD folder.
CREATE OR REPLACE FUNCTION next_item_number(prefix text, digits integer)
RETURNS integer LANGUAGE plpgsql VOLATILE AS $$
DECLARE n integer;
BEGIN
    LOOP
        n := nextval('item_number_seq');
        EXIT WHEN NOT EXISTS (
            SELECT 1 FROM items_all i
            WHERE fold_case(item_number_label(i.item_number_prefix, i.item_number, i.item_number_digits))
                  = fold_case(item_number_label(prefix, n, digits)));
    END LOOP;
    RETURN n;
END
$$;
GRANT USAGE, SELECT ON SEQUENCE item_number_seq TO CURRENT_USER;

CREATE INDEX idx_items_properties ON items_all USING GIN (properties);
CREATE INDEX idx_items_file_type ON items_all (file_type);
CREATE INDEX idx_items_project ON items_all (project_id);
CREATE INDEX idx_items_item_number ON items_all (item_number);
-- The first 200 characters only: a B-tree refuses a value over about 2.7 kB, and names have no
-- limit. Queries order by the same expression first, then by the whole name.
CREATE INDEX idx_items_name ON items_all (left(file_name, 200)) WHERE deleted_at IS NULL;
CREATE INDEX idx_items_all_deleted_batch ON items_all (deleted_batch) WHERE deleted_batch IS NOT NULL;

-- Widok elementów spoza kosza. Automatycznie aktualizowalny: INSERT/UPDATE/DELETE/RETURNING
-- przechodzą do items_all z jej wartościami domyślnymi. Migracja zmieniająca kolumny musi
-- zmienić items_all i utworzyć widok na nowo (`SELECT *` rozwija się raz, przy tworzeniu).
CREATE VIEW items AS SELECT * FROM items_all WHERE deleted_at IS NULL;

-- Jedno usunięcie do kosza: co usunięto (root_item_id) i kiedy; elementy, które poszły razem
-- z nim, mają ten sam id w items_all.deleted_batch.
CREATE TABLE recycle_bin_batches (
    id            UUID PRIMARY KEY,
    root_item_id  UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    deleted_at    TIMESTAMPTZ NOT NULL DEFAULT change_time(),
    deleted_by    UUID REFERENCES users(id) ON DELETE SET NULL
);

-- Powiązania struktury zabrane z item_relations przy usunięciu do kosza, do odtworzenia.
-- Bez kluczy obcych: drugi koniec mógł w międzyczasie zniknąć na dobre.
CREATE TABLE recycle_bin_relations (
    batch_id   UUID NOT NULL REFERENCES recycle_bin_batches(id) ON DELETE CASCADE,
    parent_id  UUID NOT NULL,
    child_id   UUID NOT NULL,
    quantity   NUMERIC,
    position   INTEGER NOT NULL,
    in_history BOOLEAN NOT NULL DEFAULT false, -- the history says the deletion broke this link
    PRIMARY KEY (batch_id, parent_id, child_id)
);

-- ============================================================
-- Tagi
-- ============================================================
CREATE TABLE tags (
    id   SERIAL PRIMARY KEY,
    name TEXT NOT NULL UNIQUE
);

-- ============================================================
-- Materiały (katalog do wyboru w Części, zarządzany z panelu bocznego)
-- ============================================================
CREATE TABLE materials (
    id            SERIAL PRIMARY KEY,
    name          TEXT NOT NULL UNIQUE,
    group_name    TEXT,  -- czysto porządkowe/filtrujące, nigdy nie trafia do właściwości Części
    subgroup_name TEXT   -- jw., podrzędne wobec grupy
);

-- ============================================================
-- Obróbki (katalog z menu "Obróbka"; elementy wykonywane zapisują wybrane obróbki w
-- properties.processes jako {id, name, description}). Nazwa i opis są w process_texts, osobno
-- dla każdego języka dokumentacji (tabela niżej, po project_languages). Nazwa NIE jest
-- unikalna: ten sam proces ("Hartowanie") może mieć kilka wariantów z różnym opisem.
-- ============================================================
CREATE TABLE processes (
    id              SERIAL PRIMARY KEY,
    for_parts       BOOLEAN NOT NULL DEFAULT true,   -- czy obróbkę można wybrać w Części
    for_assemblies  BOOLEAN NOT NULL DEFAULT false,  -- czy obróbkę można wybrać w Złożeniu
    CHECK (for_parts OR for_assemblies)
);

-- ============================================================
-- Języki projektu (Ustawienia -> Język -> Języki projektu): języki dokumentacji firmy,
-- niezależne od języka interfejsu. Skrót 1-3 wielkie litery, unikalny; nazwa unikalna bez
-- względu na wielkość liter. Dokładnie jeden jest domyślnym językiem dokumentacji.
-- ============================================================
CREATE TABLE project_languages (
    id          SERIAL PRIMARY KEY,
    name        TEXT NOT NULL,
    code        TEXT NOT NULL UNIQUE CHECK (code ~ '^[A-Z]{1,3}$'),
    is_default  BOOLEAN NOT NULL DEFAULT false
);

CREATE UNIQUE INDEX project_languages_name_lower_idx ON project_languages (lower(name));
CREATE UNIQUE INDEX project_languages_one_default_idx ON project_languages (is_default) WHERE is_default;

INSERT INTO project_languages (name, code, is_default) VALUES ('English', 'EN', true), ('Polish', 'PL', false);

-- Języki projektu: główny (każdy projekt, domyślnie język domyślny z chwili utworzenia) oraz
-- czy projekt jest wielojęzyczny i w jakich językach (lista zawiera też główny; jednojęzyczny
-- ma ją pustą). Użytego języka nie da się usunąć (RESTRICT). Kolumny dokładane tutaj, bo
-- project_languages musi już istnieć.
CREATE FUNCTION default_project_language_id() RETURNS INTEGER
LANGUAGE sql STABLE AS $$ SELECT id FROM project_languages WHERE is_default $$;

ALTER TABLE projects ADD COLUMN main_language_id INTEGER NOT NULL
    DEFAULT default_project_language_id() REFERENCES project_languages(id) ON DELETE RESTRICT;
ALTER TABLE projects ADD COLUMN multilingual BOOLEAN NOT NULL DEFAULT false;

CREATE TABLE project_language_links (
    project_id   UUID    NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    language_id  INTEGER NOT NULL REFERENCES project_languages(id) ON DELETE RESTRICT,
    PRIMARY KEY (project_id, language_id)
);

-- Podpisy w dokumentach (nagłówki CSV, pola tabelki rysunkowej) zmienione przez administratora,
-- per język dokumentacji; brak wiersza = podpis wbudowany (zob. migracja 069, DocumentLabels.cs).
CREATE TABLE document_labels (
    language_id  INTEGER NOT NULL REFERENCES project_languages(id) ON DELETE CASCADE,
    key          TEXT NOT NULL,
    text         TEXT NOT NULL CHECK (btrim(text) <> ''),
    PRIMARY KEY (language_id, key)
);

-- Nazwa i opis obróbki w każdym języku dokumentacji (zob. migracja 065). Katalog pokazuje
-- wersję w domyślnym języku, a gdy jej brak -- tekst z innego języka.
CREATE TABLE process_texts (
    process_id   INTEGER NOT NULL REFERENCES processes(id) ON DELETE CASCADE,
    language_id  INTEGER NOT NULL REFERENCES project_languages(id) ON DELETE CASCADE,
    name         TEXT NOT NULL CHECK (btrim(name) <> ''),
    description  TEXT,
    PRIMARY KEY (process_id, language_id)
);

-- ============================================================
-- Producenci (katalog z osobami kontaktowymi, zarządzany z panelu bocznego)
-- ============================================================
CREATE TABLE manufacturers (
    id   SERIAL PRIMARY KEY,
    name TEXT NOT NULL UNIQUE
);

-- ============================================================
-- Mapowanie rodzaj -> prefiks numeru (Ustawienia -> Nazewnictwo). Brak wiersza dla
-- danego rodzaju = brak prefiksu. Odczytywane WYŁĄCZNIE w momencie tworzenia elementu
-- (zob. item_number_prefix w items) — zmiana tu nie wpływa na już istniejące elementy.
-- ============================================================
CREATE TABLE item_number_prefixes (
    rodzaj TEXT PRIMARY KEY,
    prefix TEXT NOT NULL CHECK (char_length(prefix) BETWEEN 1 AND 4)
);
GRANT SELECT, INSERT, UPDATE, DELETE ON item_number_prefixes TO CURRENT_USER;

CREATE TABLE manufacturer_contacts (
    id              SERIAL PRIMARY KEY,
    manufacturer_id INTEGER NOT NULL REFERENCES manufacturers(id) ON DELETE CASCADE,
    first_name      TEXT,
    last_name       TEXT,
    phone           TEXT,
    position        TEXT,
    email           TEXT,
    address         TEXT
);

CREATE INDEX idx_manufacturer_contacts_manufacturer ON manufacturer_contacts (manufacturer_id);

-- Serie/typy produktów producenta (np. "Łożyska walcowe") i ich opcjonalne podtypy (np.
-- "NU", "NJ") -- do wyboru przy elemencie ZAKUPOWYM obok samego producenta i do
-- filtrowania w widoku "Cała baza". Element trzyma tylko NAZWY w properties.productType /
-- properties.productSubtype (tak samo jak nazwę producenta), bez kluczy obcych -- te
-- tabele są katalogiem podpowiedzi, nie właścicielem tej relacji.
CREATE TABLE manufacturer_product_types (
    id              SERIAL PRIMARY KEY,
    manufacturer_id INTEGER NOT NULL REFERENCES manufacturers(id) ON DELETE CASCADE,
    name            TEXT NOT NULL,
    UNIQUE (manufacturer_id, name)
);

CREATE INDEX idx_manufacturer_product_types_manufacturer
    ON manufacturer_product_types (manufacturer_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON manufacturer_product_types TO CURRENT_USER;
GRANT USAGE, SELECT ON SEQUENCE manufacturer_product_types_id_seq TO CURRENT_USER;

-- Podtyp zawsze należy do konkretnej serii/typu (FK do typu, nie do producenta) -- element
-- może wskazać sam typ albo typ + podtyp, nigdy sam podtyp.
CREATE TABLE manufacturer_product_subtypes (
    id              SERIAL PRIMARY KEY,
    product_type_id INTEGER NOT NULL REFERENCES manufacturer_product_types(id) ON DELETE CASCADE,
    name            TEXT NOT NULL,
    UNIQUE (product_type_id, name)
);

CREATE INDEX idx_manufacturer_product_subtypes_type
    ON manufacturer_product_subtypes (product_type_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON manufacturer_product_subtypes TO CURRENT_USER;
GRANT USAGE, SELECT ON SEQUENCE manufacturer_product_subtypes_id_seq TO CURRENT_USER;

-- ============================================================
-- Klienci (katalog z osobami kontaktowymi i własną strukturą plików, zarządzany z panelu
-- bocznego) -- celowo izolowane od items/item_relations, patrz komentarz przy client_nodes.
-- ============================================================
CREATE TABLE clients (
    id       SERIAL PRIMARY KEY,
    name     TEXT NOT NULL UNIQUE,
    location TEXT
);

-- Nazwa 2 klienta -- 1:N (nie kolumna 1:1 na clients), bo jeden klient może mieć kilka
-- drugich nazw/wariantów handlowych (np. różne spółki-córki tego samego "Bosch"), tak samo
-- jak manufacturer_product_types rozwiązuje wiele typów produktu jednego producenta.
-- Element trzyma tylko NAZWĘ wybranej nazwy 2 w properties.clientName2, bez klucza obcego.
CREATE TABLE client_name2 (
    id        SERIAL PRIMARY KEY,
    client_id INTEGER NOT NULL REFERENCES clients(id) ON DELETE CASCADE,
    name2     TEXT NOT NULL,
    location  TEXT,
    UNIQUE (client_id, name2)
);

CREATE INDEX idx_client_name2_client ON client_name2 (client_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON client_name2 TO CURRENT_USER;
GRANT USAGE, SELECT ON SEQUENCE client_name2_id_seq TO CURRENT_USER;

-- name2_id NULL -- kontakt należy do samego klienta (rodzica), odziedziczony (tylko do
-- odczytu z tego poziomu) przez KAŻDĄ jego Nazwę 2. name2_id ustawiony -- kontakt należy
-- WYŁĄCZNIE do tej jednej Nazwy 2, niewidoczny gdzie indziej.
CREATE TABLE client_contacts (
    id         SERIAL PRIMARY KEY,
    client_id  INTEGER NOT NULL REFERENCES clients(id) ON DELETE CASCADE,
    name2_id   INTEGER REFERENCES client_name2(id) ON DELETE CASCADE,
    first_name TEXT,
    last_name  TEXT,
    phone      TEXT,
    position   TEXT,
    email      TEXT,
    address    TEXT
);
CREATE INDEX idx_client_contacts_client ON client_contacts (client_id);
CREATE INDEX idx_client_contacts_name2 ON client_contacts (name2_id);

-- Jedna tabela z node_type CHECK ('folder'/'file'), analogicznie do items.item_type, ale
-- bez part/assembly/status/rewizji/właściciela/BOM -- tylko to, co faktycznie potrzebne
-- dla prostego drzewka dokumentów klienta (np. norm).
CREATE TABLE client_nodes (
    id         UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    client_id  INTEGER NOT NULL REFERENCES clients(id) ON DELETE CASCADE,
    name2_id   INTEGER REFERENCES client_name2(id) ON DELETE CASCADE,  -- NULL = klient (odziedziczone, tylko do odczytu, przez każdą Nazwę 2); nie-NULL = wyłącznie ta Nazwa 2
    parent_id  UUID REFERENCES client_nodes(id) ON DELETE CASCADE,
    node_type  TEXT NOT NULL CHECK (node_type IN ('folder', 'file')),
    name       TEXT NOT NULL,
    file_path  TEXT UNIQUE,   -- NULL dla folderów
    file_size  BIGINT,
    file_hash  TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CHECK (node_type = 'folder' OR file_path IS NOT NULL)
);
CREATE INDEX idx_client_nodes_client ON client_nodes (client_id);
CREATE INDEX idx_client_nodes_parent ON client_nodes (parent_id);
CREATE INDEX idx_client_nodes_name2 ON client_nodes (name2_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON clients, client_contacts, client_nodes TO CURRENT_USER;

-- projects.client_id dokłada się tutaj (ALTER, nie inline w CREATE TABLE projects wyżej),
-- bo clients musi już istnieć, żeby FK zadziałało -- projects jest zdefiniowane wcześniej
-- w tym pliku.
ALTER TABLE projects ADD COLUMN client_id INTEGER REFERENCES clients(id) ON DELETE SET NULL;
CREATE INDEX idx_projects_client ON projects (client_id);

-- Klient może mieć wiele Nazw 2 (client_name2, relacja 1:N) -- client_id samo nie wystarcza,
-- gdy projekt trzeba pokazać z konkretną Nazwą 2. ON DELETE SET NULL, jak wyżej.
ALTER TABLE projects ADD COLUMN client_name2_id INTEGER REFERENCES client_name2(id) ON DELETE SET NULL;
CREATE INDEX idx_projects_client_name2 ON projects (client_name2_id);

-- A closed project drops out of the "active projects" lists but is otherwise untouched --
-- its items stay fully searchable through "Whole database" and the flag can be toggled back.
ALTER TABLE projects ADD COLUMN closed BOOLEAN NOT NULL DEFAULT false;

-- Prowadzący projekt -- opiekun po stronie klienta, wybierany z jego listy kontaktów
-- (client_contacts): zarówno kontakty samego klienta (name2_id IS NULL) jak i kontakty
-- przypisane do konkretnej Nazwy 2 wskazanej wyżej (client_name2_id). Zgodność między tą
-- kolumną a client_name2_id pilnowana jest po stronie aplikacji, nie przez FK.
ALTER TABLE projects ADD COLUMN lead_contact_id INTEGER REFERENCES client_contacts(id) ON DELETE SET NULL;
CREATE INDEX idx_projects_lead_contact ON projects (lead_contact_id);

-- People on the client's side involved in a project, each with their role in it, next to the
-- project lead; from the same contacts as the lead (the client's own and its Name 2's), kept in
-- step by the application when the project's client or Name 2 changes. One person may hold
-- several roles (one row each), but not the same role twice (migrations 082, 083).
CREATE TABLE project_contacts (
    project_id  UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    contact_id  INTEGER NOT NULL REFERENCES client_contacts(id) ON DELETE CASCADE,
    role        TEXT NOT NULL DEFAULT '',
    added_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    id          BIGSERIAL PRIMARY KEY
);
CREATE INDEX idx_project_contacts_contact ON project_contacts (contact_id);
CREATE UNIQUE INDEX uq_project_contacts_role ON project_contacts (project_id, contact_id, role);
CREATE INDEX idx_project_contacts_project ON project_contacts (project_id);

-- The company's side of a project (migration 084): its lead among EasyPDM users and the people
-- taking part with their roles, picked from the users who can see the project and the
-- administrators; and who works on each assembly, from that team, one of them possibly leading.
ALTER TABLE projects ADD COLUMN lead_user_id UUID REFERENCES users(id) ON DELETE SET NULL;

CREATE TABLE project_team (
    id          BIGSERIAL PRIMARY KEY,
    project_id  UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    user_id     UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    role        TEXT NOT NULL DEFAULT '',
    added_at    TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX uq_project_team_role ON project_team (project_id, user_id, role);
CREATE INDEX idx_project_team_user ON project_team (user_id);

CREATE TABLE item_assignees (
    item_id   UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    user_id   UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    is_lead   BOOLEAN NOT NULL DEFAULT false,
    added_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (item_id, user_id)
);
CREATE UNIQUE INDEX uq_item_assignees_lead ON item_assignees (item_id) WHERE is_lead;
CREATE INDEX idx_item_assignees_user ON item_assignees (user_id);

-- Progress reports on an assembly by the people working on it, reviewed by the project's lead
-- (migration 086).
CREATE TABLE item_progress (
    id              BIGSERIAL PRIMARY KEY,
    item_id         UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    user_id         UUID REFERENCES users(id) ON DELETE SET NULL,
    note            TEXT NOT NULL,
    percent         INTEGER NOT NULL CHECK (percent BETWEEN 0 AND 100),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    review_status   TEXT CHECK (review_status IN ('accepted', 'remarks')),
    review_comment  TEXT,
    reviewed_by     UUID REFERENCES users(id) ON DELETE SET NULL,
    reviewed_at     TIMESTAMPTZ
);
CREATE INDEX idx_item_progress_item ON item_progress (item_id, created_at);

-- ============================================================
-- Powiadomienia -- zdarzenia dotyczące elementów/projektów/konta, adresowane do
-- konkretnego użytkownika, plus per-użytkownik wyłączenia poszczególnych typów.
-- ============================================================
CREATE TABLE notifications (
    id         UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id    UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    -- client_verification_* -- klient zgłosił uwagi albo zaakceptował wydaną Część/Złożenie.
    -- Dwa osobne typy, bo niosą inną pilność i każdy da się wyłączyć osobno; wpis "w trakcie
    -- weryfikacji" (bez wyniku) świadomie nie powiadamia, bo to tylko odnotowanie wysyłki.
    type       TEXT NOT NULL CHECK (type IN (
        'status_review', 'status_released', 'status_regressed', 'new_revision',
        'project_assigned', 'project_unassigned', 'project_deleted',
        'password_changed', 'low_disk_space', 'backup_incomplete', 'backup_failed', 'sample_project',
        'client_verification_needs_work', 'client_verification_verified',
        -- Raport z biegu makra CAD (wysyłka albo pobieranie -- rozróżnia data->>'kind').
        -- Zastąpił blokujące okno w CAD-zie, które po oddaniu fokusu przeglądarce wisiało
        -- za nią niewidoczne. Zob. db/migrations/058.
        'cad_transfer_finished',
        -- Przypisanie do pracy nad złożeniem (item_assignees, migracje 084, 085).
        'assembly_assigned',
        -- Prowadzący ocenił wpis postępu (item_progress, migracja 086).
        'progress_reviewed',
        -- A problem reported on an item, and the answer to it (item_problems, migration 094).
        'problem_reported', 'problem_decided',
        -- A candidate waiting for the decision, and the decision (item_candidates, migration 107).
        'candidate_sent', 'candidate_decided'
    )),
    -- Dane do wyrenderowania treści PO STRONIE FRONTU (i18n, 3 języki) -- ten sam
    -- wzorzec co HistoryEntry/ItemHistoryPanel: zapisujemy surowe dane (nazwy/numery
    -- w momencie zdarzenia, żeby przetrwały ewentualne późniejsze zmiany/usunięcia),
    -- front dobiera odpowiedni klucz tłumaczenia wg "type".
    data       JSONB NOT NULL DEFAULT '{}',
    -- Cele nawigacji "przejdź do" -- ON DELETE SET NULL (nie CASCADE), żeby sama
    -- wiadomość i jej treść (data) przetrwały nawet po skasowaniu elementu/projektu;
    -- front po prostu nie pokazuje przycisku "przejdź", gdy pole jest NULL.
    item_id    UUID REFERENCES items_all(id) ON DELETE SET NULL,
    project_id UUID REFERENCES projects(id) ON DELETE SET NULL,
    read_at    TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX idx_notifications_user ON notifications (user_id, created_at DESC);
GRANT SELECT, INSERT, UPDATE, DELETE ON notifications TO CURRENT_USER;

-- Per-użytkownik wyłączenia (opt-out): brak wiersza = włączone (domyślnie wszystko
-- włączone bez potrzeby zasiewania wiersza dla każdego usera x każdy typ).
CREATE TABLE notification_preferences (
    user_id UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    type    TEXT NOT NULL,
    enabled BOOLEAN NOT NULL DEFAULT true,
    PRIMARY KEY (user_id, type)
);
GRANT SELECT, INSERT, UPDATE, DELETE ON notification_preferences TO CURRENT_USER;

CREATE TABLE item_tags (
    item_id UUID REFERENCES items_all(id) ON DELETE CASCADE,
    tag_id  INT REFERENCES tags(id) ON DELETE CASCADE,
    PRIMARY KEY (item_id, tag_id)
);

-- ============================================================
-- Relacje między elementami (BOM/złożenia — pod przyszłą Fazę 3)
-- ============================================================
CREATE TABLE item_relations (
    parent_id UUID REFERENCES items_all(id) ON DELETE CASCADE,
    child_id  UUID REFERENCES items_all(id) ON DELETE CASCADE,
    quantity  NUMERIC DEFAULT 1,
    position  INTEGER NOT NULL DEFAULT 1,  -- L.p. w BOM rodzica — ręcznie edytowalne/przeciągalne w UI
    PRIMARY KEY (parent_id, child_id),
    -- DEFERRABLE INITIALLY DEFERRED (sprawdzane dopiero przy COMMIT) — .../children/reorder
    -- przenumerowuje całe zestawienie 1..N w jednej transakcji, więc bez odroczenia
    -- tymczasowe, przejściowe kolizje numerów w trakcie tej pętli przerywałyby transakcję.
    CONSTRAINT item_relations_parent_position_unique UNIQUE (parent_id, position) DEFERRABLE INITIALLY DEFERRED
);
-- "Where used" and the cascade of a deleted item look links up by the component (migration 105).
CREATE INDEX idx_item_relations_child ON item_relations (child_id);

-- ============================================================
-- Załączniki (pliki dograne "z zewnątrz" do Części/Złożenia/Pliku) — w odróżnieniu
-- od item_relations NIE są osobnym elementem w drzewku, zarządzane tylko z panelu
-- właściwości po prawej stronie.
-- ============================================================
CREATE TABLE item_attachments (
    id           UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id      UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    file_name    TEXT NOT NULL,
    file_path    TEXT NOT NULL UNIQUE,
    file_hash    TEXT,
    file_size    BIGINT,
    uploaded_at  TIMESTAMPTZ DEFAULT now(),
    uploaded_by  UUID REFERENCES users(id) ON DELETE SET NULL,  -- who uploaded it (migration 072)
    sheet_layout TEXT,  -- EasyPDM sheet a PDF came from, e.g. 'easypdm-A3' (migration 080, DrawingStamp.cs)
    content_version TEXT,  -- version stamp the CAD client wrote into a "cad" file (migration 081, CadVersionEndpoints.cs)
    -- Opcjonalna "rola" załącznika:
    --   pdf/step — wskazuje, KTÓRY załącznik zasila stały podgląd (2D/3D) w panelu
    --     właściwości elementu (jeden na rolę, nowy zastępuje poprzedni).
    --   cad — oryginalny plik CAD (SLDPRT/SLDASM/FCStd) wgrany przez makro
    --     SolidWorks/FreeCAD, odróżniony od zwykłych, ręcznie dodanych załączników.
    --     WIELE na element dozwolone (jeden na rewizję, nazwy zawierają literę rewizji,
    --     więc kolejne przesłania się nie nadpisują — historia rewizji zostaje widoczna).
    --   drawing — plik rysunku technicznego SolidWorks (.SLDDRW) wgrany przez makro OBOK
    --     własnego pliku "cad" Części/Złożenia, którego dotyczy. Tak jak "cad" -- WIELE na
    --     element dozwolone, jeden na rewizję, ta sama konwencja nazwy pliku.
    --   image — PNG picture of the model taken by the CAD add-on (migration 057).
    --   mesh — light GLB of the model for the 3D view, made by the CAD add-on (migration 087).
    preview_role    TEXT CHECK (preview_role IN ('pdf', 'step', 'cad', 'drawing', 'image', 'mesh')),
    -- Numer rewizji elementu (items.revision_number) obowiązujący w chwili wgrania TEGO
    -- konkretnego załącznika -- NULL dla załączników sprzed tej kolumny i dla ról innych niż
    -- "cad"/"drawing" (dla nich to pole jest bez znaczenia, bo "pdf"/"step" mają zawsze tylko
    -- jeden aktualny załącznik na rolę, patrz ReplaceExistingRoleAttachmentAsync). Pozwala
    -- makrom CAD odnaleźć "który załącznik odpowiada aktualnej rewizji" wprost po tej
    -- kolumnie, zamiast zgadywać po nazwie pliku (dawniejszy jedyny sposób, patrz historia
    -- FindCurrentAttachment w makrach EasyPDMDownload).
    revision_number INTEGER
);

CREATE INDEX idx_item_attachments_item ON item_attachments (item_id);

-- Every CAD file version an item has had, one row per "cad" upload, kept after a later upload
-- of the same revision replaces the attachment (migration 081). CAD clients ask through
-- POST /api/items/cad-versions whether their local copy of a component is current, older or
-- unknown: by content_version (a stamp the client wrote into the file, surviving re-saves) or,
-- for files without one, by file_hash.
CREATE TABLE item_cad_versions (
    id               UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id          UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    attachment_id    UUID,
    file_name        TEXT NOT NULL,
    content_version  TEXT,
    file_hash        TEXT,
    revision_number  INTEGER,
    uploaded_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    uploaded_by      UUID REFERENCES users(id) ON DELETE SET NULL
);

CREATE INDEX idx_item_cad_versions_item ON item_cad_versions (item_id);

-- Candidates: a person's own version of an item's CAD file, waiting for the project's lead
-- (migration 107, CandidateEndpoints.cs).
CREATE TABLE item_candidates (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id         UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    created_by      UUID REFERENCES users(id) ON DELETE SET NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    submitted_at    TIMESTAMPTZ,
    revision_number INTEGER,
    based_on        UUID,
    comment         TEXT,
    bom             JSONB,
    properties      JSONB NOT NULL DEFAULT '{}'
);
CREATE INDEX idx_item_candidates_item ON item_candidates (item_id);

CREATE TABLE item_candidate_files (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    candidate_id    UUID NOT NULL REFERENCES item_candidates(id) ON DELETE CASCADE,
    preview_role    TEXT NOT NULL CHECK (preview_role IN ('cad', 'drawing', 'pdf', 'step', 'image', 'mesh')),
    file_name       TEXT NOT NULL,
    file_path       TEXT NOT NULL UNIQUE,
    file_hash       TEXT,
    file_size       BIGINT,
    content_version TEXT,
    sheet_layout    TEXT
);
CREATE INDEX idx_item_candidate_files_candidate ON item_candidate_files (candidate_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON item_candidates TO CURRENT_USER;
GRANT SELECT, INSERT, UPDATE, DELETE ON item_candidate_files TO CURRENT_USER;


-- CAD and drawing files that a new upload of the same revision replaced, or that were removed, kept
-- when system_state.keep_file_versions is on (migration 101, FileVersions.cs).
CREATE TABLE item_file_versions (
    id               UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id          UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    preview_role     TEXT CHECK (preview_role IN ('cad', 'drawing')),   -- NULL = an ordinary attachment
    file_name        TEXT NOT NULL,
    file_path        TEXT NOT NULL UNIQUE,
    file_hash        TEXT,
    file_size        BIGINT,
    revision_number  INTEGER,
    content_version  TEXT,
    uploaded_at      TIMESTAMPTZ,
    uploaded_by      UUID REFERENCES users(id) ON DELETE SET NULL,
    replaced_at      TIMESTAMPTZ NOT NULL DEFAULT change_time(),
    replaced_by      UUID REFERENCES users(id) ON DELETE SET NULL
);
CREATE INDEX idx_item_file_versions_item ON item_file_versions (item_id);
GRANT SELECT, INSERT, UPDATE, DELETE ON item_file_versions TO CURRENT_USER;

-- ============================================================
-- Komentarze do rewizji Części/Złożenia (opcjonalne) — tworzone przy zmianie statusu
-- Wydany -> W pracy, zarówno w aplikacji webowej, jak i przez makro FreeCAD.
-- ============================================================
CREATE TABLE item_revision_comments (
    item_id         UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    revision_number INTEGER NOT NULL,
    comment         TEXT NOT NULL,
    created_at      TIMESTAMPTZ DEFAULT change_time(),
    created_by      UUID REFERENCES users(id) ON DELETE SET NULL,
    PRIMARY KEY (item_id, revision_number)
);

-- ============================================================
-- Historia zmian statusu Części/Złożenia (kto/kiedy/z-na) — razem z created_by na items
-- i item_revision_comments daje pełną historię wyświetlaną na dole panelu właściwości.
-- ============================================================
CREATE TABLE item_status_history (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id     UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    from_status TEXT,
    to_status   TEXT NOT NULL,
    changed_by  UUID REFERENCES users(id) ON DELETE SET NULL,
    changed_at  TIMESTAMPTZ NOT NULL DEFAULT change_time(),
    -- The order of the entries, whatever the server's clock said (migration 100).
    seq         BIGINT
);
CREATE SEQUENCE item_status_history_seq OWNED BY item_status_history.seq;
ALTER TABLE item_status_history ALTER COLUMN seq SET DEFAULT nextval('item_status_history_seq'), ALTER COLUMN seq SET NOT NULL;

CREATE INDEX idx_item_status_history_item ON item_status_history (item_id);
GRANT SELECT, INSERT ON item_status_history TO CURRENT_USER;

-- Historia dodawania/usuwania załączników — osobna tabela, bo usunięty załącznik znika
-- z item_attachments, więc samo to nie wystarczy do zachowania śladu kto/kiedy go usunął.
CREATE TABLE item_attachment_history (
    id        UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id   UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    file_name TEXT NOT NULL,
    action    TEXT NOT NULL CHECK (action IN ('added', 'removed', 'restored')),
    user_id   UUID REFERENCES users(id) ON DELETE SET NULL,
    at        TIMESTAMPTZ NOT NULL DEFAULT change_time()
);

CREATE INDEX idx_item_attachment_history_item ON item_attachment_history (item_id);
GRANT SELECT, INSERT ON item_attachment_history TO CURRENT_USER;

-- Historia blokady/zwolnienia właściciela — kto i kiedy zablokował (przejął na własność)
-- albo zwolnił element.
CREATE TABLE item_owner_history (
    id      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    action  TEXT NOT NULL CHECK (action IN ('locked', 'released')),
    user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    at      TIMESTAMPTZ NOT NULL DEFAULT change_time()
);

CREATE INDEX idx_item_owner_history_item ON item_owner_history (item_id);
GRANT SELECT, INSERT ON item_owner_history TO CURRENT_USER;

-- Kto zmienił nazwę, właściwości i tagi elementu (migracja 077), a od migracji 103 także BOM,
-- folder i projekt (StructureHistory.cs).
CREATE TABLE item_change_history (
    id        UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id   UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    change    TEXT NOT NULL CHECK (change IN ('name', 'property_set', 'property_removed', 'tag_added', 'tag_removed',
                                                'bom_added', 'bom_quantity', 'bom_removed', 'folder_added', 'folder_removed', 'project',
                                                'candidate_accepted', 'drawing_linked', 'drawing_unlinked', 'drawing_checked')),
    prop_key  TEXT,
    old_value TEXT,
    new_value TEXT,
    user_id   UUID REFERENCES users(id) ON DELETE SET NULL,
    at        TIMESTAMPTZ NOT NULL DEFAULT change_time()
);
CREATE INDEX idx_item_change_history_item ON item_change_history (item_id);
GRANT SELECT, INSERT ON item_change_history TO CURRENT_USER;

-- What a drawing (item_type 'drawing') shows (DrawingEndpoints.cs). Not a BOM and never part of one.
-- checked_revision: the item's revision the drawing was last checked against; the item having a
-- higher one makes the drawing "to be checked".
CREATE TABLE item_drawing_links (
    drawing_id       UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    item_id          UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    checked_revision INTEGER NOT NULL,
    PRIMARY KEY (drawing_id, item_id),
    CHECK (drawing_id <> item_id)
);
CREATE INDEX idx_item_drawing_links_item ON item_drawing_links (item_id);
GRANT SELECT, INSERT, UPDATE, DELETE ON item_drawing_links TO CURRENT_USER;

-- Who changed what in projects, clients, manufacturers, processes and materials (CatalogHistory.cs).
-- entity_id has no foreign key on purpose: the entry about a deletion must outlive what was deleted,
-- and entity_name says what it was called then.
-- part: empty for the entry itself, else what inside it was changed (contact, name2, folder, file,
-- product_type, milestone, team, ...), with its name in label.
-- A contact's phone, e-mail, address and position are kept with their old and new values as well, so
-- they stay here after the contact is deleted.
CREATE TABLE catalog_history (
    id          BIGSERIAL PRIMARY KEY,
    kind        TEXT NOT NULL CHECK (kind IN ('project', 'client', 'manufacturer', 'process', 'material')),
    entity_id   TEXT NOT NULL,
    entity_name TEXT NOT NULL,
    change      TEXT NOT NULL CHECK (change IN ('created', 'deleted', 'changed', 'added', 'removed')),
    part        TEXT NOT NULL DEFAULT '',
    label       TEXT,
    field       TEXT,
    old_value   TEXT,
    new_value   TEXT,
    user_id     UUID REFERENCES users(id) ON DELETE SET NULL,
    at          TIMESTAMPTZ NOT NULL DEFAULT change_time()
);
CREATE INDEX idx_catalog_history_entity ON catalog_history (kind, entity_id, id);
CREATE INDEX idx_catalog_history_kind   ON catalog_history (kind, id);

-- ============================================================
-- Załączniki PROJEKTU -- dokumenty dotyczące całego zlecenia, nie pojedynczej Części:
-- oferta, potwierdzenie przyjęcia zlecenia i wszystko inne, co przychodzi "do projektu".
-- ============================================================
-- role: 'oferta' / 'zlecenie' mają wyróżnione miejsce w panelu projektu, NULL to zwykły
-- załącznik. Wyróżnione role dopuszczają WIELE plików (jak 'cad' przy elementach, nie jak
-- 'pdf'/'step') -- oferta bywa poprawiana i wysyłana ponownie, a nowa wersja nie powinna
-- kasować śladu po poprzedniej.
CREATE TABLE project_attachments (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    project_id  UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    file_name   TEXT NOT NULL,
    file_path   TEXT NOT NULL UNIQUE,
    file_size   BIGINT,
    role        TEXT CHECK (role IN ('oferta', 'zlecenie')),
    uploaded_by UUID REFERENCES users(id) ON DELETE SET NULL,
    uploaded_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX idx_project_attachments_project ON project_attachments (project_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON project_attachments TO CURRENT_USER;

-- ============================================================
-- Weryfikacja klienta -- ślad akceptacji (albo uwag) klienta dla WYDANEJ Części/Złożenia,
-- prowadzony jako rosnąca lista wpisów z własnymi załącznikami (np. e-mail z potwierdzeniem).
-- ============================================================
-- project_id obok item_id, bo ta sama Część/Złożenie bywa współdzielona przez kilka projektów
-- (item_relations nie zna granic projektu), a weryfikuje ją KONKRETNY klient konkretnego
-- projektu -- akceptacja w jednym nie mówi nic o drugim. Stąd też te wpisy celowo nie
-- pokazują się w "Całej bazie", gdzie element ogląda się bez kontekstu projektu.
-- revision_number: rewizja elementu w chwili wpisu (jak przy item_attachments) -- po wydaniu
-- nowej rewizji stare wpisy zostają, ale widać, że dotyczyły POPRZEDNIEJ wersji.
-- result NULL = wpis bez rozstrzygnięcia, czyli "w trakcie weryfikacji": rzecz poszła do
-- klienta i czekamy na odpowiedź. To świadomie wybierany stan (w oknie nie ma domyślnie
-- zaznaczonego wyniku), a nie brak danych.
CREATE TABLE item_client_verifications (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id         UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    project_id      UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    result          TEXT CHECK (result IN ('zweryfikowany', 'do_poprawy')),
    comment         TEXT,
    revision_number INTEGER,
    created_by      UUID REFERENCES users(id) ON DELETE SET NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    -- The order of the entries, whatever the server's clock said (migration 100).
    seq             BIGINT
);
CREATE SEQUENCE item_client_verifications_seq OWNED BY item_client_verifications.seq;
ALTER TABLE item_client_verifications ALTER COLUMN seq SET DEFAULT nextval('item_client_verifications_seq'), ALTER COLUMN seq SET NOT NULL;

CREATE INDEX idx_item_client_verifications_item_project
    ON item_client_verifications (item_id, project_id, created_at DESC);
CREATE INDEX idx_item_client_verifications_project
    ON item_client_verifications (project_id);

-- Osobna tabela zamiast kolumny z jednym plikiem -- jeden wpis potrafi nieść kilka dowodów
-- (np. e-mail klienta plus zrzut ekranu z uwagami).
CREATE TABLE item_client_verification_attachments (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    verification_id UUID NOT NULL REFERENCES item_client_verifications(id) ON DELETE CASCADE,
    file_name       TEXT NOT NULL,
    file_path       TEXT NOT NULL UNIQUE,
    file_size       BIGINT,
    uploaded_at     TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX idx_item_client_verification_attachments_verification
    ON item_client_verification_attachments (verification_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON item_client_verifications TO CURRENT_USER;
GRANT SELECT, INSERT, UPDATE, DELETE ON item_client_verification_attachments TO CURRENT_USER;

-- "Report a problem" on a Part or Assembly: anyone signed in says what is wrong, with photos or
-- files, whatever the item's status. Whoever holds the item, its author or an administrator
-- decides. A report never changes the item's status itself.
--   open      -- reported, nobody has decided yet
--   to_fix    -- accepted, waiting for the fix
--   fixed     -- done, in fixed_revision_number
--   rejected  -- no change needed, with the reason in decision_comment
--   withdrawn -- taken back by the person who reported it
-- revision_number is the revision the problem was seen in. This is not client verification
-- (051), which is a client's answer about a released item in one project.
CREATE TABLE item_problems (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id               UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    revision_number       INTEGER,
    description           TEXT NOT NULL,
    status                TEXT NOT NULL DEFAULT 'open'
                          CHECK (status IN ('open', 'to_fix', 'fixed', 'rejected', 'withdrawn')),
    created_by            UUID REFERENCES users(id) ON DELETE SET NULL,
    created_at            TIMESTAMPTZ NOT NULL DEFAULT now(),
    decision_comment      TEXT,
    decided_by            UUID REFERENCES users(id) ON DELETE SET NULL,
    decided_at            TIMESTAMPTZ,
    fixed_revision_number INTEGER
);
CREATE INDEX idx_item_problems_item ON item_problems (item_id, created_at DESC);
CREATE INDEX idx_item_problems_unresolved ON item_problems (item_id)
    WHERE status IN ('open', 'to_fix');

CREATE TABLE item_problem_attachments (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    problem_id  UUID NOT NULL REFERENCES item_problems(id) ON DELETE CASCADE,
    file_name   TEXT NOT NULL,
    file_path   TEXT NOT NULL UNIQUE,
    file_size   BIGINT,
    uploaded_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX idx_item_problem_attachments_problem ON item_problem_attachments (problem_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON item_problems TO CURRENT_USER;
GRANT SELECT, INSERT, UPDATE, DELETE ON item_problem_attachments TO CURRENT_USER;

-- Harmonogram automatycznej kopii zapasowej (Ustawienia -> Magazyn plików). Jeden
-- wiersz-singleton wymuszony przez "id BOOLEAN PRIMARY KEY DEFAULT true CHECK (id)".
CREATE TABLE backup_schedule (
    id            BOOLEAN PRIMARY KEY DEFAULT true CHECK (id),
    enabled       BOOLEAN NOT NULL DEFAULT false,
    frequency     TEXT NOT NULL DEFAULT 'daily' CHECK (frequency IN ('daily', 'weekly', 'monthly')),
    -- 0 = niedziela .. 6 = sobota (System.DayOfWeek), używane tylko gdy frequency = 'weekly'.
    day_of_week   INT CHECK (day_of_week BETWEEN 0 AND 6),
    -- 1..31, używane tylko gdy frequency = 'monthly'; w krótszych miesiącach przycinane do
    -- ostatniego dnia miesiąca.
    day_of_month  INT CHECK (day_of_month BETWEEN 1 AND 31),
    hour          INT NOT NULL DEFAULT 2 CHECK (hour BETWEEN 0 AND 23),
    minute        INT NOT NULL DEFAULT 0 CHECK (minute BETWEEN 0 AND 59),
    last_run_at   TIMESTAMPTZ,
    -- Ile ostatnich automatycznych kopii trzymać w katalogu backups/ — starsze są kasowane.
    retention_count INT NOT NULL DEFAULT 14 CHECK (retention_count BETWEEN 1 AND 365)
);

INSERT INTO backup_schedule (id, day_of_week, day_of_month) VALUES (true, 0, 1);

GRANT SELECT, INSERT, UPDATE ON backup_schedule TO CURRENT_USER;

-- Trwały znacznik stanu serwera, którego celowo NIE dotyka "Wyczyść bazę" (czyści tylko
-- projects/materials/manufacturers/clients) -- bez tego, po ręcznym wyczyszczeniu Projektów
-- na już zasiedlonej instancji, kolejny restart procesu widziałby pustą tabelę projects i
-- ponownie zasiewał przykładowy projekt startowy (EnsureSampleProjectAsync w Program.cs).
-- Dane firmy (Ustawienia -> Firma): nazwa i logo do tabelki rysunkowej — jeden wiersz, logo
-- w bazie (wchodzi do backupu), tylko PNG/JPEG (zob. migracja 067).
CREATE TABLE company_profile (
    id                 BOOLEAN PRIMARY KEY DEFAULT true CHECK (id),
    name               TEXT,
    logo               BYTEA,
    logo_content_type  TEXT,
    logo_updated_at    TIMESTAMPTZ
);

CREATE TABLE system_state (
    id                     BOOLEAN PRIMARY KEY DEFAULT true CHECK (id),
    -- The folder that has been marked as the file storage (StorageSettings.cs).
    storage_path           TEXT,
    sample_project_seeded  BOOLEAN NOT NULL DEFAULT false,
    -- Minimalna liczba cyfr numeru elementu: 0 = bez dopełniania (1, 2, 3), 4 = 0001, 0002...
    -- Numer dłuższy niż ta wartość nie jest przycinany. W odróżnieniu od prefiksu (zamrażanego
    -- na elemencie przy tworzeniu) to format WYŚWIETLANIA, liczony przy renderowaniu, więc
    -- zmiana działa wstecz na wszystkie elementy.
    item_number_digits     INTEGER NOT NULL DEFAULT 0 CHECK (item_number_digits BETWEEN 0 AND 10),
    -- Czy nazwa elementu wchodzi w nazwę rekordu: true = "C0005(płyta)", false = "C0005".
    item_number_with_name  BOOLEAN NOT NULL DEFAULT true,
    -- Czy status "Wydany" może nadać tylko administrator (domyślnie każdy z dostępem).
    release_admin_only     BOOLEAN NOT NULL DEFAULT false,
    -- Czy katalogi (Materiały, Obróbki, Producenci, Klienci) zmienia tylko administrator.
    catalogs_admin_only    BOOLEAN NOT NULL DEFAULT false,
    -- Ile minut autor może jeszcze usunąć swój ostatni wpis postępu (migracja 086).
    progress_delete_minutes INTEGER NOT NULL DEFAULT 15 CHECK (progress_delete_minutes BETWEEN 0 AND 10080),
    -- Ile dni usunięte elementy czekają w koszu (migracja 089); 0 = kosz wyłączony, usuwa od razu.
    recycle_bin_days        INTEGER NOT NULL DEFAULT 30 CHECK (recycle_bin_days BETWEEN 0 AND 3650),
    -- Kolumny BOM wyłączone w Ustawieniach -> BOM (migracja 093); nowe kolumny są domyślnie widoczne.
    bom_hidden_columns      TEXT[] NOT NULL DEFAULT '{}',
    -- Replaced CAD files are kept (migration 101); at most that many per file, NULL = all.
    keep_file_versions      BOOLEAN NOT NULL DEFAULT false,
    file_versions_limit     INTEGER CHECK (file_versions_limit BETWEEN 1 AND 1000),
    -- New items get their number written in hexadecimal (migration 102).
    item_number_hex         BOOLEAN NOT NULL DEFAULT false,
    -- CAD files of new items carry the revision in their name (migration 106).
    revision_in_file_name   BOOLEAN NOT NULL DEFAULT true
);
GRANT SELECT, INSERT, UPDATE ON system_state TO CURRENT_USER;

-- ============================================================
-- Milestones of an assembly's work (migration 088)
-- ============================================================
CREATE TABLE milestones (
    id          SERIAL PRIMARY KEY,
    position    INTEGER NOT NULL,
    created_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    -- NULL = etap firmy (Ustawienia -> Kamienie milowe); ustawiony = własny etap projektu (migracja 090).
    project_id  UUID REFERENCES projects(id) ON DELETE CASCADE
);
CREATE INDEX idx_milestones_project ON milestones (project_id);

-- Etap w danym projekcie (migracja 090): wyłączony etap firmy albo termin dowolnego etapu listy
-- projektu. Brak wiersza = włączony, bez terminu.
CREATE TABLE project_milestones (
    project_id    UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    milestone_id  INTEGER NOT NULL REFERENCES milestones(id) ON DELETE CASCADE,
    disabled      BOOLEAN NOT NULL DEFAULT false,
    due_date      DATE,
    -- Kolejność w projekcie (migracja 091), wspólna dla etapów firmy i własnych; NULL = domyślna.
    position      INTEGER,
    PRIMARY KEY (project_id, milestone_id)
);

-- Kamienie milowe włączone w projekcie (migracja 092, przełącznik w karcie etapów projektu); działają, gdy włączone i tu, i w Ustawieniach.
ALTER TABLE projects ADD COLUMN milestones_enabled BOOLEAN NOT NULL DEFAULT true;

CREATE TABLE milestone_texts (
    milestone_id  INTEGER NOT NULL REFERENCES milestones(id) ON DELETE CASCADE,
    language_id   INTEGER NOT NULL REFERENCES project_languages(id) ON DELETE CASCADE,
    name          TEXT NOT NULL CHECK (btrim(name) <> ''),
    PRIMARY KEY (milestone_id, language_id)
);

-- The milestone a progress entry reports on; NULL with milestones off or the milestone deleted.
ALTER TABLE item_progress ADD COLUMN milestone_id INTEGER REFERENCES milestones(id) ON DELETE SET NULL;

-- A milestone that does not apply to one assembly: left out of its progress, skipped in My work.
CREATE TABLE item_milestone_skips (
    item_id       UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    milestone_id  INTEGER NOT NULL REFERENCES milestones(id) ON DELETE CASCADE,
    skipped_by    UUID REFERENCES users(id) ON DELETE SET NULL,
    skipped_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (item_id, milestone_id)
);

ALTER TABLE system_state ADD COLUMN milestones_enabled BOOLEAN NOT NULL DEFAULT true;

-- The first four milestones (the same as migration 088, which adds them only to an empty list).
DO $$
DECLARE
    m INTEGER;
    seed TEXT[][] := ARRAY[
        ARRAY['Ustalenia', 'Agreements', 'Abstimmung'],
        ARRAY['Model 3D', '3D model', '3D-Modell'],
        ARRAY['Rysunki 2D', '2D drawings', '2D-Zeichnungen'],
        ARRAY['Dokumentacja', 'Documentation', 'Dokumentation']];
BEGIN
    IF NOT EXISTS (SELECT 1 FROM milestones) THEN
        FOR i IN 1..array_length(seed, 1) LOOP
            INSERT INTO milestones (position) VALUES (i) RETURNING id INTO m;
            INSERT INTO milestone_texts (milestone_id, language_id, name)
            SELECT m, l.id, CASE l.code WHEN 'PL' THEN seed[i][1] WHEN 'DE' THEN seed[i][3] ELSE seed[i][2] END
            FROM project_languages l
            WHERE l.code IN ('PL', 'EN', 'DE') OR l.is_default;
        END LOOP;
    END IF;
END $$;

-- ============================================================
-- Zapisane filtry widoku "Cała baza" — każdy użytkownik zapisuje własne zestawy filtrów
-- (wyszukiwanie, tag, typ rekordu, rodzaj części, producent) pod wybraną nazwą; zapis pod
-- istniejącą nazwą nadpisuje poprzedni (UNIQUE (user_id, name) + upsert w zapytaniu aplikacji).
-- ============================================================
CREATE TABLE saved_filters (
    id         UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id    UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    name       TEXT NOT NULL,
    filters    JSONB NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (user_id, name)
);

GRANT SELECT, INSERT, UPDATE, DELETE ON saved_filters TO CURRENT_USER;

-- ============================================================
-- Dozwolone typy przesyłanych plików (Ustawienia -> Magazyn plików, zob. UploadPolicy.cs i
-- migracja 079). Pusta tabela = każdy typ i rozmiar; max_size_mb NULL = bez limitu.
-- ============================================================
CREATE TABLE upload_rules (
    extension    TEXT PRIMARY KEY CHECK (extension ~ '^\.[a-z0-9][a-z0-9_-]{0,15}$'),
    max_size_mb  INTEGER CHECK (max_size_mb IS NULL OR max_size_mb > 0)
);

GRANT SELECT, INSERT, UPDATE, DELETE ON upload_rules TO CURRENT_USER;

-- ============================================================
-- Śledzenie zastosowanych migracji — od tej wersji EasyPDM.Api sam sprawdza tę tabelę
-- przy starcie i automatycznie stosuje nowe pliki z db/migrations/ (zob. MigrationRunner.cs).
-- Świeża instalacja (ten plik) jest już na bieżąco ze wszystkimi migracjami poniżej, więc
-- z góry oznaczamy je jako zastosowane — inaczej program przy pierwszym starcie próbowałby
-- wykonać je jeszcze raz.
-- ============================================================
-- IF NOT EXISTS: up to 26.12.31 the program, started on an empty database, left this table there.
CREATE TABLE IF NOT EXISTS schema_migrations (
    filename   TEXT PRIMARY KEY,
    applied_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

GRANT SELECT, INSERT ON schema_migrations TO CURRENT_USER;

INSERT INTO schema_migrations (filename) VALUES
    ('002_add_projects.sql'), ('003_item_types.sql'), ('004_show_in_tree.sql'),
    ('005_assembly_type.sql'), ('006_item_status.sql'), ('007_materials.sql'),
    ('008_material_groups.sql'), ('009_item_attachments.sql'),
    ('010_item_relations_position.sql'), ('011_item_revision_comments.sql'),
    ('012_users_auth.sql'), ('013_project_properties.sql'),
    ('014_items_project_cascade.sql'), ('015_material_subgroup.sql'),
    ('016_root_position.sql'), ('017_manufacturers.sql'), ('018_saved_filters.sql'),
    ('019_project_users.sql'), ('020_item_owner.sql'),
    ('021_drop_dead_revision_schema.sql'), ('022_item_history.sql'),
    ('023_attachment_history.sql'), ('024_owner_lock_history.sql'),
    ('025_backup_schedule.sql'), ('026_backup_retention.sql'),
    ('027_schema_migrations_tracking.sql'), ('028_attachment_preview_role.sql'),
    ('029_item_number_prefix.sql'), ('030_attachment_cad_role.sql'),
    ('031_clients.sql'), ('032_nullable_item_project.sql'),
    ('033_manufacturer_contact_address.sql'), ('034_client_contact_address.sql'),
    ('035_item_relations_position_default.sql'), ('036_item_relations_position_unique.sql'),
    ('037_notifications.sql'), ('038_project_is_sample.sql'), ('039_system_state.sql'),
    ('040_manufacturer_product_types.sql'), ('041_manufacturer_product_subtypes.sql'),
    ('042_status_anulowana.sql'), ('043_client_name2.sql'),
    ('044_client_name2_own_properties.sql'), ('045_client_name2_files.sql'),
    ('046_attachment_drawing_role.sql'),
    -- Zakładały kolumnę processes.name, której ten schemat już nie ma (065 przeniosła nazwy
    -- do process_texts) -- ich efekt jest tu w całości, więc nie wykonują się na świeżej bazie.
    ('061_processes.sql'), ('062_process_names_not_unique.sql'), ('065_process_texts.sql')
ON CONFLICT DO NOTHING;
