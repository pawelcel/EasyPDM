# Working on EasyPDM

Conventions that are easy to miss and have each been got wrong at least once. Everything
here is about *how* to make a change land correctly — the *what* and *why* of the design
lives in `TECHNICAL.md`.

## The built frontend is committed — rebuild it or your change ships nothing

`EasyPDM.Api/wwwroot/` is in git, and `run.sh` only serves it; it never builds it. A change
under `EasyPDM.Web/src/` therefore does **nothing** in a running app, a Docker image or an
installer until the bundle is rebuilt and committed alongside the source:

```bash
cd EasyPDM.Web && npm run build      # writes into ../EasyPDM.Api/wwwroot/
```

The symptom when this is forgotten is confusing rather than obvious: the source clearly
contains the fix, the app clearly does not have it. If behaviour does not change after an
edit, check which bundle is actually being served before suspecting the code:

```bash
grep -o 'assets/index-[A-Za-z0-9_-]*\.js' EasyPDM.Api/wwwroot/index.html
curl -s http://localhost:5000/ | grep -o 'assets/index-[A-Za-z0-9_-]*\.js'
```

## Run the tests before pushing

```bash
dotnet test EasyPDM.Api.Tests/EasyPDM.Api.Tests.csproj
```

They need a reachable PostgreSQL and run against a **separate schema** (`pdm_test`), which
they drop and recreate each time — they never touch `public`. Point them elsewhere with
`EASYPDM_TEST_CONNECTION_STRING` if needed.

The backup/restore tests also need `pg_dump` and `pg_restore` matching the server (18) on
`PATH`, and the right to create a database: `pg_dump` takes a whole database, so they work in a
database of their own (`pdm_backup_test`) rather than the shared one. Tests that make the app
write its settings file use their own content root (`ContentRoot` on the factory), never
`EasyPDM.Api/`, where a developer's `appsettings.Local.json` lives.

`.github/workflows/test-windows.yml` runs the same suite on Windows, on every push to `main` and to a
`ci/**` branch. A test that cannot work there (Windows does not move a folder in which a file is open)
returns early under `OperatingSystem.IsWindows()` and says why.

Checking an endpoint by hand with `curl` is not a substitute: a change once passed every
live check and still broke CI, because a test asserted on a hard-coded CSV string nobody
thought to look at.

The suite covers the server only. A commit that touches nothing but documentation, the issue
templates or the changelog can be pushed without it. Anything under `EasyPDM.Api/`, `db/` or the tests
themselves cannot — and neither can a frontend change, whose bundle the server serves.

## `items` is a view

Since migration 089 (recycle bin) the item table is `items_all`, and `items` is a view of the
items outside the bin. Queries keep using `items`; a migration that changes item columns must
`ALTER TABLE items_all` and then re-create the view (`CREATE OR REPLACE VIEW items AS SELECT *
FROM items_all WHERE deleted_at IS NULL;`), because a view's `SELECT *` is fixed when it is
created. Code that must also see binned items — numbering, storage moves, final deletes — names
`items_all` on purpose; see `RecycleBin.cs`.

## Commit messages in English

Switched from Polish; applies to everything from here on. Explain *why* the change is
correct, not just what moved — most of these messages are the only place a non-obvious
constraint is recorded.

## CHANGELOG entries stay on one line each

Never hard-wrap them, even though `README.md` and `TECHNICAL.md` in this repo are wrapped at
about 90 characters.

`.github/workflows/create-release-draft.yml` cuts the section for the tagged version straight
out of `CHANGELOG.md` with `awk` and hands it to `gh release create`. A `.md` file rendered in
the repo collapses single newlines into flowing text, so wrapping looks fine there — but
**release descriptions render as GFM, where every single newline becomes a `<br>`**. The notes
on v0.4.1, v0.4.2 and v0.4.3 are visibly ragged for exactly that reason.

Confirmed through GitHub's own renderer rather than assumed:

```bash
gh api -X POST /markdown -f mode=markdown -f text="one
two"    # -> <p>one\ntwo</p>    (flows)
gh api -X POST /markdown -f mode=gfm -f text="one
two"    # -> <p>one<br>two</p>  (breaks)
```

## Releasing

Versions are dates since December 2026 (after 0.10.1): always `YY.M.D`, the day of the release
included even for the month's first one (`26.12.1`), so the tag says when it was made. The
add-ons follow the same scheme. A second release on the same date takes the next
free day's date (`26.12.8`, then `26.12.9`), never a fourth number and never a suffix like `-1`. The
Windows installer's downgrade check compares numerically, part by part, so `0.10.1` < `26.12.1` <
`26.12.8` < `26.12.15`; a suffix is not a number
there, and a version dated before one already released would be refused as a downgrade.

Pushing a `vYY.M.D` tag builds the installers and opens a **draft** release; publishing
it stays manual on purpose. Before tagging, the version must match in both places or the
workflow refuses the build:

- `EasyPDM.Web/src/version.ts` — `APP_VERSION`
- `packaging/windows/EasyPDM.iss` — `MyAppVersion`

Four CAD integrations live in repositories of their own, with their own releases, checks and
CLAUDE.md: the FreeCAD add-on and the drawing sheet generator in
[pawelcel/EasyPDM-FreeCAD-Addon](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon) (since 0.9), the
SolidWorks add-in, macros and sheet formats in
[pawelcel/EasyPDM-SolidWorks-Addon](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon), and the SolidCraft
plugin with its companion in [pawelcel/EasyPDM-SolidCraft-Addon](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon) (both moved out after 0.9.0,
with their history), and the MitCad tray program in
[pawelcel/EasyPDM-MitCad-Addon](https://github.com/pawelcel/EasyPDM-MitCad-Addon) (since 26.12.20). A server change they depend on is
released here first, and their notes say which EasyPDM version they need.
