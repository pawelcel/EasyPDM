# EasyPDM — technical documentation

This document is for the administrator who installs/maintains EasyPDM, and for
developers. A description of the tool itself (what it's for and how to use it while
designing) is on the [wiki](https://github.com/pawelcel/EasyPDM/wiki).

## Status

Projects and items are created manually through the web application (uploading a file
straight into the API's storage), imported from a CSV file (Settings -> Import), or sent from a CAD
program: [FreeCAD](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon),
[SolidWorks](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon),
[SolidCraft](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon) and
[MitCad](https://github.com/pawelcel/EasyPDM-MitCad-Addon), whose integrations call the same API.
The earlier disk-scanning approach (`EasyPDM.Core`, `EasyPDM.Indexer`) has been removed
from the repo — it was incompatible with the schema since migration `002` and was never
used by `Api`.

The frontend is a separate **React 19 + Vite + TypeScript** application (`EasyPDM.Web/`)
built straight into `EasyPDM.Api/wwwroot/`. The interface is fully translated
(Polish/English/German/French) and has a light/dark theme. Tested live on: CachyOS, .NET 10,
PostgreSQL 18.

## What's here

- **`db/schema.sql`** — the full schema from scratch (current state after all
  migrations).
- **`db/migrations/`** — migrations `002`–`088` for an already existing database:
  projects, item types, tree visibility, status/revisions, materials (+ groups/
  subgroups), attachments, BOM ordering, revision comments, login and roles, project
  properties, cascading deletes, tree root ordering, manufacturers, saved filters,
  per-user project access, item owner/lock, removal of the dead revision/checkout
  schema, history (status/revisions/attachments/lock), automatic backup schedule,
  tracking of applied migrations, attachment preview/CAD role, item number letter
  prefix per kind, Clients (catalog + own file tree), project-less items (an item can
  exist with no project, reachable only through "Whole database"), manufacturer/client
  contact address, BOM position default/uniqueness, notifications + per-type
  preferences, the sample-project marker, a small internal `system_state` flag table,
  manufacturer series/types with their subtypes, the "Cancelled" status, a client's
  Name 2 becoming a 1:N list instead of a single column, and each Name 2 getting its
  own address plus a `name2_id` on client contacts (NULL = belongs to the client
  itself, inherited read-only by every Name 2), the same `name2_id` split applied to
  `client_nodes` so each Name 2 can have its own files, independent of the client's
  own file tree, and a new `"drawing"` attachment role (alongside `pdf`/`step`/`cad`)
  for a SolidWorks drawing (.SLDDRW) uploaded next to its Part/Assembly's own CAD
  file; after that a project's client Name 2, closed projects, revision numbers on
  attachments, the client's project lead, client verification, project attachments, the
  numbering settings (digits, name in the record name), the model-image role, processes,
  documentation languages and translations, users' first/last names, the company profile,
  document labels, macro tokens, hashed session tokens, item change history, upload rules,
  the drawing sheet layout of a PDF, (081) every CAD file version an item has had, and (082, 083) the
  people on the client's side of a project with their roles, one person possibly in several, and (084) the company's side: a project's lead among users, its team with roles and who works on each assembly. Since
  migration 027, files in this folder are embedded in the program
  (embedded resources) and applied **automatically on every startup** — see
  `MigrationRunner.cs` and "How to run" below — you no longer need to run them
  manually through psql.
- **`EasyPDM.Api/`** — ASP.NET Core (minimal API, Npgsql with no ORM), endpoints split
  by function under `Endpoints/` — full list below in "API endpoints". Also serves the
  built frontend from its own `wwwroot/`. A custom `FileLoggerProvider` (no extra NuGet
  package) writes program logs to `logs/` (daily rotation, 30-day retention), visible
  under Settings → Logs.
- **`EasyPDM.Web/`** — frontend: React 19 + Vite + TypeScript + Tailwind v4 + shadcn/ui
  (components based on Base UI, "base-nova" style), i18n (pl/en/de/fr), light/dark theme.
- **`EasyPDM.Api.Tests/`** — integration tests (xUnit + `WebApplicationFactory`), run the
  WHOLE application against a real PostgreSQL (a separate `pdm_test` schema in the same
  database, reset before every test class). Locally: `dotnet test EasyPDM.Api.Tests`
  (the connection string defaults to a local `pdm`/`pdm_user` — overridable via the
  `EASYPDM_TEST_CONNECTION_STRING` variable, same as in CI).
- **FreeCAD** — lives in its own repository,
  [pawelcel/EasyPDM-FreeCAD-Addon](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon) (since 0.9): an EasyPDM
  workbench with Upload (`upload.py`: browser-picked item, upload with STEP/PDF/preview,
  record-name renaming, drawing sheet) and Download (`download.py`: the item with its whole
  component tree, opened), the FreeCAD macros until 0.9 — which is why parts of this document
  still call them "the FreeCAD macro" — plus Log in (approved in the browser), Log out, locking,
  a document panel and the outdated-component check. Its `tools/build_templates.py` is the single source of the drawing sheet and also writes
  `EasyPDMSheetFormat.bas` in EasyPDM-SolidWorks-Addon. Live-tested on FreeCAD 1.1.
- **SolidWorks** — lives in its own repository,
  [pawelcel/EasyPDM-SolidWorks-Addon](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon) (moved out of `EasyPDM.SolidWorks/` after 0.9.0): VBA
  macros `EasyPDMUpload.bas`/`EasyPDMDownload.bas`, live-tested on SolidWorks 2024 and 2026,
  `EasyPDMSheetFormat.bas` for the drawing sheet, and a .NET Framework COM add-in with an
  EasyPDM tab that runs the compiled macros and adds a document panel, locking and the
  outdated-component check of its own.
- **SolidCraft** — lives in its own repository,
  [pawelcel/EasyPDM-SolidCraft-Addon](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon) (moved out of `EasyPDM.SolidCraft/` and
  `EasyPDM.Companion/` after 0.9.0): a plugin (Rust → WebAssembly component) whose menu entries
  only write requests into an outbox folder, since SolidCraft plugins have no network, and the
  companion on the CAD workstation that serves them against this server's API, like the macros.
- **MitCad** — lives in its own repository,
  [pawelcel/EasyPDM-MitCad-Addon](https://github.com/pawelcel/EasyPDM-MitCad-Addon): MitCad has no
  plugins, so a .NET program with a tray icon works on the design open in MitCad through MitCad's
  local MCP channel and on files through `mitcad-cli`, against this server's API like the macros.
- **`Dockerfile`/`Dockerfile.postgres`/`docker-compose.yml`/`install-easypdm-docker.sh`**,
  **`install-easypdm-linux.sh`/`uninstall-easypdm-linux.sh`** and **`packaging/windows/`**
  (the `.exe` installer, Inno Setup) — three deployment paths without manually assembling
  the backend/frontend/database separately, see "How to run" below.
- **`.github/workflows/`** — eight CI workflows, all also runnable manually
  (`workflow_dispatch`) or via `gh workflow run <file>`:
  - `build.yml` — on every push/PR: backend build + integration tests
    (`EasyPDM.Api.Tests`, against a `postgres` service in CI), frontend
    types/lint/build, and the main path clicked through in Chromium
    (`EasyPDM.Web/e2e/main-path.mjs`, against the committed frontend).
  - `build-windows-installer.yml` — builds `EasyPDM_Windows_v<version>.exe` (see above) and
    additionally **actually installs it** on a Windows runner (PostgreSQL via
    Chocolatey, `/VERYSILENT`), checking twice (fresh install + a simulated update)
    that the service starts and the server responds — the only way to check this
    without owning a physical/virtual Windows machine. Also declared as a reusable
    `workflow_call` (see `create-release-draft.yml` below).
  - `build-linux-package.yml` — builds `EasyPDM-Linux-x64_v<version>.tar.gz` (self-contained
    backend + built frontend + install/uninstall scripts + `db/schema.sql`) and actually
    installs it on a clean Ubuntu runner to verify the service starts. Also declared as a
    reusable `workflow_call`.
  - `test-linux-installer.yml` — actually runs `install-easypdm-linux.sh` on a clean
    Ubuntu (fresh install, "update", `uninstall-easypdm-linux.sh`), which the local
    development environment (no `sudo` password in this session) didn't allow doing.
  - `publish-docker-image.yml` — builds and publishes the `api` and `postgres` images
    (the latter with `db/schema.sql` baked in) to the GitHub Container Registry
    (`ghcr.io/pawelcel/easypdm-api`, `ghcr.io/pawelcel/easypdm-postgres`), tagged `:edge`
    (+ the commit SHA), on every push touching server code — for checking the latest
    state of `main` before cutting a release, see "Docker" below.
  - `publish-docker-release.yml` — same two images, but only on pushing a version tag
    (`v*`); this is the only workflow that updates `:latest` (what `docker-compose.yml`
    actually pulls), plus a matching `:vX.Y.Z` tag. See "Docker" below.
  - `create-release-draft.yml` — also on pushing a version tag (`v*`), independently of
    `publish-docker-release.yml`: first checks that `MyAppVersion` (`EasyPDM.iss`) and
    `APP_VERSION` (`version.ts`) actually match the tag (fails fast otherwise), then calls
    `build-windows-installer.yml`/`build-linux-package.yml` as reusable workflows and
    creates a **draft** GitHub Release with both installers attached
    (the FreeCAD, SolidWorks, SolidCraft and MitCad integrations are released from their own
    repositories) and release notes
    extracted from the matching `## [X.Y]` section of `CHANGELOG.md`. Deliberately never
    publishes it automatically — someone still has to review the draft and click
    "Publish release".
  - `reset-demo-db.yml` — daily at 02:00 UTC (or by hand): empties the public demo's
    database (Neon) and restarts the demo app (Render deploy hook), so it rebuilds the
    `admin`/`admin` account and the sample project as on a first start. Needs the repository
    secrets `RESET_PSQL_URL` and `RENDER_DEPLOY_HOOK_URL`.

### Data model — items and structure

Five item types (`item_type`): **Folder** (a plain container), **Part**/**Assembly**
(have a number from the global sequence, a status, a revision, and an owner), **Other
file** (any file with no structure underneath), **Drawing** (`drawing`, 109: a drawing with a number,
status, revision and owner of its own, see below). The tree/BOM structure is a separate
`item_relations` table (`parent_id`, `child_id`, `quantity`, `position`) — this lets the
same Part/Assembly be a shared component in several assemblies/projects at once. Folders and
Files are shared the same way: "Existing item" in the add dialog lists every folder and file
in the database under a Folder or at a project root (under an Assembly only Parts and
Assemblies, as the BOM holds nothing else), adding one only adds a relation, and a folder put
into its own subtree is refused by the same cycle check that guards assemblies. `hasParent` in
`GET /api/items` is what tells a root item hidden by "Remove from structure" from one shown
inside a folder.

An item without a project takes its project from the structure. When `POST
/items/{id}/children` attaches a projectless item under one that has a project, the child —
and every projectless item below it — gets that project with `show_in_tree = false`, so it
shows as a BOM position rather than also loose at the root; `PATCH /project` does the same for
the projectless contents of the item it moves — a folder put back after "Remove from structure"
brings its files and subfolders along. Items that already have a project keep it, so a
part shared between projects is never moved. This is what lets the CAD macros create assembly
components with no project at all (`component: true` on the CAD request hides the project and
parent pickers in the form): the tree from the CAD program decides where they go, and the
top-level item's project reaches them when they are attached.

What's allowed as a child of what (enforced both in the backend and the frontend):

| Parent | Allowed children |
|---|---|
| Project / Folder | anything (Folder, Part, Assembly, Drawing, File) |
| Assembly | only Part and Assembly (BOM) |
| Part / File | nothing — these are leaves of the structure |

Deleting an item has two modes: **"Remove from structure"** (detaches the relation /
hides the root, the record stays) and **"Delete completely"** (administrator only). The
second one recurses **only through Folders** — a Folder *owns* its contents, so deleting
it takes them along, while an Assembly only *uses* its components (the BOM relation means
"is part of", not "belongs to"), so deleting an Assembly deletes just that one record and
leaves every component in place, losing only that one relation. A Part/Assembly is a
first-class catalog entry (its own number, revisions, history, owner, attachments) and may
join any other assembly later, so it is never deleted as a side effect of deleting an
assembly it happened to be used in. Within a deleted Folder subtree, anything that also
has a parent outside it survives as well (see `survivors` in `RecycleBin.cs`).

A component of an assembly in review or released cannot be deleted, by an administrator
either: it would leave an approved BOM just as `DELETE .../children` would, which is refused
there. The answer is 409 with the names of the assemblies (`ApprovedAssembliesUsingAsync`). An
assembly deleted together with the component does not count.

Deleting completely also removes the item's **files from storage**, not just its rows.
`ON DELETE CASCADE` clears the database but never touches the disk, so the endpoint collects
every path *before* the `DELETE`: the item's own file, everything in `item_attachments` (CAD
file, drawing, PDF, STEP, preview picture, ordinary attachments) and the attachments hanging
off its client verifications — those live in their own table keyed by verification rather
than by item, which is exactly why they were missed at first and left behind with nothing
remaining to find them by. Deleting a Project does the same for `project_attachments`, after
the transaction commits, so a failed delete cannot take the files of a project that still
exists.

**The recycle bin** (migration 089, `RecycleBin.cs`). With it on, "Delete completely" no
longer deletes: the same set of items goes into the bin as one deletion (a
`recycle_bin_batches` row; the items carry its id in `deleted_batch`, with
`deleted_at`/`deleted_by`), and an administrator restores it exactly, or deletes it for
good, under Settings → Recycle bin. After `system_state.recycle_bin_days` (30 by default)
`RecycleBinPurgeService` deletes it for good, checking at start and every hour; that final
delete is the one described above, files included. 0 days switches the bin off and
deleting removes at once, as before; what is already in the bin then stays until an
administrator empties or restores it.

The table is called `items_all` and `items` is a view of the items outside the bin —
automatically updatable, so every existing query keeps reading and writing `items`
(INSERT/UPDATE/DELETE/RETURNING/FOR UPDATE go through to the table with its defaults) and
simply stops seeing binned items. The structure links of binned items are moved from
`item_relations` to `recycle_bin_relations`, so trees, BOMs, "where used" and roots behave
as after a real delete without a filter anywhere; everything else (attachments, history,
tags, assignees, files) stays in place, which is what makes restoring exact. Restore puts
each link back where both ends exist again, at the next free position if its old one was
taken meanwhile; a link to an item still in the bin from another deletion is handed over
to that deletion, so it comes back with it. Two kinds of links are left out, and the page
says how many: one that would close a loop in the structure as it is now, and one into an
assembly that went to review or release without the item since the deletion and is not in
progress (its approved BOM would change without a new revision). Restoring and emptying the
bin both lock the deletion first, so neither can undo the other halfway. Only three things deliberately read
`items_all`: the number-sequence rewind (a binned item still owns its number — the
duplicate-number bug of the earlier recycle-bin pull request), moving the file storage
(`StoragePaths.FileTables`, so a binned item's files move too — its other bug) and
clearing the database.

A migration that changes the item columns must `ALTER TABLE items_all` and re-create the
view: `SELECT *` in a view is expanded once, when it is created. A database made from
`db/schema.sql` replays migrations after 046, so 055 and 056 alter whichever of
`items`/`items_all` is the table.

### Large databases

Measured with 100 000 items. These rules keep it usable, and each was broken once:

- **The browser never asks for the whole database.** A project's tree loads `treeOf` — the
  project's items and every component reachable from them, also those owned by other projects
  (a plain `projectId` filter would lose shared parts). The pickers ("Existing item", the
  window that opens for a CAD transfer) ask for the first 50 matches of what was typed
  (`item-picker.tsx`), and "Whole database" for the first 500.
- **Search reads one column.** `items_all.search_text` (migration 097) is a generated column:
  the name, the number as typed and as shown, and every string value of the properties,
  lower-cased. PostgreSQL keeps it up to date, so no endpoint has to. The search is a plain
  `LIKE` over it, still a scan of the table but without unpacking each item's JSON. To
  make something else searchable, change `item_search_text()` **and** re-create the column:
  replacing the function alone leaves the stored values as they were.
- **Case is folded by `fold_case()`, not by `lower()` or `ILIKE`** (migration 098). Those two
  follow the locale the database was created with, and under `C` they know only A–Z.
  `fold_case()` names a collation (`pg_c_utf8`, or ICU's `und-x-icu` before PostgreSQL 17).
  `item_search_text()` names it itself, since `pg_restore` could not find `fold_case()`.
- **Order by what the index holds.** `idx_items_name` is on `left(file_name, 200)`, because
  PostgreSQL refuses an index entry over about 2.7 kB and names have no limit; the list orders
  by that expression first, then by the whole name.

A Part/Assembly can also be **duplicated** (the copy
gets a new number, a fresh status and owner) — from the tree, the copy lands right
under the original.

A Project itself can also be deleted (`DELETE /api/projects/{id}`, administrator only)
— this does NOT delete its items: `project_id` is set to `NULL` on all of them (not
cascaded), so Parts/Assemblies survive with their files, attachments, tags, history and
BOM relations intact, reachable afterward only through "Whole database". This also
protects items shared into another project's BOM via `item_relations` — deleting the
owning project no longer breaks that other project's structure.

A Part has four **kinds** (`properties.rodzaj`), each with a different set of fields and
a different icon in the tree: **Manufactured** (Material, Price, Additional notes),
**Purchased** (Manufacturer, Series/Type, Subtype, Order number 1/2, Price, Additional
notes), **Standard** (Material, Norm, Price, Additional notes), **Client-supplied** (Client, Name 2,
Additional notes). **Mass** (`properties.mass`) is one field above those, shared by every kind
and by Assemblies; the CAD integrations fill it in on upload, and changing the kind leaves it.

An Assembly has three kinds of its own in the same `properties.rodzaj`: **Wykonywane**
(manufactured), **Zakupowe** (purchased — Manufacturer, Series/Type, Subtype, Price) and **Klienta**
(client-supplied — Client). The strings deliberately differ from the Part ones ("Zakupowe" vs
"Zakupowa"), because that value doubles as the numbering-prefix key — the one shared
string is "Klienta", which shares its prefix too. Beyond its kind's fields an Assembly
has Mass and Additional information, like a Part. The generic key-value editor shows up only
for an assembly that already carries keys of its own (typed into that editor in an earlier
version), so they are not hidden and can still be edited or deleted. Assemblies created
before this version have no kind and show a hint prompting you to pick one.

**Client** (`properties.client`, table `clients`) — for the Client-supplied kind, on a
Part or Assembly, picked from the Clients catalog (Clients tab) the same way as
Manufacturer/Material: linked by name, not a foreign key. Next to it, **Name 2**
(`properties.clientName2`) — one of that client's second names/trade variants from the
catalog (table `client_name2`, a 1:N relation to the client — one client can have several,
e.g. different subsidiaries trading under the same parent name — not a 1:1 column) —
locked until a client is picked; the option list offers every Name 2 that client has,
empty if it has none. Changing the client clears a previously chosen Name 2. The Clients
tab's own left-hand list reflects this directly — a flat Name/Name 2 table, one row per
Name 2 (a client with none gets a single row with a dash), so every variant is visible
without opening a client — with a delete button right on each row. The "Add client"
dialog's name field is itself a picker over the same catalog and is "dynamic": typing/
picking a name that already exists switches it from creating a duplicate client to adding
a new Name 2 to that existing one instead (confirmed with a single "OK" instead of
"Add") — this is what keeps one client (e.g. "Bosch") from fragmenting into several
near-duplicate catalog entries just to record different Name 2 variants.

Separately from `properties.client` above, the **Clients catalog** (`clients` table,
Clients tab) is its own first-class entity: name/location, its list of Name 2 entries
(`client_name2`), contact people (`client_contacts`), and its own document tree
(`client_nodes`) for e.g. norms or reference files, independent of `items`/`item_relations`.
A Project can optionally be linked to one (`projects.client_id`) — the client's detail
panel then lists every Project assigned to it (scoped to what the current user can
access), with a button to jump straight there. A Project can also optionally point at one
specific Name 2 of that client (`projects.client_name2_id`), picked right next to the
Client field in the project's own form — cleared when the client is changed, and set back
to null (not deleted) if that Name 2 itself is later removed. The project selector dropdown
and the project's own row at the top of its structure show "Project (Client, Name 2)" when
set, and everywhere the project list is sorted by client name, then Name 2, then the
project's own name.

A project can also point at a **Project lead** (`projects.lead_contact_id`) — one specific
person from that client's contact list (`client_contacts`), shown next to Client/Name 2 in
the project's own properties. Either a contact belonging to the client directly, or one
belonging to the exact Name 2 the project is linked to (never a contact of a *different*
Name 2 of the same client — enforced in `ProjectEndpoints.ValidateLeadContactAsync`, the
same "must actually belong together" check as `client_name2_id` itself). Cleared when the
client or the chosen Name 2 changes, and set back to null (not deleted) if that contact is
later removed.

A project also carries a `closed` flag, toggled by a button in its own properties. A closed
project drops out of the "active" lists (selector, "My projects", the new-item project
picker) but keeps existing exactly as before otherwise — its items remain fully searchable
through "Whole database", and the same button reopens it. `GET /api/projects` always
returns every project regardless of `closed`; each list decides for itself whether to filter
closed ones out (the project detail view, reached directly by id, deliberately does not, so
a closed project stays reachable and toggleable once you land on it).

**Series/Type** (`properties.productType`, table `manufacturer_product_types`) and
**Subtype** (`properties.productSubtype`, table `manufacturer_product_subtypes`, keyed to
the series) form a two-level catalog per manufacturer (Manufacturers tab). The link to an
item is by name only, like manufacturer and material, so deleting a catalog entry never
rewrites items that already reference it. The whole Manufacturer → Series/Type → Subtype
chain cascades both ways, but differently in the two places it shows up: on the item
properties form (`ProductTypeAndSubtypeFields`, property-fields.tsx) both fields are
ALWAYS visible, only disabled while the level above is empty (Series/Type with no
manufacturer, Subtype with no series) — deliberately, so nothing appears to vanish; in the
"Whole database" filters (`ProductTypeFilterSelect`/`ProductSubtypeFilterSelect`) the lower
filter appears only once the one above it is set. In both places, changing (or, in the
filters, clearing) a higher level clears/hides the lower ones. The subtype is optional — a
series with none simply offers an empty list.

A Part/Assembly has a state machine: `w_pracy → sprawdzany → (w_pracy | wydany) →
w_pracy` (in progress → under review → (in progress | released) → in progress), plus
`wydany → anulowana → w_pracy` (released → cancelled → in progress; going back from
`wydany`/released OR `anulowana`/cancelled bumps the revision number, with an optional
comment on the revision). `anulowana` is only ever reachable FROM `wydany` — an item must
have been released before it can turn out to be unneeded. An assembly with a cancelled
item anywhere in its BOM (recursively, at any nesting depth —
`FindCancelledDescendantLabelsAsync` in `ItemEndpoints.cs`, the same CTE pattern as
`BomEndpoints.FetchBomRowsAsync`) can't itself become `wydany`; `PATCH /status` rejects
that with a 400 naming the cancelled items, which lands directly in the frontend's status
confirmation dialog (`StatusControl`) with no separate dialog needed. `anulowana`, like
`wydany`, is always ownerless — `/lock`/`/release` reject both status values identically.
Outside of the `w_pracy`/in-progress status, editing the name/properties is locked —
exception: price/currency/price type are always editable. An item's icon in the tree/list
turns red for the `anulowana` status (`STATUS_ICON_COLOR` in `item-visuals.ts`). At the bottom of a
Part's/Assembly's properties panel you can see the **History**: when and who created
the item, every status change (when/who/from-to), every revision with its comment
(when/who/description), every attachment added/removed (when/who/file name), and every
owner lock/release (when/who), joined into one chronological list. The panel draws it as a
graph by default (`item-history-graph.tsx`, the list is a click away): `history-graph-rows.ts`
turns the history and the item's problems into rows, in the browser. It takes a new revision from
the status change that starts it (released or cancelled → in progress), because the history has a
`revision` entry only when a comment was given, and counts back from the item's current revision.

**What was approved stays as approved.** Every endpoint that changes an item or its BOM checks
the status first, for a quick answer, and again in its transaction with the item's row held
(`ItemEndpoints.LockForEditAsync`, `FOR NO KEY UPDATE`); `PATCH /status` holds the same row before
it looks at the BOM. A new endpoint that changes an item has to do the same, or its change can
land in an item released between its check and its write. The same goes for anything else a
decision rests on -- the owner, the files, a position in the BOM: it is read after the item is
held (`LockItemAsync`), not taken from what was read before. Whoever holds more than one item
(an assembly being approved holds its whole BOM, a deletion holds a folder's contents) takes
`StructureEndpoints.LockStructureAsync` first, so that two such operations cannot each hold what
the other is waiting for.

**Owner and lock** (`owner_id`/`owner_locked`) — independent of status. The creator of a
Part/Assembly immediately becomes its owner and the item is locked: while the lock
lasts, only the owner can edit it (properties, name, visibility, moving to another
project, attachments, the BOM structure underneath it) — **not even an administrator
bypasses this**. Anyone can lock a released item, becoming its new owner; only the
current owner can release it — **except an administrator, who can also take over
(`POST /lock`) or force-release (`POST /release`) a lock held by someone else, and can
change a locked item's status (`PATCH /status`) regardless of who owns it**, for cases
like a coworker being away. An item in the `wydany`/released status is always released
and has no owner — it cannot be locked. In the tree this is shown by a lock icon: green
(locked by you), yellow (by someone else), open (released).

An Assembly's BOM shows: position (editable by typing an integer — must be unique within
that BOM — or by dragging the row), Name, Quantity, Material, Processes, Norm, Manufacturer, Series/Type, Subtype, Order
number 1/2 (missing fields shown as "-"), together with nested items (parts of nested
assemblies, position in the form `2.1`). CSV export in two variants: full (every
occurrence listed separately) and aggregated (the same component used several times in
different places — one row with the combined quantity, expanded through the whole
chain). Both end with price, currency and net/gross; the same files in the documentation ZIP
never have them, because that archive is what suppliers are sent.

Under the BOM stands what the assembly **costs** (`GET /api/items/{id}/bom/cost`, `BomCost.cs`):
unit price times expanded quantity, one total for each currency and for net and gross, never
converted. A purchased assembly with a price counts as a whole, without its own BOM; client-supplied
items are free; whatever has no price is counted and listed. Nothing is shown while no component has
a price. "Price and assembly cost" in Settings → BOM switches the line and the CSV columns off.

**Import** (Settings → Import, administrator; `ItemImport.cs`, `CsvText.cs`) creates Parts,
Assemblies and BOMs from a CSV file with one line per item; an item used in several assemblies has a
line for each, with the same number. The file is checked and previewed first and saved in one
transaction or not at all. Column names and kinds are understood in Polish, English, German and
French, whatever the language of the interface; the separator and the encoding are recognised. Items
get EasyPDM's own numbers and keep the one from the file in `properties.importedNumber` (not copied
by Duplicate). An item with that number already in the database is used as a component but never
changed, nor is its BOM, so a file can be imported again after adding lines. New items belong to
nobody, so that anyone can edit them. Missing materials and manufacturers (with their types) are
added to the catalogs; an unknown client is an error, because clients carry contacts and projects.
A name is looked up exactly first; another case is accepted while one entry alone fits it, and is an
error (`ambiguousName`) when several do, as the catalogs may hold "Firma" and "FIRMA" side by side.
Processes, files, revisions and statuses are not imported.

The reverse view is also available (`GET /api/items/{id}/used-in`) — every assembly, at
any depth and across projects, that contains a given item, shown on the item's own
detail panel above History.

Attachments (`item_attachments`) are a mechanism separate from the structure — any file
(e.g. CAD) can be attached to a Part/Assembly/File from the properties panel; they
cannot be added or removed through the tree on the left.

The dedicated roles come in two kinds. `pdf`, `step`, `image` and `mesh` are single-slot: a new one
replaces the previous one. `cad` and `drawing` accumulate, so earlier revisions stay — but the
macros name files `record name.REVISION.ext`, so the same file name on the same item means the
same revision sent again, and that row is replaced instead of a second one being added
(`ReplaceExistingRoleAttachmentAsync`). Only a row of the item's current
revision (or one from before revisions were recorded) is replaced, because the revision can be missing
from the name, see `revision_in_file_name` below. The old file is deleted only when it is not the path
the new row uses, because `/register` with shared storage copies the new file over the same
path first. Before this every re-send of a part in work added a row, and with shared storage
all of them pointed at one file, so deleting any of them deleted it from under the rest.

With `system_state.keep_file_versions` on (Settings → File storage, off by default), a replaced or
removed `cad`/`drawing` file is kept: its row moves to `item_file_versions` and the file stays where
it is (`FileVersions.cs`). Not kept are a file with the same content as the new one and one the new
one was written over. Restoring a version swaps the two rows without copying anything, only while
the item is in progress and only within its current revision, because a released revision keeps the
files it was released with. `item_file_versions` is one of `StoragePaths.FileTables`, so backups,
moving the storage and final deletion include it. While the option is on, `GET /api/config` returns
an empty `storageRoot`: a client sharing the disk copies the new file over the old one before the
server hears of it, and without a location it uses HTTP instead.

A **candidate** (`item_candidates`, `item_candidate_files`, `CandidateEndpoints.cs`) is somebody's own
version of the CAD file, sent without touching the item, so neither the owner lock nor the status
stands in its way. It is offered only after `submit`, and a person has one per item. Accepting takes
the same locks as a status change and a BOM edit, starts a revision on a released item, turns the
candidate's files into attachments where they lie, and keeps the CAD file it replaces as an earlier
version whatever the setting says. It is refused in review, and while somebody other than the
candidate's author holds the item: their unsent work would silently replace the picked file.
`based_on` is the CAD version the author started from, found by the stamp the add-on sends.

A **drawing** (`item_type = 'drawing'`, `DrawingEndpoints.cs`) is for the drawings that do not belong to
exactly one part: several of one part, one of several parts, a diagram of none. What it shows is in
`item_drawing_links`, which is not the BOM: no quantity, no cost, and a drawing is never a component.
`checked_revision` on the link is the revision of the item the drawing was last checked against; while
the item has a higher one, `GET /api/items` says `toCheck`. "Checked" is allowed in every status, since
mostly it is a released drawing the new revision has not touched, and the mark stops nothing. The links
themselves change only while the drawing is in progress. `documentNumber` is an ordinary property, so
the search finds it; the number prefix has the key `Rysunek`. Drawings sent with a part by the CAD
add-ons stay attachments of that part. A drawing has no candidates and no Duplicate.

From a Project/Assembly/Part/Drawing
you can download **documentation** — a ZIP collected from all attachments within a given
scope (the whole project, or a given Assembly/Part together with its subtree), with a
choice of which file extensions to include. The drawings linked to what is in the scope come with it.

The FreeCAD add-on always sends the file over HTTP. A path from `GET /api/config` does not prove the client and the server share a disk: with FreeCAD on Windows and the server in Docker, `os.makedirs` happily created a local `C:\data\storage`, the copy went there, and `/register` failed; when the row already existed, a re-send reported success with nothing sent. The SolidWorks macros still try `/register` first, but they create only the last folder level, so a storage root that does not exist on the client sends them to HTTP. The SolidWorks macro registers a same-name file again after copying it over the old one, with its version stamp (`contentVersion`, see `POST /api/items/cad-versions`), so the server records the new file; a server before 0.7 refuses that, and the copy is then left as it is.

An item's number (`item_number`) comes from a single, global PostgreSQL sequence —
deleting an item does NOT automatically free its number (standard sequence behavior).
An administrator can manually rewind the sequence to a given number (Settings →
Numbering) — this only works when no existing item already has that number or higher,
so it lets you reclaim the numbering "tail" left behind by deleted test items without
risking a collision.

What the user sees is that number dressed in three things, all stored **on the item** and
frozen when it is created: a letter prefix per kind (`item_number_prefix`, from
`item_number_prefixes`), a minimum width to zero-pad to (`item_number_digits`), and whether
the item's own name is appended in brackets at all (`item_number_with_name`) — the last two
from `system_state`. Changing any of these settings therefore affects only items created
afterwards. That is not conservatism for its own sake: the CAD macros build a
file's name out of this number, so the name lives on disk and inside `item_attachments`,
where nothing can rewrite it after the fact. `ItemNumbering.Label` composes the three
parts in one place and the API ships the result as `itemNumberLabel` next to
`itemNumber`/`itemNumberPrefix` — the same pattern as `revisionLabel`, so that the web
frontend and the CAD integrations never compose it themselves (and never disagree).

`system_state.revision_in_file_name` (Settings → Numbering, on by default) is frozen on the item in the
same way (NULL = on) and answered as `revisionInFileName` wherever an item is. Off, the add-ons call the
`cad` and `drawing` files `C0005.SLDPRT` for the life of the item, so nothing that points to them breaks
at a new revision; STEP, PDF and the rest keep the revision. Revisions are then told apart by
`item_attachments.revision_number`: for replacing a file, for the limit of earlier versions, and in the
documentation ZIP, where the CAD file of an earlier revision gets the revision put into its name.
`GET /api/config` returns no `storageRoot` while the setting is off or any such item exists, for the
same reason as with earlier versions: a client sharing the disk would copy revision B over the released A.

With `system_state.item_number_hex` on, new items are numbered in hexadecimal. `item_number` stays an
integer from the same sequence; the form is frozen as a **negative** `item_number_digits` (`-4` =
hexadecimal, at least four digits), so everything that already passes that value to
`ItemNumbering.Label` writes the number correctly. SQL has the same in `item_number_label()`. The
two forms can meet (item 16 in hexadecimal is `10`), so numbers are taken through
`next_item_number()`, which skips one whose label is in use.

The one exception is a mistake caught early: changing a Part/Assembly's kind recomputes
the prefix for as long as the item has no attachment in any of the dedicated slots
(`preview_role` of `cad`, `drawing`, `pdf`, `step`, `image` or `mesh`). Those are the files whose names the
macros derive from the number; ordinary attachments keep their own names and block
nothing. Once a dedicated slot is filled, `PATCH /properties` REFUSES a kind change
outright rather than applying it with a stale prefix, and the item payload carries
`kindLocked` so the UI can grey the buttons out. Only a real change is refused — resending
the same kind passes. The number itself never changes.

The item's name follows the same rule, since it is part of the record name and so of the file
name, `C0005(plate).A.sldprt`. `PATCH /name` refuses a real change once a dedicated slot is
filled, and the payload carries `nameLocked`. The exception is an item frozen without the
name in its record name (`item_number_with_name = false`, `C0005.A.sldprt`): the name never
reaches the file there, so it stays editable.

The full name of an item — its **record name**, composed once by `ItemNumbering.RecordName`
and shipped as `recordName` — reads `prefix + padded number` immediately followed by the name
in brackets: `C0001(plate)`, or just `C0001` with the name switched off. The revision letter
and the extension are appended for a file on disk: `C0001(plate).A.sldprt`. Every macro's
name matching treats both the bracketed name and the space that older files were saved with
as optional, so it still recognizes files written under any earlier convention.

Because the name may be missing from the file name, both VBA macros also write it into a
document custom property, `EasyPDM_Name`, next to the link properties they already keep
there — that property is then the only place in the document where the name appears, and
drawing templates can pull it from there. Both also write `EasyPDM-Mass` and
`EasyPDM_Material`, and read them back onto the item's `mass`/`material` properties in a
single PATCH right after the save.

In SolidWorks neither property holds a value but an expression —
`"SW-Mass@@Default@<file name>"` and `"SW-Material@@Default@<file name>"` — which SolidWorks
resolves on rebuild/save, so both track the model by themselves; the macro reads the
*resolved* value. The surrounding double quotes are part of the value, not notation: without
them SolidWorks leaves the text alone and never evaluates it. When a value comes back still
looking like the expression (an unresolved one, e.g. a Part with no material assigned), it is
logged and dropped rather than sent — that is how `SW-Material@@Default@C0014.A.SLDPRT` once
reached an item's material field.

FreeCAD stores neither, so its add-on computes both at upload and sends them straight to
`PATCH /properties`, with no document property in between (`part_material_and_mass`). It looks
only at the part's final solids — visible `Part::Feature` objects that no other `Part::Feature`
consumes and that have a volume — so sketches, intermediate features and hidden helper bodies
do not count. The material is sent only when all those solids share one that is not FreeCAD's
"Default"; the mass, volume × density, only when every solid has a material with a density,
because a partial sum would be a plausible-looking wrong number. A very small mass is written
out in plain decimals rather than as `1.58e-05`. Assemblies are skipped, as in the other two.

FreeCAD also shows names inside the file, so a renamed file alone is not enough: inserting a component lists object labels, and the assembly tree lists the labels of its links, which were copied from the object at insertion ("Body", then "Body001"). `_label_main_object` therefore gives a part's single final solid, or the outermost `App::Part` holding it, the record name without the revision, and `_label_links` gives an assembly's links the record names of their components. A linked document counts as a PDM file when its label equals its file name and carries the revision, the pair the macro itself sets, so no server lookup is needed. A label that already is the record name, or that name plus FreeCAD's numeric suffix for a second copy, is left alone. Since what reaches the PDM is the file on disk, `_save_local_as_pdm_name` saves even when the path does not change; without that a re-sent assembly went up with its old labels.

Drawings are skipped entirely, material is written for Parts only (an Assembly has none of
its own), and a mass that is empty or not a plain number is logged and skipped — it is
normalized to digits and one decimal point first, since it can arrive with a unit and a
locale decimal comma.

Before any of that, when the macro opens the browser to create a new item it passes the
document's material along in the deep link (`&material=`), read straight from the CAD API
rather than from `EasyPDM_Material` — at that point nothing has been saved yet, so the
expression does not exist. `pending-create-ticket.ts` picks it up and `AddNodeDialog` shows it
in the Material field, so the value is visible while the item is being created instead of
appearing by itself right after the upload. A duplicate keeps the source item's properties:
that choice was explicit.

That field is then **read-only** (`materialLocked`, handed down to `MaterialField`): the macro
writes the material onto the item from `EasyPDM_Material` right after the upload anyway, so a
choice made here would be overwritten moments later — offering one was the confusing part. The
deliberate change is made on the item once it exists, where the field is editable as usual. A
duplicate's material stays editable, because it was copied from an item someone picked. The
locked variant is a plain disabled `Input`, not a disabled `Combobox`: the material may not be
in the catalog yet when the dialog opens, and a `Combobox` shows nothing for a value outside
its list.

A material the catalog does not know yet is inserted by `MaterialCatalog`
(`INSERT … ON CONFLICT (name) DO NOTHING`, so two macros sending the same one concurrently
cannot collide), called from **both** paths that can carry one: `PATCH /properties` (the macro
after an upload) and `POST /nodes` (creation, where the material comes from the dialog the
macro pre-filled). While only `PATCH` did it, an item created with a CAD material carried a
name the catalog did not have until the upload landed. The macros read the material off the
document rather than from a list, so without this the item would carry a material that could
neither be picked again nor used as a filter. Only the name is created; group and subgroup
stay empty.

**Processes** (`processes`, migrations 061 and 062, the "Processes" menu) are a catalog like
materials: a name and optional description in each documentation language (see below), and
`for_parts`/`for_assemblies`, at least one of them true. Names are not unique (062 dropped 061's `lower(name)` index): "Hardening" to 50 HRC and
"Hardening" by induction are one process with two specifications, told apart by the
description. A manufactured Part ("Wykonywana") or Assembly ("Wykonywane") therefore stores
its choice in `properties.processes` as `{id, name, description}` objects: the id tells the
variants apart, and the copied name and description keep a released item at the
specification it was released with when the catalog entry is edited or deleted. A process
already chosen keeps its copy; a newly chosen one takes the catalog's current text. Entries
whose id is no longer in the catalog stay listed so they can be unticked, and a plain string
(the format before variants) still reads as a name. Switching the kind away from
manufactured clears the list with the other fields of that kind. The picker is a multiple
combobox that opens on click and filters by name and description; the picks are not shown
as chips inside the field but listed below it at body size, each with an × (Escape, which
in Base UI's multiple mode clears the selection, is ignored). The catalog view filters by
text and by applies-to. The add dialog's name field suggests
existing processes and notes when a name is already used, without stopping a new variant.
The BOM shows the processes as a column after Material, and both CSV exports carry them after the
order numbers, `Name (description)` comma-separated. A new CSV column goes to the end, so existing
ones keep their positions; the last is the item's current status, in the project's language
(`csv.status…` in `DocumentLabels.cs`). Quantities and prices have a decimal comma when that
language is Polish, German or French, and a point otherwise. Clearing the database in Settings has
the catalog as a category of its own.

**Documentation languages** (`project_languages`, migration 063, Settings → Language) are
independent of the per-browser interface language. A code is 1–3 letters A–Z — a CHECK
backs it and the API upper-cases what was typed — because it will end up in field and
column names; names are unique regardless of case. Exactly one row is `is_default`: a
partial unique index forbids two, the switch runs in one transaction, and the default
cannot be deleted. The list is seeded with English (default) and Polish.

A project (migration 064) has `main_language_id`, defaulted through
`default_project_language_id()` so that every INSERT gets it, the sample project included.
It is a snapshot: changing the default later does not move existing projects.
`multilingual` with `project_language_links` lists a multilingual project's languages,
always including the main one (the API adds it); a monolingual project has an empty list.
They are saved through their own `PATCH /api/projects/{id}/languages`, for the same reason
as `/closed`. A language used by a project cannot be deleted (`ON DELETE RESTRICT`, which
PostgreSQL reports as 23001, mapped to 409).

Process names and descriptions live in `process_texts`, one row per language. Migration
065 moved the old `processes.name`/`description` to the language that was the default at
the time and dropped the columns; since 061 and 062 assume `processes.name`,
`db/schema.sql` marks them and 065 as applied so a fresh install does not run them against
a schema without it. The catalog shows the default-language text, or another language's
with `languageId` saying which; the add/edit dialog writes the default language and `PUT
/api/processes/{id}/texts` replaces all languages at once. A language holding some
process's only name cannot be deleted. A picked process also copies `texts` into its
`properties.processes` entry, so the item panel, the BOM and the CSV exports show it in
the main language of the project it is viewed in (the BOM root's project for CSV) while
keeping the snapshot rule; the frontend passes that language through a small context set
by the item panel and the add dialog.

An item's name is in its project's main language; translations go to
`properties.nameTexts` (`{languageId, name}`), so they follow the normal properties rules, with
one exception: a list sent to `PATCH .../properties` may only add translations. One that would
change or remove any is answered with 409, because its sender may not know of a colleague's
change; `PATCH .../name-texts` is the way to do that.
`GET /api/item-names?languageId=&itemType=` gathers every part's or assembly's names in
all languages and returns those in the requested language with the others as translations;
the add dialog suggests them and copies the translations when the typed name equals a
suggestion.

**Labels in documents** (`document_labels`, migration 069, Settings → Language) hold the
text the program puts into generated documents — for now the BOM CSV headers, later the
drawing title block fields. A row exists only for a label an administrator changed;
otherwise `DocumentLabels` falls back to the built-in text for the language code
(PL/EN/DE) and then to English, since documentation languages are created under arbitrary
codes. Saving an empty text, or one equal to the built-in, deletes the row so the label
keeps following the built-in.

An assembly's child list is part of what is released: `POST/DELETE .../children`, the
position and reorder endpoints and creating a node with a `parentId` refuse a parent
outside `w_pracy` (`StructureEndpoints.StructureLocked`). Only the parent's status
matters, so a released item can still become a component of an assembly in progress. `GET
/api/items` takes an optional `limit` (the whole database view sends 500) and sets
`X-Truncated: true` when more rows matched; without it the list is complete, as the macros
and pickers expect. Migration 070 adds catalog `texts` to process entries of items in
`w_pracy` that predate them; the item panel offers a manual refresh from the catalog for
entries that differ from it.

### The phone layout

Below 768 px (Tailwind's `md`) a list and its details are two screens instead of two columns. The
choice is made in CSS (`max-md:hidden` on the one that is not shown), so nothing is laid out by
script and a wide window looks exactly as it did; column widths dragged by the user are passed as
CSS variables that only `md:` classes read. `hooks/use-phone-details.ts` holds which of the two is
shown and adds a browser history entry when the details open, so the phone's Back returns to the
list. A new view with a list beside its details should use the same hook and `PhoneBackButton`.

The view with open details carries `data-phone-details`; the toolbars in `App.tsx` hide themselves
by it (`group-has`). The icon rail is replaced by `PhoneMenu`, which reads the same `NAV_OPTIONS`,
and the settings column by a drop-down list. A button shown only on hover needs
`[@media(hover:none)]:opacity-100`, or a touch screen never shows it.

### Selecting several items in the tree

Rows are selected with Ctrl (Cmd) + click, alongside the older "Select multiple" button and
its checkboxes — the button stays because a tablet has no Ctrl key. A Ctrl+click turns
selection mode on by itself, since the checkboxes and the action bar only exist in that mode
and the first such click would otherwise select something invisible.

The selection records the **parent of the clicked row**, not just the item's id. The same item
can hang in the tree in several places at once — as a root of the project and under an
assembly — and "remove from the structure" detaches one named place: `removeChild(parent, id)`
plus `moveItemToProject(id, null)` for a child, or clearing `showInTree` for a root. Without
the row's parent there would be no way to tell which of those a selection meant. It is exactly
what the single-item action does, done for each selected row.

While anything is selected, the action bars for the current item and for the project step
aside. Both are positioned absolutely over the selection bar, and both carry a button named
like one of the bulk ones: two "remove from the structure" buttons stood side by side, one
acting on the previewed item and one on the whole selection, with nothing in their appearance
to tell them apart. The bulk one is also named "Remove selected from the structure", matching
"Delete selected" next to it. If the previewed item was among those detached, the panel falls
back to the project, as it does after a single detach — the "it vanished from the tree" cleanup
does not catch this, because the record still exists, only without a project.

### The model preview is a picture, not a rendered STEP

The preview box above an item's properties shows a **PNG screenshot** that the CAD macro takes
at upload time and sends as an attachment with `preview_role = 'image'`. The STEP file is still
exported and uploaded exactly as before (`preview_role = 'step'`) — it is there to be
downloaded; it simply no longer drives the display.

It used to. The browser fetched the STEP, parsed it with `occt-import-js` (OpenCascade compiled
to WebAssembly), tessellated every surface, ran `THREE.EdgesGeometry` over each resulting solid
and rendered the lot with three.js. All of that produced a **still image**: one
`renderer.render()`, no animation loop, no orbit controls, nothing to drag. The cost was paid on
every item a user opened, by every user, and it did not scale with the STEP file's size but with
the geometry's complexity — a 40 kB file full of fillets and splines tessellates into hundreds of
thousands of triangles. Dropping it removed **7.8 MB** from the published bundle, 7.6 MB of which
was the OpenCascade `.wasm` binary that every browser downloaded and compiled.

Taking the picture needs the document to be **active**: saving an image captures the active
viewport rather than the document the call names, and while an assembly is being sent the active
document is the assembly — so every component was handed a picture of the assembly it came from.
The SolidWorks macro therefore activates the document, captures, and activates the previous one
again; FreeCAD can take a named document's view without switching anything, so nothing moves on
screen there.

Two consequences follow from where the screenshot comes from:

- **No STEP, no picture.** The macro takes the screenshot inside its STEP-upload step, so
  clearing the "export STEP" checkbox leaves the item without a preview, and the box says so
  rather than showing an empty frame.
- **Deleting the STEP deletes the screenshot.** It exists only to depict that model, so
  `DELETE /api/attachments/{id}` on a `step` attachment also removes the item's `image` one
  (`DeleteRoleAttachmentsAsync`). Without that, the store would accumulate pictures nothing
  displays and nothing can be traced back to a model.

`image` is single-slot like `pdf`/`step` (not accumulating like `cad`/`drawing`): a screenshot
shows the model's current shape, so a new upload replaces the previous one.

Items uploaded before this change keep their STEP and lose the preview until they are sent up
again — there is no renderer left to fall back to, which was a deliberate choice: keeping one
would have meant keeping the 7.6 MB dependency for everyone.

STEP/IGES/STL are therefore no longer previewable anywhere in the app, including the attachment
preview dialog; they get a download button. `previewKindOf` now recognizes PDFs and raster
images only.

### Turning the model in 3D: a GLB from the CAD add-on

The picture stays the preview, but an item can also carry a **light GLB** (`preview_role =
'mesh'`, migration 087) that the browser turns with the mouse. The rule from above holds: the
browser never reads the STEP. The CAD add-on, which has the model open and tessellated already,
writes the GLB at upload next to the STEP and the picture — SolidCraft's companion with
SolidCraft's own glTF export, the FreeCAD add-on with `glb.py` from the same combined shape as
the STEP (each face tessellated on its own, so faces shade smooth and edges stay sharp).

- **Like `image`:** single-slot, replaced by a new upload, deleted together with the STEP, left
  out of the attachment lists. Only `.glb` is accepted. A server with an allow-list of file
  types must list `.glb` (it is among the CAD suggestions); the add-ons treat a refusal as "no
  3D view" and finish the upload.
- **An STL is converted** (`StlToGlb.cs`) for CAD programs that save STL but not glTF (the SolidWorks macro): binary or ASCII, corners welded by position and normals averaged within 30° per corner, so curved faces shade round and edges stay sharp; stored under the `.glb` name. STL is taken as Y-up, as SolidWorks writes it.
- **Made smaller once, on the server** (`GlbQuantizer.cs`): positions become 16-bit in each
  mesh's bounding cube and normals 8-bit (`KHR_mesh_quantization`, read by three.js without a
  decoder), indices 16-bit where they fit. The way back from the cube goes on a new child node,
  because a node's transform also moves its children. Anything it does not fully understand is
  kept as sent, and an upload never fails over it. Downloads of a mesh are gzipped on the fly;
  a SolidCraft GLB of 111 kB is stored as 57 kB and travels as 37 kB.
- **The viewer** (`model-viewer.tsx`) is a lazily imported three.js chunk of about 170 kB
  gzipped, loaded only when "Turn in 3D" is clicked; the button shows the file's size first. It
  renders when the camera moves, not in a loop, decodes Draco-compressed GLBs with the decoder three.js ships, bundled next to the viewer and fetched only for such a file, and draws feature edges (over 25°) up to 1.5 M
  triangles. Settings → Appearance can switch it off per browser for weak computers.
- **Measuring and section** (`model-measure.ts`) run in the browser on the same mesh; the server
  takes no part. A click (not a drag) picks a point, landing on a corner within 12 pixels; two
  points on parallel faces also give the distance between the faces. The section is a clipping
  plane, with the inside of the walls drawn in one flat colour so the cut looks solid; a click on
  the cut lands on its outline, so two clicks give a wall's thickness. The triangles are only
  searched on a click. Units: glTF is in metres, and the FreeCAD, SolidCraft and MitCad files
  are; a GLB made by `StlToGlb.cs` (known by its `generator`) carries the numbers of the STL, taken
  as millimetres, and the view says so. Curves are as exact as their triangles. Settings → Appearance chooses
  millimetres or inches for the result, per browser; that changes only how it is written.

### Asking the browser for a form without opening a tab

Sending an assembly needs a form for every new component. The macro used to open a tab for
each one, preceded by a native message box — not to confirm anything, but because Windows'
foreground-stealing protection lets only the **first** programmatic browser-open of a run take
focus and opens every later one silently in the background. Without a click in between, the
form appeared in a tab nobody could see while `WaitForTicket` polled for input that could not
be given. On an assembly with forty parts that was forty clicks and forty tabs.

The browser is already open and already polling, so no new tab is needed. The macro leaves its
request in `CadRequestStore` (in memory, keyed by user, same reasoning as `CreateTicketStore`)
and the open tab picks it up through `use-cad-requests.ts`, handing it to the very same
`PendingTicketBanner` and `AddNodeDialog` that a URL-borne ticket feeds. Nothing about the form
itself changed.

A request is addressed to **one run of the macro**, not to the account. The CAD program
generates a run id, passes it to the browser in the deep link, and the tab keeps it in
`sessionStorage` — which survives a reload but reaches no other tab and no other machine. A tab
claims a request only when the id matches. Keying by user alone assumed one run per person, and
that stops being true the moment the same account is signed in to a browser on a second
computer: a request from one computer was handed to the tab on the other, which showed the form
to someone else entirely. That happened in practice, which is why the id exists.

It is also why the **first** component of a run still opens a tab: that open is how a tab on
this machine learns the run id, and until one has, the macro has nobody to hand a request to.
That first open no longer shows a message box, because the first browser-open of a run takes
focus by itself — the Windows rule above only bites from the second onwards. A normal run is
therefore one tab and no clicks, against one tab and one click per component before.

The main document, sent last, takes the same route, without the `component` flag, so its form keeps the project and parent pickers. It used to build a deep link every time, which left a second tab at the end of each assembly upload for that one form. A single part has no tab of its run yet, so it opens one as before. The picker in that form, like the one for downloading, is sorted newest number first in `PendingTicketBanner`; `GET /api/items` still returns name order for the screens that rely on it.

Once a tab has claimed a request, the macro calls `AppActivate "EasyPDM"` to hand focus back.
The CAD program comes forward in between for a good reason — for the previous component it saved
the file, exported the STEP and redrew the graphics window for the screenshot — but the next
thing needed is the form. It works because Windows lets the application that *currently* holds
focus give it away: the same rule that forced the clicks, used in the other direction. The match
is on the start of the window title, so nothing happens when EasyPDM sits in a background tab,
and a failure is swallowed, being a convenience rather than part of the upload. In FreeCAD the
problem was the other way round: nothing had to raise the browser, because the tab comes
forward by itself when it takes the request — it was the macro's own waiting dialog, created
straight afterwards, that took focus back. `WA_ShowWithoutActivating` did not stop it: under
Wayland it is the compositor, not the application, that decides whether a new window gets
focus. The dialog is therefore gone; FreeCAD waits like the SolidWorks macros
always have, polling with a message in the status bar and `processEvents` keeping the UI
alive. The `wmctrl`/`xdotool` attempt stays as a fallback for X11 only.

The same rule explains why the *first* open did not raise the browser either. Under Wayland a
launched program gets focus only if the launcher passes an xdg-activation token, and Python's
`webbrowser.open` just runs `xdg-open` without one. FreeCAD now opens addresses through
`QDesktopServices.openUrl` (`open_in_browser`), which since Qt 6.6 obtains the token on
FreeCAD's behalf and passes it on — valid at that moment, because the user has just started
the macro and FreeCAD has focus. `webbrowser.open` remains the fallback.

The token only helps a browser that is being *started*. A running one receives the address
from a short-lived helper process, and whether it then honours the token is up to the
browser — in practice a closed browser came forward and an open one did not. So on Linux,
after opening a tab, the macro also asks the compositor directly: `_raise_via_kwin` writes a
small KWin script, loads it over DBus (`org.kde.KWin /Scripting`), runs and unloads it — the
same route `kdotool` takes, and one Wayland does allow, because it is the compositor itself
that activates the window. It tries during the first three polls, since the page needs a
moment to load and set its title, and no more, so as not to pull focus from someone who went
back to FreeCAD on purpose. The window is matched by the app's full `<title>` at the start of
its caption: matching on "EasyPDM" alone was ruled out by a probe of a live session, where a
Shotcut project called `EasyPDM2.mlt` would have been raised instead. Outside KDE it falls
back to `wmctrl`/`xdotool` (X11), and on Windows none of this runs.

The same KWin route works the other way round in the add-on's Download. Its summary opens right after the item was picked in the browser, so as a parentless window it stayed hidden behind it. `_show_on_top` first asks KWin to activate FreeCAD's window, matched by process id and, for a sandboxed FreeCAD whose pid KWin does not see, by window class, and then opens the box with the main window as its parent.

That is also why the app itself can call the person back: when a request is taken and the tab
does not have focus, it shows a desktop notification whose click switches to it. A click is
the one mechanism no window system refuses, because the switch is the person's own doing.
Permission is asked once, from a button in the macro's own dialog — browsers reject a request
made without a fresh user gesture — and a focused tab shows nothing, there being nothing to
call back from.

The one thing that cannot be assumed is that a browser is watching at all — it may be closed,
or the server unreachable. So the macro publishes, then polls `GET /api/cad-requests/taken` for
a few seconds; the tab marks the request taken the moment it claims it. No signal means nobody
is there, and the macro falls back to the old path — message box, new tab — rather than waiting
on a form nobody will see. That fallback is where the message box still lives — ahead of the
tab it opens, and only from the second component onwards, where the focus rule applies.

`taken` is returned as a flat `1`/`0` rather than a boolean inside a nested object, because the
JSON parsers inside the VBA macros only have `JsonGetString` and `JsonGetLong`; a flat number is
the only shape they can read without being given a parser.

### The transfer progress list

While a CAD macro uploads or downloads, the app shows a list of the files involved on the right,
ticking them off as they go. The state lives in `TransferProgressStore` — in memory, no table,
the same choice and the same reasoning as `CreateTicketStore`: it is worth seconds to minutes,
nobody needs it afterwards, and a restart losing it costs nothing, because progress is
information about the work rather than part of it.

It is keyed by **user**, not by a session id. The browser therefore asks plainly "what is my
macro doing?" (`GET /api/progress`) without having to learn an identifier from anywhere, which
also works when the tab was opened before the macro ran. One run per person at a time is a safe
assumption — nobody clicks Upload in two CAD programs at once — and a new run simply replaces
the old one.

The macro declares the **whole list up front** and then marks entries off. Without the complete
list from the start the counter would lie: "3 of 3" would turn into "3 of 9" as another level of
the tree appeared.

- **Uploading** already knows the list: `DiscoverComponentTree` walks the assembly before the
  first file is sent, and the order is leaves-first because a parent cannot be given a BOM
  relation to a child that does not exist in the PDM yet.
- **Downloading** did not. `DownloadChildrenRecursive` descends level by level and at the start
  has no idea how many files there will be, so `GET /items/{id}/descendants` was added: one
  recursive query returning the item and its whole subtree. Its de-duplication matches the
  macro's own `seen` set, so a part used in several assemblies is counted once and the counter
  reaches its end. The list is ordered parent-first because that is the order the macro actually
  downloads in; sorting it any other way would make entries tick off out of sequence. For
  downloading, order has no bearing on correctness anyway — every file lands on disk before the
  top document is opened.

**The row of the item in progress fills as its file arrives.** The server counts the bytes of the
request itself (`IncomingUpload`, `CountingStream`), so this works with every add-on as it is. It
is the file on its way now, not the item: an item is sent as several files, and how many is not
known in advance. An upload with an `Origin` header comes from a browser and is not counted — it
belongs to no row of the list. A file SolidWorks copies straight to the storage folder never
passes through the server, so its row only shows the spinner, as before.

**Progress reporting must never break a transfer.** All of it goes through a private, silent HTTP
path in each macro rather than through `ApiPostJson`/`api_post_json`, which raise on failure. A
missing connection, a restarted server or an older server without these endpoints has no business
stopping the thing the user actually asked for. On an unknown key the server answers
`matched: false` rather than an error, for the same reason.

The browser polls every 1.5 s with a plain `setInterval`, the pattern already proven by
`use-notifications.ts`. An earlier attempt picked the interval dynamically through a `setTimeout`
that rescheduled itself; it was measurably fragile — one remount broke the chain and it never
resumed — and the saving was not worth it, since a poll is a dictionary lookup and a few dozen
bytes, never touching the database. A finished run stops being served after two minutes, so a
list from an hour ago does not greet whoever opens the app next.

**Laid out as a tree.** For an assembly the list is shown in the order of its structure, each
level indented under its parent, although the files are processed leaves-first — marks go by
key, not by position, so the two orders never have to agree. `ProgressTree.Arrange` does this
once, on the server, for all three CAD programs. Upload macros send the parent–child pairs they
already hold for attaching the BOM (`edges` in `PUT /api/progress`); there is no other source,
since new components do not exist in the PDM yet and the keys are local file paths. Downloads
need no macro change at all: their keys are item ids, so the server reads the relations between
them from `item_relations` itself. A file and a row are not the same thing: `Arrange` returns
the files once each (`Entries`, in order of first appearance — ticking, the "x of y" counter
and the report work on these) and the rows to display (`Rows`), where a part used in several
assemblies, or a whole sub-assembly used twice, stands under every parent. Each row looks up
the status of its file, so sending a file once ticks all its rows. Cycles are guarded by the
ancestor path rather than by "already placed", since a file may appear in many branches but
never under itself, and past 2000 rows only first occurrences are added, so heavily reused
sub-assemblies cannot balloon the list. Without any relations the list stays exactly as sent,
flat; anything unreachable because of a cycle is appended flat rather than dropped.

The panel folds a branch whose own row and every row under it is done or skipped into one line
with a "+N" count, keeping the eye on what is still running; a failure anywhere keeps the
branch open. Rows arrive flattened in tree order, so a branch is simply the following rows with
a deeper indent, and that is all the client needs. A manual click on the arrow overrides the
automatic state for the rest of the run. A single document with no components gets a one-entry
list too — without it the panel never appeared and no report reached the notifications. No icons mark assemblies
or parts: an icon would suggest a kind of item (made, purchased…), which the list does not know.

**Cancelling.** The panel's Cancel button cannot stop anything itself — the macro runs inside a
CAD program on another machine. `POST /api/progress/cancel` only records the request, and each
macro asks `GET /api/progress/cancelled` (a flat `1`/`0`, for the VBA parsers) at the two points
where stopping is safe: every poll while waiting for a form, and before each next file. The
file in flight is always finished, since stopping mid-write would leave it corrupt. The first
"yes" is remembered for the rest of the run so the server is not asked again; any error counts
as "not cancelled". The flag is reset at the start of `main` in the VBA macros, because module
variables can outlive a run there, and a leftover `True` would stop every later run at once.

A cancelled run still ends with `finish`, so the panel closes and the report says "cancelled"
rather than looking like a failure — entries never reached count as `pending`, not `failed`.
Two things had to change for that to be true: the top document used to be marked done
unconditionally after its upload function returned, even when that upload had been abandoned,
and FreeCAD's cancel paths never called `finish` at all, so a cancelled FreeCAD run left the
panel up until it expired. A downloaded assembly is not opened after a cancel, since its links
would point at files that never arrived.

The confirmation lives inside the panel rather than in a dialog: the panel sits above dialogs
at `z-60`, so a dialog on `z-50` would open underneath it, possibly while a macro form is
already on screen. While such a modal form is open the panel is marked `aria-hidden` by the
dialog, though it stays on top and clickable with the mouse — keyboard users cannot reach
Cancel until the form is gone.

### The run reports itself in notifications

When a run ends, the server composes a report and leaves it in the bell
(`cad_transfer_finished`). The macros used to end with a blocking message box — "uploaded as
item #X" — which was right while the person was still sitting in the CAD program. Since focus
is handed back to the browser after every component, that window is now made by a program in
the background, so it opens *behind* the browser and hangs there waiting for a click nobody
can see. The report therefore goes where the person is already looking, and unlike a window
it stays to be found later.

It is composed in `POST /api/progress/finish`, from the run the progress store already holds
— not in the macros. That is the same choice as counting progress on the server: one place for
three CAD programs, so the report reads the same whichever one sent it, and a macro needs no
code for it beyond the `finish` call it already made.

`Finish` returns the run **only on the first call** that ends it. A macro can legitimately call
`finish` twice — once on an error path, once on the normal one — and two identical reports in
the bell would be noise.

The data holds counts and the list: `kind`, `total`, `done`, `skipped`, `failed`, `pending`,
and up to forty entries with their labels. `done` deliberately excludes `skipped`: a skipped
component is one that was already in the PDM and did not need sending, so counting it as sent
would overstate the report. `pending` is separate from `failed` because an interrupted run did
not break anything, it simply never got there. The bell shows eight of those entries, failures
first — with twenty files and one failure, showing the first eight in list order would leave
the only entry that matters out of the frame.

The bell polls every 30 s, which is far too slow for something the person is watching happen,
so the progress panel fires a window event the moment the server reports the run finished and
`use-notifications` refetches on it. The panel also sits above dialogs at `z-60`, so the bell's
own dropdown had to go above that — otherwise the panel covered exactly the notification it
had just announced.

One window is kept on purpose: components already linked to a PDM item whose status is "in
review" or "released". The macro never updates those, so a local change to one of them did not
go up — and the file list cannot say so, because from its point of view nothing happened.

### Login, roles, and project access

Every request to `/api/*` requires being logged in, except the ways in: `/api/auth/login`,
`/api/auth/macro-login`, `/api/auth/browser-login` and the two anonymous steps of the browser
sign-in, `/api/auth/device/start` and `/api/auth/device/token` (`DeviceLoginEndpoints.IsAnonymous`).
A browser session is a random token in an httpOnly cookie (`pdm_session`, 30-day validity); the
`sessions` table keeps only its SHA-256, so reading the table gives no working session. CAD
programs get a **macro token** instead (`macro_tokens`, also stored as a hash, valid for a year),
from the password login or from the browser sign-in, sent in the same cookie; each is listed with
its program under Settings → Users and can be revoked there.
Passwords are stored as PBKDF2 (a custom implementation in
`PasswordHasher.cs`, using only `System.Security.Cryptography` — no extra NuGet
packages).

Two roles (`users.role`): **administrator** (full access, sees all projects) and
**user** (access only to the projects they've been assigned — `project_users`, managed
under Settings → Users; a project they're not assigned to is invisible to them in the
list and has no structure). A regular user can detach items from the structure, but
cannot delete them completely from the database or manage accounts. The system makes
sure at least one administrator always remains (the last one cannot be deleted or
demoted). Language and Appearance settings are available to everyone; Users, File
storage, and Logs only to the administrator.

`system_state.release_admin_only` (Settings → Users, off by default) limits the move to
"released" to administrators. `PATCH /status` enforces it, not just the UI, because the CAD
macros change status too; promoting an assembly's components rides on the same request, so
a refusal for the assembly stops them as well. `GET /api/settings/release-policy` is open to
every logged-in user, so the status buttons can grey "Released" out with an explanation
instead of failing on click; only `PATCH` is admin-only. Items already released are left
alone.

**People stamped into the drawing PDF** (`DrawingStamp.cs`). "Drawn by" is whoever sends
the current revision for review and "approved by" whoever releases it
(`TitleBlockEndpoints.SignaturesAsync`, the same data the macros get) — the person who
finished a drawing and sent it on answers for it. Neither is known when the drawing is
exported, and a released item cannot be uploaded again, so the Upload macros leave DRAWN BY
empty and the server fills both in: when `PATCH /status` moves an item (and any components
promoted with it) to `sprawdzany` or `wydany`, it writes the names and dates it knows into
the item's latest `pdf` attachment at the EasyPDM title block's fields, in osifont embedded in
the assembly (PDFsharp, no system fonts needed). Whatever the fields showed is painted white
first, so a second review or an older macro's value is replaced, not overprinted. Only a PDF
the macros marked as exported from an EasyPDM sheet is touched:
`item_attachments.sheet_layout` (`easypdm-A3` / `-A2` / `-A1`, migration 080), sent as the
`sheetLayout` form field next to `role=pdf` and ignored for any other role or value; the mark
is cleared after the release stamp, so a released file is never stamped again. Every page of
that sheet size is stamped (one title block per sheet); a rotated page or one of another size
is left alone. The stamped file **replaces** the original (no unstamped copy is kept) and
`file_size` / `file_hash` follow it. It runs after the status change is committed and is best
effort: a PDF that cannot be stamped is logged and left as it is, and the change stands. The
PDF is read and written in a process of its own (`StampProcess.cs`, the program started again
with `--stamp-pdf`, at most a minute and 2 GB): the reader recurses with the file's nesting, and
a stack overflow cannot be caught, so a file made for it would end the server. The
CAD file itself is not changed — the FreeCAD add-on's Download still fills the sheet when the
file is opened.

`users.first_name`/`last_name` (migration 066) are kept apart from `display_name` for the
drawing title block. `POST /api/users` requires them; accounts from before 066 and the
default `admin` have NULL until edited, and a blank value is refused rather than clearing
a name.

`system_state.catalogs_admin_only` (Settings → Users, off by default) limits changes to
the catalogs to administrators. A middleware in `Program.cs` refuses every non-GET request
under `/api/materials`, `/api/processes`, `/api/manufacturers` and `/api/clients` from an
ordinary user (`CatalogPolicy`), so a new endpoint under those paths is covered without
anyone remembering a check; `StartsWithSegments` compares whole segments, which keeps
`/api/client-verifications` out. Describing items is untouched — an item stores its
material and processes itself. `GET /api/settings/catalog-policy` is readable by everyone
so the catalog views can hide their edit controls.

CAD macros log in through `POST /api/auth/macro-login` (`macro_tokens`, migration 071): a
random `pdmm_…` token stored only as a SHA-256 hash, valid for a year, listed and
revocable in Settings → Users, and deleted when the user's password changes. The response
has the same shape as `/auth/login` and the token travels in the same `pdm_session`
cookie, so the macros only changed their login URL (with a 404 fallback to `/auth/login`
for older servers); the middleware accepts either a session or a macro token.
`/auth/logout` revokes a macro token too. A browser-bridge ticket issued for a macro token
makes `/auth/browser-login` create a separate browser session, so the macro token never
reaches the browser.

**Device login** (`DeviceLoginEndpoints.cs`) signs a program in without its ever seeing the
password: the program calls `POST /api/auth/device/start` (no login) and gets a secret
256-bit device code and a short user code (`ABCD-EFGH`, no 0/O/1/I), then opens the browser
on `/?deviceLogin=<user code>`. The web app shows which program asks and the code (the dialog
survives the login screen, like the macro tickets), and **Allow** issues an ordinary macro
token for the logged-in person through the same `AuthEndpoints.IssueMacroTokenAsync` as
`macro-login`. The program polls `POST /api/auth/device/token` and receives the token once
(202 while pending, 403 when denied, 410 when expired or already handed out). Requests live
in memory for ten minutes, at most 500 at once since starting one needs no login; only
`start` and `token` are exempt from the auth middleware. Every CAD integration signs in this
way: the FreeCAD add-on, the SolidWorks macros (`LoginInBrowser`, which the
SolidWorks add-in runs), and the SolidCraft companion.

If the `users` table is empty when the API starts, it sets up a default
**`admin` / `admin`** account on its own (see the console on first run) — change this
password right after logging in (`PATCH /api/auth/password`, or from within the web
application).

### Notifications

Notifications (`notifications`/`notification_preferences` tables) are addressed to a
specific user and fired for thirteen event types: an owned item entering review/released/
reverted to in-progress (`status_review`/`status_released`/`status_regressed`), a new
revision (`new_revision`), a client verification result on an item you created
(`client_verification_needs_work`/`client_verification_verified`), the report of a finished
CAD upload or download (`cad_transfer_finished`), being assigned to or removed from a project
(`project_assigned`/`project_unassigned`), an assigned project being deleted
(`project_deleted`), your password being changed by an admin (`password_changed`), low
disk space on the storage (`low_disk_space`, administrators only), an automatic backup made
without some files (`backup_incomplete`, administrators only, once per missing file) or failed (`backup_failed`, administrators
only, once a day), and the one-time
sample-project notice (`sample_project`, fired when a genuinely empty database seeds one
demo project/assembly/two parts on first startup — gated by
`system_state.sample_project_seeded`, so it never re-fires, even after a manual Danger
Zone wipe). Each type can be individually disabled per user (Settings → Notifications);
a notification can be marked read or deleted (`DELETE /api/notifications/{id}`).

### API endpoints

Error messages returned by the server (the plain-text bodies of 400/403/404/409 responses)
and the server logs are in English, whatever the interface language. The web application
shows its own translated text where it recognises a case (e.g. a 409 on a duplicate name)
and the server's message otherwise; the CAD macros show the server's message as it is.

**Outages in the browser.** A request without an answer becomes a `ConnectionError`, and with
every status from 500 up counts as an outage (`isOutage`, `api/client.ts`): it is not known
whether the change was saved. Those messages are translated in the client, unlike the others.
A field saved on leaving it takes its text from `useDraft` (`hooks/use-draft.ts`): a refusal puts
the saved value back, an outage keeps the text. The client then asks for the server until it
answers and sends `RECONNECTED_EVENT`; a view that shows data reads it again with
`useReconnected`. A kept text that can no longer stand in its field, because the field
has another value by now or is locked, is named under it (`DraftNote`). The kept texts belong to
whoever typed them: another user logging in on the same page starts without them (`keepDraftsOf`).
A failed read starts the wait too, but only when nothing else is answered either (the database is
gone, a backup is being restored); after a failure of the file storage alone the view would be
read over and over.

**Properties and `_was`.** `saveProperties` (`lib/save-properties.ts`) sends the saves of one item
one after another and remembers what it saved until the page has read the item again. Without
that, a second quick change would name the value from before the first and be refused as
somebody else's.

| Method | Path | What it does |
|---|---|---|
| POST | `/api/auth/login` \| `/logout` | login / logout — login, like the other ways in (`macro-login`, `browser-login`, `device/start`, `device/token`), needs no session |
| GET/PATCH | `/api/auth/me` \| `/password` | the logged-in user's data / changing YOUR OWN password |
| POST | `/api/auth/browser-bridge-ticket` | mints a one-time, short-lived login-bridge ticket for the caller's own session |
| GET | `/api/auth/browser-login` | exchanges a bridge ticket (not the raw session token) for a browser cookie, for CAD macros (opens the browser already logged in) |
| POST | `/api/auth/macro-login` | CAD macro login — a separate, revocable macro token in the same response shape as `/auth/login` |
| POST | `/api/auth/device/start` \| `/api/auth/device/token` | device login, no session needed: start a request (device code + user code), then poll for the macro token once it is approved |
| GET / POST | `/api/auth/device/{userCode}` \| `/approve` \| `/deny` | the browser side of device login: which program asks, allow (issues it a macro token for the logged-in user), refuse |
| GET/DELETE | `/api/macro-tokens[/{id}]` | logged-in macro tokens — the administrator sees and revokes all, a user only their own |
| GET/POST/PATCH/DELETE | `/api/users[/{id}]` | account management — **administrator only** |
| GET/POST/PATCH/DELETE | `/api/projects[/{id}]` | list/create/edit/delete a project (writes — administrator only; list filtered by access) |
| PATCH | `/api/projects/{id}/closed` | close / reopen a project (its own endpoint so it cannot race a save of the project's form) |
| GET/POST | `/api/projects/{projectId}/attachments` | the project's order documents: quote, order confirmation (several files each) and other |
| GET/POST | `/api/projects/{projectId}/contacts` | people on the client's side of the project with their roles; added from the client's contacts and those of the project's Name 2 (POST: administrator) |
| PATCH/DELETE | `/api/projects/{projectId}/contacts/{id}` | change the role of one entry (a row: a person can be on a project several times with different roles) / take it off (administrator); a change of the project's client or Name 2 drops the people who no longer belong |
| GET | `/api/projects/{projectId}/team` | the company's side of a project: its lead, the people taking part with their roles, and the users who can be picked (with access to the project, or administrators) |
| PUT | `/api/projects/{projectId}/lead-user` | set or clear the project's lead in the company (administrator) |
| POST/PATCH/DELETE | `/api/projects/{projectId}/team[/{id}]` | add a person with a role / change the role of one entry / take it off (administrator); losing access to the project takes a person off its team and its assemblies |
| GET/POST | `/api/items/{itemId}/assignees` | who works on an assembly, from its project's team or lead; `canEdit` only for the project's lead, who assigns them; the person assigned gets an `assembly_assigned` notification (migration 085) |
| PUT/DELETE | `/api/items/{itemId}/assignees/{userId}[/lead]` | make a person the assembly's lead (one at a time) / unassign them |
| GET | `/api/my-work` | "My work": the projects the caller takes part in, their assigned assemblies (all with people on them in a project they lead) and the progress entries, with `canDelete` / `canReport` |
| POST | `/api/items/{itemId}/progress` | add a progress entry (note, percent) — someone assigned to the assembly |
| DELETE | `/api/progress/{id}` | the author's latest entry, within `progress_delete_minutes` and before review |
| PUT | `/api/progress/{id}/review` | the project's lead accepts an entry or adds remarks (comment required); the author gets a `progress_reviewed` notification |
| GET/PATCH | `/api/settings/progress-policy` | minutes an author can still delete their latest entry (PATCH: administrator; migration 086) |
| PUT | `/api/items/{itemId}/milestones/{milestoneId}/skip` | `{ skipped }`: a milestone "not applicable" for this assembly, or back (someone assigned or the project's lead; migration 088) |
| GET/PATCH | `/api/settings/milestones` | the milestones with names per documentation language (the default one's is the name, the others translations) and whether they are on; `GET /api/my-work` names them per project in its main language (PATCH `{ enabled }`: administrator) |
| POST, PUT/DELETE `/{id}`, PUT `/order` | `/api/settings/milestones` | add (last), rename, delete, reorder milestones — **administrator only**. With milestones on, `POST /api/items/{id}/progress` needs a `milestoneId`; `GET /api/my-work` returns per assembly `progress`: each milestone's latest percent, the overall mean over those that apply, the current milestone and `done` (every applicable one at 100 % and accepted), computed in `MyWorkEndpoints.cs` |
| GET; POST, PUT/DELETE/PATCH `/{id}`, PUT `/order` | `/api/projects/{id}/milestones` | the project's list (migration 090): the company's milestones, each of which the project can switch off (`PATCH { disabled }`), then the project's own (POST/PUT `{ name }` in the project's main language, DELETE), all in one order the project drags (`/order` with every milestone of the project, migration 091 — an own one can sit between the company's); any of them can have a due date (`PATCH { dueDate: "YYYY-MM-DD" }`, `""` clears it). The project's assemblies report on this list in My work, and their progress is its mean. Everyone with access reads it (`canEdit` says who may change it); the project's lead or an administrator changes it |
| GET | `/api/items/{id}/progress` | an assembly's milestones (its project's list), `progress` and My work entries with their reviews, newest first, plus `assigned` (anyone on it) — for the item panel, read-only: entries are written, reviewed and deleted only in My work. Everyone with access to the project |
| PATCH | `/api/projects/{id}/milestones-enabled` | `{ enabled }`: milestones on or off in this project (migration 092; the project's lead or an administrator). They apply only when on here and in Settings — off in either, the project's assemblies report one percentage, `GET .../milestones` says `enabled`, `companyEnabled` and `projectEnabled` |
| GET | `/api/projects/{id}/milestone-progress` | per milestone across the project's assemblies: the mean over those it applies to, how many have it done and accepted, and `late` when its due date has passed before all have; and every assembly's `progress` as a tree, a sub-assembly (through the BOM) below the assembly it is used in |
| GET/DELETE | `/api/project-attachments/{id}/download`, `/api/project-attachments/{id}` | download / delete one of them |
| GET | `/api/projects/{projectId}/client-verifications` | the project's client verification overview (needs work / in progress / verified) |
| GET/POST | `/api/projects/{projectId}/items/{itemId}/client-verifications` | an item's verification record in that project / add an entry (result, comment, attachments) |
| GET/DELETE | `/api/client-verification-attachments/{id}/download`, `/api/client-verifications/{id}` | download an entry's attachment / delete an entry — administrator only |
| GET/POST | `/api/items/{itemId}/problems` | problems reported on a Part/Assembly, unresolved first / report one (`multipart/form-data`: `description`, `files`) — any logged-in user, any status (migration 094) |
| PATCH | `/api/problems/{id}` | `{ status, comment }`: `to_fix`, `fixed` (records the item's current revision) or `rejected` (comment required) — the item's holder, its author or an administrator; `withdrawn` — only who reported it. 409 when already closed. Never changes the item's status |
| GET | `/api/problems/open-counts`, `/api/my-work/problems` | unresolved problems per item (list marks, the release warning) / those waiting for the caller |
| GET | `/api/problem-attachments/{id}/download` | a file of a problem report |
| GET/POST/DELETE | `/api/project-users`, `/api/projects/{projectId}/users/{userId}` | managing user-to-project assignments — **administrator only** |
| GET | `/api/items?search=&tag=&tag=&projectId=&treeOf=&itemType=&sort=&limit=` | filtered item list, readable by every signed-in user; `tag` may repeat, and an item must carry all of them. `treeOf` = a project's items and every component below them, `itemType` may repeat (any of them), `sort=number` = the typed number first, then the newest. See "Large databases" |
| GET | `/api/items/{id}` | item details |
| GET | `/api/items/by-number/{itemNumber}` | item details by item number instead of guid — used by the SolidWorks macro to resolve a Drawing (.SLDDRW) to the Part/Assembly it documents |
| POST | `/api/projects/{projectId}/nodes` | creates a Folder/Part/Assembly/File without an upload (optionally with a ticket for a CAD macro) |
| POST | `/api/nodes` | the same without a project — an item reachable only through "Whole database", or a CAD assembly component attached to its parent by `parentId` |
| POST | `/api/projects/{projectId}/items` | **multipart/form-data**: file upload (optional `parentId`) |
| GET | `/api/items/{id}/file` | download the uploaded file |
| POST | `/api/items/{id}/duplicate` | duplicates a Part/Assembly (new number, status, owner) |
| PATCH | `/api/items/{id}/name` \| `/visibility` \| `/status` \| `/project` | rename / change tree visibility / change status / move to another project. An Assembly moving to `sprawdzany`/`wydany` is refused while its DIRECT BOM children are behind; `promoteChildren: true` moves them and the assembly in one transaction |
| GET | `/api/items/{id}/status-precheck?target=` | what blocks that status change: sub-assemblies to handle separately, components that cannot be touched (cancelled / owner-locked / inaccessible project), and components that could be moved along. Read-only — `PATCH /status` enforces the same rule independently |
| POST | `/api/items/{id}/lock` \| `/release` | lock (take ownership) / release an item |
| DELETE | `/api/items/{id}` | complete deletion (recurses through Folders only — an Assembly's components are never deleted with it): into the recycle bin while it is on (`recycleBin: true` in the reply), for good otherwise — **administrator only**; 409 with `assemblies` for a component of one in review or released |
| GET, POST `/{id}/restore`, DELETE `[/{id}]` | `/api/recycle-bin` | the bin's deletions (newest first, with `expiresAt`), restore one, delete one or all for good — **administrator only** |
| PATCH | `/api/settings/recycle-bin` | days in the bin, 0–3650 (0 = off) — **administrator only** |
| GET | `/api/projects/{projectId}/relations` | parent-child relations (structure/BOM) of a given project |
| GET | `/api/items/{id}/children` \| `/descendants` | an item's direct children / the item and its whole subtree, each item once, parent first (what Download fetches; feeds the transfer list up front) |
| POST | `/api/items/cad-versions` | whether a CAD client's local copies of components are the current CAD file: per component `current` / `older` / `unknown` / `none`, by the version stamp written into the file (`contentVersion`) or, without one, its SHA-256 (`fileHash`), with the current file's revision, uploader and date |
| POST/DELETE | `/api/items/{parentId}/children[/{childId}]` | add/detach a child item |
| PATCH | `/api/items/{parentId}/children/{childId}/position` \| `/reorder` | change BOM position (a single position or the whole new order) |
| PATCH | `/api/projects/{projectId}/roots/reorder` | change the order of a project's tree roots |
| GET | `/api/items/{id}/bom` \| `/bom/csv` \| `/bom/aggregated-csv` | nested BOM (JSON) / CSV export (full / aggregated) |
| GET | `/api/items/{id}/bom/cost` | cost of the BOM: `{ totals: [{ currency, priceType, amount }], missing: [{ id, label }] }` |
| GET | `/api/items/same-order-number?number=&manufacturer=&except=` | items that already have this order number (either of the two) from this manufacturer; spaces, hyphens and case do not matter |
| GET/POST | `/api/import/items/template?language=`, `/api/import/items` | the CSV template / the import (form: `file`, `projectId`, `language`, `save=true`; without `save` only the preview) — **administrator only** |
| GET | `/api/items/{id}/used-in` | every assembly, at any depth, that contains this item — inverse of BOM |
| GET | `/api/items/{id}/documentation/extensions`, `/documentation` | file extensions available to download / a ZIP with attachments (item + subtree); files missing from the storage are listed in its `MISSING FILES.txt`, damaged ones in `DAMAGED FILES.txt`, parts and assemblies that are not released in `NOT RELEASED.txt`; `releasedOnly=true` leaves the files of the latter out |
| GET | `/api/items/{id}/documentation/unreleased` | the parts and assemblies of that ZIP that are not released (`id`, `label` with the revision, `status`); the same under `/api/projects/{projectId}` |
| GET | `/api/projects/{projectId}/documentation/extensions`, `/documentation` | the same, for a whole project |
| GET | `/api/tags` | tag list |
| POST/DELETE | `/api/items/{id}/tags[/{tagName}]` | tag management |
| GET | `/api/settings/tags` | every tag with its item count (admin only) |
| DELETE | `/api/settings/tags/{tagName}` | delete a tag from the whole database, released items included (admin only) |
| PATCH/DELETE | `/api/items/{id}/properties[/{key}]` | property management (locked outside the `w_pracy`/in-progress status and while owner-locked — exception: price fields). PATCH takes `_was` beside the values, what the sender's page showed: when one of them is different by now, nothing is saved and the answer is 409 (`error: "changedMeanwhile"`, `key`, `by`). The CAD add-ons do not send it |
| GET | `/api/items/{id}/revisions` | revision comment history (only revisions with a comment) |
| GET | `/api/items/{id}/title-block` | data for a drawing title block, in the home project's main language: field labels, name (+ translations if the project is multilingual), drawing number, revision, material, drawn by / approved by with dates (current revision only), processes, revision table (B, C, …), company name and logo |
| GET | `/api/items/{id}/history` | full history: creation, status changes, revisions, attachment added/removed, owner lock/release (when/who/description), chronologically; `userId` beside the name tells apart two people who share one |
| GET | `/api/{projects,clients,manufacturers,processes,materials}/{id}/history` | who changed what in it, newest first, at most 500 entries: `change` (created/deleted/changed/added/removed), `part` (empty = the entry itself, else contact, name2, file, milestone, …), `label`, `field`, `oldValue`, `newValue`, `userName`, `at`; a project's needs access to the project |
| GET | `/api/{manufacturers,processes,materials}/history` | the same for the whole catalog, deleted entries included |
| GET/POST/PATCH/DELETE | `/api/materials[/{id}]` | material catalog (name + group/subgroup) |
| GET/POST/PATCH/DELETE | `/api/processes[/{id}]` | process catalog (name, description, `forParts`/`forAssemblies`) |
| PUT | `/api/processes/{id}/texts` | a process's name and description in every language at once |
| GET/POST/PATCH/DELETE | `/api/project-languages[/{id}]` | documentation languages — read by everyone, written by the administrator |
| PUT | `/api/project-languages/{id}/default` | sets the default documentation language — administrator only |
| PATCH | `/api/projects/{id}/languages` | a project's main language, multilingual flag and languages — administrator only |
| GET | `/api/item-names?languageId=&itemType=&search=` | existing part/assembly names in a language, with their translations |
| GET/PUT | `/api/document-labels/{languageId}` | labels in documents (CSV headers) for one language — read by everyone, written by the administrator; an empty text restores the built-in |
| GET/PATCH | `/api/settings/company` | company name and whether a logo exists — read by everyone, changed by the administrator |
| GET/PUT/DELETE | `/api/settings/company/logo` | the logo itself (PNG/JPEG, up to 2 MB, type checked by content; stored in the database) — writes administrator only |
| GET/POST/PATCH/DELETE | `/api/manufacturers[/{id}]`, `/api/manufacturers/{id}/contacts[/{contactId}]`, `/api/manufacturers/{id}/product-types[/{typeId}][/subtypes[/{subtypeId}]]` | manufacturer catalog + contact people + series/types and their subtypes |
| GET/POST/PATCH/DELETE | `/api/clients[/{id}]`, `/api/clients/{id}/contacts[/{contactId}]`, `/api/clients/{id}/name2[/{name2Id}]` | client catalog + contact people + their Name 2 list |
| GET/POST/PATCH/DELETE | `/api/clients/{id}/nodes[/{nodeId}]`, `/nodes/folder`, `/nodes/file`, `/nodes/{nodeId}/file`, `/nodes/search` | a client's own document tree (folders/files — upload/download/rename/delete/search) |
| GET/POST/DELETE | `/api/items/{itemId}/attachments[/{id}]`, `/register`, `/api/attachments/{id}/file` | attachments (upload/register an existing file/list/download/delete) |
| GET/POST/DELETE | `/api/saved-filters[/{id}]` | saved filter sets for the "Whole database" view (private per user) |
| GET/POST/DELETE | `/api/notifications[/{id}]`, `/{id}/read`, `/read-all` | notification list / mark read (one or all) / delete — for the logged-in user |
| GET/PATCH | `/api/notification-preferences` | per-type notification opt-out for the logged-in user |
| GET/POST | `/api/create-tickets/{ticket}`, `/attach-existing` | CAD macro ↔ browser correlation (see the FreeCAD add-on's `docs/DEVELOPMENT.md`). The answer names the item and its `itemType`. A page opened with `itemType=drawing` asks one thing: attach the file to an item, or add a new drawing item; the add-on tells the two apart by the `itemType` of the answer. `itemType=assembly,drawing` opens the usual form with Drawing offered as well, for a file that could be either `suggestedItemNumber` picks that item beforehand. A download page opened with `drawingExt=slddrw` also offers the drawing of the picked part or assembly when it has one in that format; the answer then has `drawingFile: true`, or names the drawing item. |
| GET/POST | `/api/drawing-tickets/{ticket}`, `/resolve` | SolidWorks macro ↔ browser correlation for "which item does this Drawing belong to" when its views reference more than one already-linked item |
| PUT/GET/DELETE | `/api/cad-requests` | a CAD program leaves a form request for the open browser tab instead of opening a new one / the tab polls for it / handled or abandoned |
| POST/GET | `/api/cad-requests/take` \| `/taken` | the tab claims a request (`{ ticket, tab }`: the first tab gets it and may ask again) / the CAD program asks whether it was claimed (flat `1`/`0`) |
| PUT/PATCH/GET/DELETE | `/api/progress` | the transfer list: a CAD program declares its files / marks them off / the browser polls / the person closes the list |
| POST/GET | `/api/progress/finish` \| `/cancel` \| `/cancelled` | the run ended (leaves the report in notifications) / the person asks to stop / the CAD program asks whether to stop (flat `1`/`0`) |
| GET | `/api/config` | file storage location (used by the SolidWorks macros); empty while earlier file versions are kept. `drawingItems: true` tells an add-on that drawings can be items of their own |
| POST | `/api/items/{id}/candidates`, `/api/candidates/{id}/files`, `/api/candidates/{id}/submit` | send a candidate: start it / one file, as an ordinary upload (`role` required) / finish it with `{ bom, mass, material, comment, baseVersion, baseHash }` |
| GET | `/api/items/{id}/candidates`, `/api/candidate-files/{id}/file`, `/api/my-work/candidates` | an item's candidates and whether I may pick / a file of one / items waiting for my decision |
| POST/DELETE | `/api/candidates/{id}/accept`, `/api/candidates/{id}` | make a candidate the item's file (`{ removeMissing }`: also drop BOM lines it does not have; the project's lead, or an administrator without one) / withdraw or decline it |
| GET | `/api/items/{id}/drawing-links` | of a drawing the items it shows, of a part or an assembly its drawings, with `toCheck` |
| POST/DELETE | `/api/items/{id}/shown-items`, `/api/items/{id}/shown-items/{itemId}` | link a drawing to a part or an assembly (`{ itemId }`) / remove the link (drawing in progress) |
| POST | `/api/items/{id}/shown-items/{itemId}/checked` | the drawing still fits the item's revision (`{ revision }`, the one looked at) |
| GET | `/api/items/{id}/file-versions`, `/api/file-versions/{id}/file` | earlier versions of CAD files, drawings and ordinary attachments (`role` null): list / download |
| POST/DELETE | `/api/file-versions/{id}/restore`, `/api/file-versions/{id}` | make a version the current file again (item in progress, same revision) / delete it (administrator) |
| GET/PATCH/DELETE | `/api/settings/file-versions` | whether versions are kept and how many per file (`{ enabled, limit }`, 0 = all), with their count and size / delete all of them — administrator |
| GET | `/api/items/by-label/{label}` | an item by its number as shown (`C0005`, `E001F`) |
| PATCH | `/api/items/{id}/name-texts` | changes single translations of the name: `{ forName, changes: [{ languageId, name, was }] }`, an empty `name` removes one. When a translation is no longer `was`, or the item no longer `forName`, nothing is saved and 409 returns `{ name, conflicts: [{ languageId, name }] }` as they are now |
| GET/POST | `/api/items/{id}/name-texts/others` | the other items of the same project and kind with exactly this item's name that lack some of its name translations (`{ count }`), and POST gives them the missing ones (`{ updated }`) — their own translations stay, only items in progress and not locked by another owner, a history entry on each. The name translations dialog offers it after saving |
| GET/PATCH | `/api/settings/bom` | the optional BOM columns and whether each is shown (`PATCH { hidden: [...] }`: administrator; migration 093 keeps the list of hidden ones, so a column added later shows up). Position, name, revision and quantity are always there; the item panel's BOM and both CSV exports follow it. `status` is a column of the CSV files only |
| GET/POST | `/api/settings/storage`, `/storage/move`, `/backup`, `/restore` | storage location/stats, moving it, backup (pg_dump + files in a ZIP), restore from backup — **administrator only** |
| POST | `/api/settings/storage/clear-database` | Settings → File storage → Danger zone: clears the chosen categories (projects and items, materials, processes, manufacturers, clients, company); accounts and server settings stay — **administrator only** |
| GET/PUT | `/api/settings/upload-rules` | per-extension upload size limits — **administrator only** |
| GET/PATCH | `/api/settings/backup-schedule` | automatic backup schedule (enable/disable, frequency, day, time, number of kept copies) — **administrator only** |
| GET/PATCH | `/api/settings/item-number-prefixes[/{rodzaj}]` | item number letter prefixes per kind (the 4 Part kinds plus `Zlozenie` = manufactured assembly and `Rysunek` = drawing; purchased/client assemblies reuse the Part kind's prefix) — **administrator only** |
| GET/PATCH | `/api/settings/item-number-format` | number format for items created from now on: `digits` (minimum width to zero-pad to, 0 = no padding) and `withName` (whether the item's name is appended in brackets), `hex` and `revisionInFileName`. All optional on PATCH and saved independently, since they are two separate sections in the UI; frozen onto each item as it is created — **administrator only** |
| GET/PATCH | `/api/settings/release-policy` | whether only administrators can set "released" (`adminOnly`); read by everyone, changed by the administrator |
| GET/PATCH | `/api/settings/catalog-policy` | whether only administrators can change the catalogs (`adminOnly`); read by everyone, changed by the administrator |
| GET/POST | `/api/settings/item-number-sequence`, `/reset` | preview/rewind the item number sequence — **administrator only** |
| GET | `/api/settings/logs`, `/logs/{date}`, `/logs/{date}/download` | list of days with a saved log, the last N lines of a given day, download of the full file — **administrator only** |

## How to run

The backend reads the real access data (database password, storage path) from
`EasyPDM.Api/appsettings.Local.json` — **this file is NOT in the repository**
(gitignored, because it contains the password), so on a fresh clone you need to create
it from the template:

```bash
cp EasyPDM.Api/appsettings.Local.json.example EasyPDM.Api/appsettings.Local.json
# ...and fill in the real ConnectionString/StorageRoot for this machine.
```

The program **applies new database migrations on its own on every startup** (built
into the executable as embedded resources, tracked in the `schema_migrations` table —
see `MigrationRunner.cs`) — so on an already existing, known database, simply running it
is enough, no need to manually chase down `db/migrations/`. The only case where you need
to do something manually is a completely **fresh, empty** PostgreSQL — then first:

```bash
# If the role/database doesn't exist yet (fresh PostgreSQL):
sudo -u postgres psql -c "CREATE ROLE pdm_user LOGIN PASSWORD 'your-password';"
sudo -u postgres createdb -O pdm_user pdm

# ...and the base schema (from this point the program catches up on the rest itself):
psql -h localhost -U pdm_user -d pdm -f db/schema.sql

# Backend (also serves the built frontend from wwwroot/)
cd EasyPDM.Api
dotnet restore && dotnet build && dotnet run
```

Frontend — for UI work with live preview (proxying `/api` → `http://localhost:5000`):

```bash
cd EasyPDM.Web
npm install
npm run dev      # http://localhost:5173
```

For deployment: `npm run build` in `EasyPDM.Web/` overwrites `EasyPDM.Api/wwwroot/` —
`dotnet run` serves the result at `http://localhost:5000` with no extra configuration.

### Allowed file types (optional)

By default the server accepts every file type and size. Settings → File storage → **Allowed
file types** (administrators) turns limits on for every endpoint that stores a file — items,
item and project attachments, client files and client-check evidence:

- Once the list holds at least one extension, only those types are accepted; any other type,
  and a file with no extension, is refused with 415.
- Each extension has its own size limit in MB (empty = no limit); a larger file is refused
  with 413. A request body over the largest limit on the list (plus 16 MB for the form around
  it) is refused before it is read, so an oversized upload is never written to a temporary
  file first. If any type has no limit, the request body has none either.
- "Add the types the CAD macros use" adds the extensions the macros send (model and drawing
  files, STEP, PDF, the preview image), so a list cannot cut the macros off by accident.

The rules live in the `upload_rules` table (migration 079), behind `GET`/`PUT
/api/settings/upload-rules`. The backup restore is exempt: it is admin-only and holds the
whole file store.

### Docker (recommended for server deployment)

**Simplest**: `./install-easypdm-docker.sh` — creates `.env` (generates a random
database password if you don't supply your own), picks a FREE host port on its own
(tries from 5000 upward — useful on a server where other services may already be
holding onto ports, which in practice is a common case), builds and starts the
containers. Its messages follow the system language (Polish, German, otherwise English; `LC_ALL`, then
`LC_MESSAGES`, then `LANG`, with `LANGUAGE` taking precedence unless the locale is `C`), and
`EASYPDM_LANG=en|pl|de` overrides all of it. Run the same script again after `git pull` to update — it detects an
existing `.env` and doesn't overwrite anything in it.

Or manually:

```bash
cp .env.example .env      # set a real PDM_DB_PASSWORD
docker compose up -d --build
```

Starts two containers: `postgres` (the `postgres:18` image, data on the `pgdata`
volume, the `db/schema.sql` schema created automatically on an empty volume) and `api`
(built from the `Dockerfile` at the repo root — builds the frontend, publishes the
backend, additionally installs `postgresql-client-18` for the backup/restore feature in
Settings). File storage, automatic backups, and logs are kept on the `pdm-data` volume
(`/data` in the container) — they survive an image rebuild during an update. After
starting: `http://localhost:5000`. If port 5000 is already taken on this machine, set
`PDM_HOST_PORT=other_port` in `.env` (NOT via `docker-compose.override.yml` — Compose
CONCATENATES list values like `ports` between files instead of replacing them, so an
override with a different port would still try to bind both at once and fail on the one
already taken). A container runs on UTC unless `PDM_TIMEZONE` in `.env` names a zone
(`PDM_TIMEZONE=Europe/Warsaw`); the hour of the automatic backup, a milestone's deadline and
the date stamped on a drawing follow it. The install script writes the host's zone there when
none is set.

**Behind a reverse proxy** (HTTPS): `TrustedProxies` in the settings, `PDM_TRUSTED_PROXIES` in
`.env`, names the proxy's address or network (`172.16.0.0/12`). Its `X-Forwarded-Proto` marks the
session cookie as Secure, and its `X-Forwarded-For` gives the address shown when a CAD program
asks to sign in. A proxy on the same computer is trusted without it. From any other address the
headers are ignored, since anybody can send them.

**Update**: `git pull && docker compose up -d --build` — the new `api` image gets the
new code, the container is recreated, and migrations apply automatically on startup, as
above — nothing else needs to be done manually. The `docker-entrypoint-initdb.d` step
with `schema.sql` only runs on the FIRST, completely empty start of the `pgdata` volume
(fresh install); on an update it's not touched at all, since the volume already exists.

#### Deployment WITHOUT cloning the repo (image only)

Two workflows publish ready-made images to the GitHub Container Registry —
`ghcr.io/pawelcel/easypdm-api` and `ghcr.io/pawelcel/easypdm-postgres` (the latter is a
plain `postgres:18` with `db/schema.sql` baked in — without it a fresh database would
stay empty, since `MigrationRunner.cs` deliberately does not create the base schema
itself):

- `publish-docker-image.yml` — on every push to `main` touching server code, tags both
  images `:edge` (+ the commit SHA). This is for checking the latest state of `main`
  before cutting a release (`docker pull ghcr.io/pawelcel/easypdm-api:edge`) — it never
  touches `:latest`. To actually run the `:edge` images with `docker-compose.yml`
  (which otherwise pulls `:latest`), layer `docker-compose.edge.yml` on top:
  `docker compose -f docker-compose.yml -f docker-compose.edge.yml pull && docker
  compose -f docker-compose.yml -f docker-compose.edge.yml up -d`.
- `publish-docker-release.yml` — only on pushing a version tag (`v0.1.2`, matching
  `EasyPDM.Web/src/version.ts` and `packaging/windows/EasyPDM.iss`'s `MyAppVersion`),
  tags both images `:latest` AND `:v0.1.2`. This is the ONLY workflow that moves
  `:latest` — so `docker-compose.yml` (which pulls `:latest`) always gets a deliberately
  released version, never an arbitrary commit on `main`. To cut a release:
  ```bash
  git tag v0.1.2
  git push origin v0.1.2
  ```

So deployment alone does NOT require cloning the whole repo (with all the CAD
macros/installers/tests the server doesn't need at all). Just two files are enough:

```bash
mkdir easypdm-deploy && cd easypdm-deploy
curl -O https://raw.githubusercontent.com/pawelcel/EasyPDM/main/docker-compose.yml
curl -O https://raw.githubusercontent.com/pawelcel/EasyPDM/main/.env.example
cp .env.example .env      # set a real PDM_DB_PASSWORD
docker compose pull
docker compose up -d
```

> The repository and both images are public, so neither `curl` nor `docker compose pull` needs
> a login. (A newly published GHCR package starts out private whatever the repository's
> visibility; both were switched to public once, under the repository's **Packages** →
> package → **Package settings** → **Change visibility**. A new package would need the same.)

**Update** this way: `docker compose pull && docker compose up -d` — no `git pull`
(there's nothing to pull, you don't have the repo here), it simply fetches whatever
`:latest` currently points to — i.e. the newest tagged release, not necessarily the
newest commit on `main`.

### Linux — native installation as a systemd service (no Docker)

```bash
sudo ./install-easypdm-linux.sh
```

One script: installs PostgreSQL if it isn't there yet (recognizes `pacman`/`apt`/`dnf`
— on Arch/CachyOS it additionally initializes the cluster itself, since that package,
unlike Debian's/Fedora's, doesn't do it automatically), creates its own `easypdm`
role and database (random password unless `sudo PDM_DB_PASSWORD=...` gives one; an update
keeps the database, role and password the installation already uses, read from
`/etc/easypdm/easypdm.env`; `PDM_DB_NAME`/`PDM_DB_USER` point it elsewhere — up to 0.6 the
names were `pdm`/`pdm_user`, the same as a development setup's, so on a developer's machine
the installer took that database over and reset its role's password), builds the frontend and
publishes the backend as a **self-contained single executable file**
(`dotnet publish -r linux-x64 --self-contained -p:PublishSingleFile=true` — the finished
service no longer requires .NET to be installed, only at build time), creates a
dedicated, unprivileged system account `easypdm`, and installs a systemd service
(`easypdm.service`, autostart, `ProtectSystem=strict` + `ReadWritePaths` limited to
`/var/lib/easypdm` — the service cannot write anywhere else in the system). After
installation: the address the installer prints (usually `http://localhost:5000`), status via `systemctl status easypdm`, live logs
via `journalctl -u easypdm -f` (independent of the application's own log under Settings
→ Logs). Uninstalling: `sudo ./uninstall-easypdm-linux.sh` asks up front whether to remove the
database, role and everything in `/var/lib/easypdm` too — default no, with an extra warning
when the database is not called `easypdm`, since then it may serve something else. Without
a terminal it keeps them; `sudo PDM_REMOVE_DATA=yes|no` decides without asking. PostgreSQL
itself is never removed.

The schema and the migrations grant privileges `TO CURRENT_USER` rather than to a named role,
which is what lets the native install have a role of its own: every deployment runs them as
the application's role. A backup keeps its privileges under the role name of the installation
it came from, so restoring it into an installation whose role has a different name (Docker's
`pdm_user` into an `easypdm` installation, or the other way) is not supported yet.

**Port, language, PostgreSQL authentication.** A fresh install listens on the first free port
from 5000 (normally 5000 itself); an update keeps the port the service already uses, so
bookmarks, CAD macros and other computers keep working; `sudo PDM_PORT=8080
./install-easypdm-linux.sh` sets one explicitly, on an update too. Success is announced only
once EasyPDM itself answers on that port — the page title is checked, so another program
holding the port does not count. Until 0.7 the port was fixed at 5000 and the script reported
the service as running even when it had died on a port someone else held. Messages follow the
system language (Polish, German, otherwise English, by the same rules as the Docker
installer) and `sudo EASYPDM_LANG=en ./install-easypdm-linux.sh` forces one — the variable
goes after `sudo`, which keeps `LANG`, `LANGUAGE` and `LC_*` but drops others. On Arch/CachyOS
the cluster the installer creates uses `peer` for local connections and `scram-sha-256` over
TCP; a bare `initdb` sets `trust`, under which any local user could connect as any role,
`postgres` included. Clusters created before 0.7 are left as they are — check
`/var/lib/postgres/data/pg_hba.conf`.

**Update**: `git pull`, then `sudo ./install-easypdm-linux.sh` again — it detects the
existing database/account (skips creating them), rebuilds and replaces only the
application, and explicitly **restarts the service** (`systemctl restart`, not just
`enable --now`, which would do nothing on an already-running service). The program
applies new database migrations on its own automatically on startup — nothing extra
needs to be done manually.

> From a checkout the script builds from this repository's sources (like `run.sh`, only as a
> persistent service instead of a foreground process); the ready-made package below skips the
> build. Both paths run end to end in CI on a clean Ubuntu runner — install, check that the
> service answers, update, uninstall (`test-linux-installer.yml` for the checkout,
> `build-linux-package.yml` for the package).

#### Ready-made package (no local .NET SDK/Node.js needed)

`.github/workflows/build-linux-package.yml` builds the frontend + self-contained backend
on a GitHub Ubuntu runner and packages them together with
`install-easypdm-linux.sh`/`uninstall-easypdm-linux.sh`/`db/schema.sql` into one
downloadable `EasyPDM-Linux-x64_v<version>.tar.gz` artifact (the version number comes
from `MyAppVersion` in `packaging/windows/EasyPDM.iss`, the one place in the repo that
tracks it) — rebuilt automatically on every push touching the backend/frontend/installer
scripts, same trigger pattern as `build-windows-installer.yml` below. The target machine
then needs only `sudo`, no `.NET SDK` or `Node.js` at all:

```bash
mkdir easypdm
tar xzf EasyPDM-Linux-x64_v<version>.tar.gz -C easypdm   # the archive has no top-level folder
cd easypdm
sudo ./install-easypdm-linux.sh
```

`install-easypdm-linux.sh` detects the already-built `publish/` folder shipped inside
the archive (`PACKAGE_MODE=1`) and skips the build step entirely — everything else
(PostgreSQL setup, systemd service, updates by re-running the script from a newer
package) works exactly as described above for the git-checkout path. The workflow also
runs this exact install → verify → uninstall sequence for real on a clean Ubuntu runner
(mirroring `test-linux-installer.yml`, which only covers the build-from-checkout path),
so the packaged path is end-to-end tested too, not just the scripted one.

Download the artifact via `gh run download <id> -n EasyPDM-Linux-x64_v<version>` or from
the workflow run's page in the Actions tab — same as `EasyPDM_Windows_v<version>.exe`
below, this only happens automatically when run manually; pushing a version tag instead
attaches it to a draft GitHub Release automatically (see the note under "Windows —
installer").

### Windows — installer (`.exe`, Inno Setup)

**Simplest: `.github/workflows/build-windows-installer.yml`** builds a ready
`EasyPDM_Windows_v<version>.exe` (version from `MyAppVersion`/`OutputBaseFilename` in
`packaging/windows/EasyPDM.iss`) automatically on a GitHub Windows runner (which has the
Inno Setup Compiler preinstalled) on every push touching the backend/frontend/installer —
no need to have Windows or Inno Setup locally. Run it manually via `gh workflow run
build-windows-installer.yml`, wait (`gh run watch`), download the artifact (`gh run
download <id> -n EasyPDM_Windows_v<version>`).

> Run manually (`workflow_dispatch`, e.g. after a plain push to `main`), this workflow
> only uploads `EasyPDM_Windows_v<version>.exe` as a GitHub Actions run artifact
> (`actions/upload-artifact`) — it does **not** touch the repository's Releases page.
> Pushing a version tag (`vX.Y.Z`) is different: `create-release-draft.yml` calls this
> workflow (and `build-linux-package.yml`) and attaches both artifacts to a **draft**
> GitHub Release automatically — see the workflow list above. Publishing that draft
> (reviewing it, then clicking "Publish release") is still a manual, deliberate step.

Alternatively, to build locally on a Windows machine (.NET 10 SDK + Node.js +
[Inno Setup Compiler](https://jrsoftware.org/isinfo.php)):

```powershell
powershell -ExecutionPolicy Bypass -File packaging\windows\build.ps1
iscc packaging\windows\EasyPDM.iss
```

Produces `packaging\windows\Output\EasyPDM_Windows_v<version>.exe`. The installer: checks whether
PostgreSQL is already installed (if not — points to the download page and stops,
deliberately does NOT try to silently install a several-hundred-megabyte PostgreSQL
installer in the background), asks for the `postgres` superuser password (once, to
create its own `easypdm` role and database — the password itself is never
stored anywhere; up to 0.6 the names were `pdm`/`pdm_user`, the same as a development
setup's, so on a developer's machine the installer adopted that database and reset its
role's password), sets up the schema, writes `appsettings.Production.json` with the
rest of the settings (storage/backups/logs in `%ProgramData%\EasyPDM`), registers
`EasyPDM.Api.exe` as a **Windows service** (autostart, runs in the background with no
console window), and creates a shortcut that opens `http://localhost:5000`.
Uninstalling stops and removes the service (the standard Inno Setup uninstaller) but
deliberately keeps the database and `%ProgramData%\EasyPDM`: unlike on Linux, removing the
database would need the `postgres` superuser password. At the end it says what was kept and
how to remove it by hand (`DROP DATABASE` and `DROP ROLE` with the installation's own names).

**Update**: build a new `EasyPDM_Windows_v<version>.exe` (as above) and run it again. The
existing installation is detected via the fixed `AppId` (its Uninstall key in the registry),
so Inno replaces it IN PLACE rather than installing alongside it. An update **does not ask
for the `postgres` superuser password** — the installer reads the database, the role and its password
out of the previous installation's `appsettings.Production.json` and leaves the role and the
database alone entirely, so the role's password STAYS as it was (nothing else connecting to
that database — backup scripts, pgAdmin — breaks). `PrepareToInstall` stops the service
BEFORE replacing the files (otherwise Windows would block overwriting a running `.exe`) and
starts it back up instead of registering it again. The program applies new database
migrations itself on startup, and settings changed inside the application (e.g. the file
storage location) survive the update — they live in `appsettings.Local.json`, while the
installer only writes `Production.json`.

Installing an **older** version over a newer one is refused with a message: database
migrations only ever move forward, so an older build could not read the already-migrated
schema.

> The `.iss` script actually compiles (verified with a real Inno Setup Compiler in CI,
> not just by code review) — 5 real bugs specific to Inno Setup's Pascal Script dialect
> were caught and fixed along the way (among others: no local `const` sections in
> functions, `LoadStringFromFile` requiring `AnsiString`, no `Randomize`/`RandSeed`/
> `GetTickCount` — there is no documented way to manually seed the built-in `Random`, so
> it's used as-is). `build-windows-installer.yml` also installs the result on a Windows runner
> with PostgreSQL, twice (a fresh install and a simulated update), and checks that the service
> starts and the server answers.

First login: **`admin` / `admin`** (the account is created automatically if the `users`
table is empty — see "Login, roles, and project access" above). Change this password
right after logging in.

## Known limitations

1. **Uploads are not limited by default** — any file type and size goes through until an
   administrator sets up "Allowed file types" (see above).
2. **File storage (`storage/`) is a plain folder on the server's disk.** Backup/restore
   from Settings packs a `pg_dump` of the database together with the file storage into
   one ZIP; it can be downloaded manually, or you can enable an automatic backup
   (Settings -> File storage -> Automatic backup) with a choice of frequency
   (daily/weekly/monthly) plus day and time — checked every minute by the
   `ScheduledBackupService` in the background, saved to a separate `backups/` directory
   (independent of `storage/`, so a backup doesn't pack itself), with a configurable
   number of kept recent copies (14 by default — older ones are automatically deleted).
   A backup missed because the server was off is made as soon as it is on again, also on
   another day (`ScheduledBackupService.IsDue`), and a failed one is tried again every 15
   minutes until it succeeds.
   Backups dated in the future, made while the clock was ahead, never push out the one just made.
   Restoring runs `pg_restore` as the connection string's role with `--no-owner
   --no-privileges` (a backup from another deployment has another owner and other GRANTs),
   then applies pending migrations at once, so a backup from an older version is usable
   without a restart. File paths in the database are absolute, so the backup ZIP carries
   `storage-root.txt` and the restore rewrites every path column listed in
   `StoragePaths.FileTables` onto this server's storage; for older backups without that
   file each path is found by its tail inside the restored storage. Moving the storage
   uses the same table list. The backup's files are first copied to `.incoming/restore-<id>/` in
   the storage (`RestoredFiles`; those already in place with the same content are skipped), so a
   full disk is found out before the database is touched. The present database is put aside whole,
   in the schema `easypdm_before_restore`, and the dump goes into an empty `public`
   (`DatabaseRestore`). `pg_restore --clean` would not do: it drops only what the dump knows, and
   a table added since the backup holds on to the ones it wants to drop, so no backup from before
   a migration that adds one could be restored. After an error the database is put back as it was, and at
   the next start if the program was stopped; only with "Restore despite database errors" is
   what could be restored kept. Requests get a 503 meanwhile. Only `public` is restored: a
   firm's own schemas are left alone. `EasyPDM.Api.Tests/OldReleases/` holds backups made by
   old releases, and the tests both restore them and update from them. Then the files are renamed into place. A restore cut
   short in between is finished at the next start or within an hour: `restore.json` holds the
   number (oid) of the `users` table from before, which a restored database no longer has. If it
   is unchanged, the copied files are deleted. The backup's files go over the ones in the storage; what
   neither the backup nor the restored database knows is deleted. A file the database names
   but the backup lacks (out of reach when it was made) stays if it is in the storage
   (`filesKept`) and is counted if it is not (`filesMissing`). The dump and the list of files it
   names come from one exported snapshot, and files are deleted only through
   `StoredFiles.Delete`, which waits while a backup is being made: so a file replaced meanwhile
   is still there to be copied. Code that deletes from the storage must go through it. A backup made without such
   files lists them in `missing-files.txt` and says so in the server log.
   What a file should be is in its row (`RecordedFile`: SHA-256 and size, for project, problem and
   verification files only the size). The backup hashes what it packs and lists the files that
   differ in `damaged-files.txt`. A restore leaves a file in place that matches the restored
   database when the backup's copy does not (`filesKeptIntact`), and at the end checks every file
   (`filesDamaged`). A plain attachment uploaded again is answered with the existing entry only if
   its file is intact; otherwise the upload mends that file. Files are handed out only through
   `StoredFiles.SendAsync`, which answers 409 for a damaged one and 404 for a missing one. The
   hash it computes is kept for ten minutes while the file's size and time stay the same, so that
   the parts of a resumed download do not each read a large file through; the documentation ZIP
   reads every file anew. A backup leaves out files saved after its database dump was taken. In the pages
   `DownloadCheck` asks for the first byte of a stored file before a download starts and shows
   the reason of a refusal. Code that rewrites a stored file must therefore update its hash and
   size in the same transaction, as `DrawingStamp` does.
   The storage may be a network share, and the folder under an unmounted share usually takes
   files. `StorageSettings` therefore puts a mark (`.easypdm-storage`) in the storage and
   remembers the marked folder in `system_state.storage_path`; without the mark every upload,
   download of a missing file, backup, restore and move with files answers 503
   (`StorageUnavailableException`, turned into the answer in `Program.cs`). A folder never marked
   is marked at the first look, unless the database names files in it and none of them is there.
   After replacing a lost storage with an empty disk under the same path, an administrator puts an
   empty `.easypdm-storage` in it. Uploads go through `IncomingFile`: written to `.incoming/` in
   the storage, moved to their place when whole, right before the row is saved. `StoredFiles`
   clears `.incoming/` of what is over a day old and deletes what could not be deleted earlier
   (kept in memory, so a restart forgets it); backups, statistics and clearing skip both names.
   A database out of reach is a 503 as well (`DatabaseUnavailable`). Code that undoes a failed
   save uses `StoredFiles.Undo`: when the connection broke, the row may have been committed, so
   the file waits until the database can be asked.
   Stored files are sent with `StoredFiles.SendAsync`, which supports `Range`.
   One CAD file per revision comes from the file names the macros give
   (`record name.REVISION.ext`, in every CAD integration, uploaded over HTTP or, by the
   SolidWorks macros, registered in `storage/components/`): the same name replaces that revision's file and a new
   name stands beside it. A file attached by hand to a CAD slot under the same name
   replaces the earlier one, whatever revision that one belonged to.
3. **What the history covers.** Creating an item, status changes, revision comments,
   attachments, owner lock/release and changes of name, properties and tags
   (`item_change_history`, migration 077) all record who did it, visible in the "History".
   So do changes of the structure (`StructureHistory.cs`, migration 103): lines added to an
   assembly's BOM, taken out or given another quantity are in the history of the assembly,
   and moves between folders and projects in that of the part or assembly moved. It is a log,
   the BOM has no versions. The order of a BOM (L.p.) is not recorded.
   Projects, clients, manufacturers, processes and materials have a history of their own
   (`CatalogHistory.cs`, migration 104, one table `catalog_history` without a foreign key to the
   entry, so the entry about a deletion survives it). A write endpoint opens it before the change
   and calls `SaveAsync` after it; the difference of the whole entry before and after is written in
   the same transaction, so **a new write endpoint for any of these has to do the same, and
   without `SaveAsync` its change is rolled back**. A contact's phone, e-mail, address and
   position are kept with their old and new values, also after the contact is deleted. Not recorded: the order of
   milestones, and what a change elsewhere does to an entry (a deleted client disappearing from
   its projects, the company's languages and milestones in Settings, a deleted user account).
   Clearing a category in Settings clears its history. A property or name
   change is recorded only when the value really changes (compared as `jsonb`, so `1.50`
   equals `1.5`), so the mass and material a CAD macro sends on every save add nothing.
   What came first is never read from the clock where it decides something: `seq` (migration
   100) orders status changes and client answers, because a clock put back would otherwise let
   an earlier revision's signatures or answer count as the latest. Waits and caches use
   `Environment.TickCount64`, and dates in file names the invariant culture (a server set to
   a Persian locale would date them 1405).
   The time of an entry is `change_time()` (migration 099): when the transaction made its first
   entry, so after it got hold of the item. `now()` is when it began, which put changes made at
   once in the wrong order. Entries of one transaction share the time, and the history graph
   relies on it.
4. **In Docker, the file storage must stay on a mounted volume.** A place chosen under
   Settings -> File storage is remembered in `/data/settings.json` (`SettingsFile`, set in the
   `Dockerfile`), so it survives an update. A folder on none of the container's volumes does
   not, and its files go with it; the settings page says so before the move and as long as the
   storage is there (`ContainerFolders.cs`).
