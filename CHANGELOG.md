# Changelog

All notable changes to EasyPDM are documented in this file.

## [27.1.3]

**In short:** a candidate can be looked at in 3D before it is picked, a CAD program can download the drawing of a part, and a drawing sent from a CAD program is offered to the part it shows first.

Update as usual: run the new installer over the old one, or pull the new Docker images. Coming from 27.1.2, the database does not change. The SolidWorks add-in 27.1.1, with candidates and drawings, comes out together with this version.

### Added

- **Download only the drawing from a CAD program.** When the part or assembly picked in the download window has a drawing, "Download drawing" stands beside "Download": the drawing sent with the item, or a drawing item that shows it. It needs a CAD add-on that opens drawings as files of their own; the SolidWorks add-in is the first, from 27.1.1 on.
- **Look at a candidate in 3D.** "View in 3D" on the card of a candidate opens the model that was sent, with turning, measuring and sections, before anyone picks it. A candidate sent with a picture only shows the picture.

### Changed

- **A drawing from a CAD program: attaching comes first.** The window that asks where a drawing goes now offers "Attach to an item" before "New item: drawing". The item of the part the drawing shows is already chosen there when the CAD add-on names it: the SolidWorks add-in does from 27.1.1 on, the other add-ons from their version after 27.1.2.
- **A candidate's BOM reads as changes.** The card of a candidate lists only what picking it would change in the BOM. It now says so, and gives the number of unchanged lines, so that a component already in the BOM does not look left out.

## [27.1.2]

**In short:** several people can each send their own version of an item for the project's lead to pick from, CAD files can keep one name through all revisions, drawings can be items of their own, and Word and Excel attachments get earlier versions too.

Update as usual: run the new installer over the old one, or pull the new Docker images. At the first start the server adds the new tables to the database by itself. The two new settings are as before until you change them. Candidates and constant file names need the CAD add-ons from 27.1.2 on; the one for SolidWorks follows separately.

### Added
- **Candidates: several people on one item without waiting.** With the Candidate switch of a CAD add-on, a file is sent beside the valid one, with its author's name. Nothing on the item changes, so it works also while a colleague holds the item or it is released. The project's lead sees the candidates on the item and in My work, with what each would do to the BOM and whether the valid file has changed since, and picks one. Only then does it become the item's file, with its BOM, mass and material; the previous CAD file stays among the earlier versions, and a released item gets a new revision. In a project without a lead an administrator picks. Candidates are not merged: one is taken whole.
- **Earlier versions of Word, Excel and other attachments.** With Settings → File storage → Keep replaced and removed files on, an attachment uploaded again under the same name replaces the previous one, which goes to the earlier versions, as CAD files already do: it can be downloaded, and restored while the item is in progress. Until now two files of one name lay side by side, and with the setting off, as it is by default, they still do. The limit of versions per file now covers attachments too.
- **Drawings with a number of their own.** + Item → Drawing adds a drawing that is not tied to one part: it has its own number, status, revision and owner, a field for your document number, and links to the parts and assemblies it shows: one, several or none. A part lists its drawings. When a part it shows gets a new revision, the drawing is marked "To be checked" until somebody clicks Checked; this blocks nothing. Linked drawings are in the documentation ZIP, and their prefix is set in Settings → Numbering. Drawings that the CAD add-ons send together with a part work as before. The CAD add-ons that can send such drawings say so in their own notes; in any other case they are added and uploaded in the browser.
- **CAD files can keep one name for good.** Settings → Numbering → Revision in the CAD file name, on by default. Switched off, the model and drawing files of items created from then on are called `C0001.SLDPRT` instead of `C0001.A.SLDPRT`, so assemblies and drawings need no repointing after a new revision. The server keeps the file of every revision and the attachment list says which is which; PDF and STEP files still carry the revision. It needs the CAD add-ons from 27.1.2 on; older ones go on adding the revision, which does no harm.

## [27.1.1]

**In short:** what you type survives a lost connection, a reload opens the same item again, documentation says which parts are not released, and large BOMs open much faster.

Update as usual: run the new installer over the old one, or pull the new Docker images. At the first start the server adds an index to the database by itself. The CAD add-ons work as before.

### Changed
- **Documentation names what is not released.** The ZIP holds the current files, so a released assembly could hand out a part that was just being changed, without a word. The dialog now lists the parts and assemblies that are not released and offers to leave their files out; for a released item that is already chosen. The archive has the same list in `NOT RELEASED.txt`.
- **Components of approved assemblies cannot be deleted.** A component could not be taken out of an assembly in review or released, but an administrator could delete the item itself, and it vanished from the BOM. That is now refused, and the message names the assemblies. To delete the item, take the assembly back to work and remove it from there first.
- **Two people changing one property.** The later one used to replace the earlier one without a word. Now it is not saved: the field shows the current value, and the message says who changed it. The CAD add-ons set the material and the mass as before.
- **BOMs open faster in large databases.** To show a BOM, its cost or its CSV exports, the database read through all items and all links between them, however small the assembly was. It now looks up only what belongs to the assembly. In a trial with 97,000 items and 112,000 links, a BOM of 100 rows went from about 0.18 s to under 0.01 s and one of 1,000 rows from 0.30 s to 0.03 s; the results are the same.
- **"Where used" and deleting for good are faster.** Both searched through all links between items; the database now has an index for it, which the server adds by itself at the first start. In the same trial "Where used" of a part nine levels deep went from 0.15 s to 0.002 s, and deleting 100 items from 0.8 s to 0.02 s.
- **BOM in CSV: quantities with the same decimal separator as prices.** In a project documented in Polish, German or French the price had a decimal comma and the quantity a point (`0.125`), which a spreadsheet can take for something else. Both now follow the language of the project, also in the documentation ZIP.
- **BOM in CSV: the status of every part.** A BOM passed on as a file did not say that a part was cancelled or not released. Both CSV exports now have the status as their last column, in the language of the project, also in the documentation ZIP. It can be switched off under Settings → BOM, and its texts can be changed under Settings → Language.
- **The page catches up after an outage.** A change that was saved, but whose answer never reached the browser, went on being shown with the old value. As soon as the server answers again, the open view is read anew.
- **A warning before typed text is lost.** Reloading or closing the page in the middle of typing, or while something is still being saved, lost it without a word. The browser now asks first.
- **A reload keeps the open item.** The address now holds the item that is open, in the whole database and in a project, so a reload or a copied link opens it again.

### Fixed
- **The documentation checks every file anew.** The result of an earlier check was used for ten minutes, so a file that a failing disk had damaged since could get into the ZIP.
- **No stray files after a restore.** Files saved while a backup was being made got into it although its database did not know them, and stayed in the storage after a restore.
- **Net or gross in the language of the app.** The chosen type of a price was shown as "Netto" or "Brutto" in every language; it now reads the same as in the list and under the BOM.
- **Import: a mistyped price is refused.** `12..50` was read as 1250, because every dot and comma but the last was taken for a thousands separator. Separators now have to stand where thousands do (`1 234,50`, `1.234,50`), and anything else is reported as a wrong number.
- **Import: a forgotten quotation mark is reported.** A cell that opened with a quotation mark and never closed it took the rows after it into itself, and they were left out without a word. The import now names the row and saves nothing. As before, rows are numbered as in a spreadsheet: a cell of several lines is one row.
- **Import: names that differ only by case.** With both "Firma" and "FIRMA" in the catalog, the import gave the items of the second manufacturer to the first; materials, clients, product types and subtypes had the same fault. The exact name now always wins. Another case is accepted as before while only one entry fits, and when several do, the import names the row and saves nothing.
- **Two processes chosen quickly one after the other.** In a large project the second one replaced the first, because the page had not read the item again yet. Both are now saved.
- **Deleting several items at once.** It stopped at an item that had already gone together with a selected folder or assembly, and left the rest. It now goes on, and a component can be selected together with the approved assembly that uses it.
- **Typed text survives an outage.** When the connection, the server or the database failed during a save, the field went back to its old value and what had been typed was gone. The text now stays in the field, marked as not confirmed by the server, also when another item is opened in the meantime. If the field gets another value or is locked before the text is saved, the text is shown below it instead of vanishing.
- **Outage messages in the language of the app.** Without a connection the page showed the browser's own "Failed to fetch". That message and those about an unavailable database, file storage or a full disk are now in Polish, English, German and French.
- **Buttons stay inside their bar.** In a narrow window, for example in German at 200% zoom, the buttons over the list and the project tree ran out of the bar. It now grows with them. The buttons over the file slots of an item wrap as well.
- **The page names its language.** It called itself Polish in every language, which misled screen readers and the translation built into browsers.
- **Installation: the program may be started before the database is set up.** Started on an empty database, it left a table there that made loading `db/schema.sql` fail afterwards. It no longer does, and `schema.sql` can also be loaded where an earlier version left it.

## [26.12.31]

**In short:** items and BOMs can be imported from a CSV file, an assembly shows what its parts cost, and a model in the 3D view can be measured and cut open.

Update as usual: run the new installer over the old one, or pull the new Docker images. The database does not change. The CAD add-ons work as before.

### Added
- **Import from CSV.** Settings → Import (administrator) creates parts, assemblies and their BOMs from a CSV file, for example one saved from Excel. A template can be downloaded there. The file is checked first and shown as a preview, with every mistake named by its line, and is saved whole or not at all. Items get EasyPDM numbers and keep the number from the file, which search finds. The same file can be imported again after adding lines: what is already there is recognised and not changed.
- **Cost of an assembly under its BOM.** Prices of the components times their quantities, through all levels, with a separate total for each currency and for net and gross. Components without a price are counted and listed. Standard parts and purchased assemblies now have a price field too.
- **Prices in both BOM exports.** The CSV files have three new columns at the end: price, currency and net/gross. The BOM in the documentation ZIP, which is often sent to suppliers, stays without prices. Settings → BOM switches prices and cost off.
- **Measuring and section in the 3D view.** After "Turn in 3D", Measure gives the distance between two clicked points, and between two parallel faces the distance of the faces. Section cuts the model open from the front, the side or the top, with a slider for how deep, and walls can be measured in the cut. Flat faces are exact, curves and holes approximate. Results are in millimetres, or in inches if chosen in Settings → Appearance. It all runs in the browser and puts no load on the server.
- **Repeated order numbers.** Under an order number a small note says which items already have it from the same manufacturer. Spaces, hyphens and case do not matter.

## [26.12.30]

**In short:** the history now also tells who changed a BOM, a project, a client or a catalog, and a server in Docker remembers where its files are kept after an update.

Update as usual: run the new installer over the old one, or pull the new Docker images. Download a backup first: the database gets two small changes, made by the server at its first start. The CAD add-ons work as before.

### Added
- **BOM changes in the history.** The history of an assembly shows who added a component, took it out or changed its quantity, and when. Saving an assembly from CAD without changing its BOM adds nothing. The history of a part or assembly also shows moves between folders and projects. It starts with this version; earlier changes were not recorded.
- **History of projects, clients, manufacturers, processes and materials.** Projects and clients show who changed what, and when, at the bottom of their panel; manufacturers, processes and materials have a clock button. "Recent changes" in these three catalogs also lists entries that have been deleted, and who deleted them. Changes show the old and the new value, a contact's phone, e-mail and address included. It starts with this version.

### Fixed
- **A new place for the file storage in Docker** was forgotten at the next update of the container, and new files went to the old place again. It is now kept on the data volume. If you changed the place before, set it once more after this update.
- The storage settings warn when the chosen folder is inside the container, where an update would delete it with its files.

## [26.12.29]

**In short:** two new options, both off until an administrator turns them on: keeping earlier versions of CAD files, and item numbers written in hexadecimal.

Update as usual: run the new installer over the old one, or pull the new Docker images. Download a backup first: the database gets two small changes, made by the server at its first start. The CAD add-ons work as before. To use hexadecimal numbers with them, update the FreeCAD add-on to 26.12.28 and the SolidWorks add-on to 26.12.29: earlier versions do not recognise an item by such a file name.

### Added
- **Earlier versions of CAD files.** Off by default. When an administrator turns it on under Settings → File storage, a CAD or drawing file replaced by a new upload of the same revision is no longer deleted: it stays in the item's list of earlier versions with its date and author, where everyone can download it. While the item is in progress a version of the current revision can be restored; the file it replaces becomes a version itself. The number of versions per file can be limited, and an administrator can delete them. STEP, PDF and previews are not kept, and the BOM shows the current state as before. While this is on, the SolidWorks macros send files over HTTP even if they share a disk with the server, because writing straight into the storage would overwrite the previous file.
- **Hexadecimal item numbers.** Off by default, under Settings → Numbering. New items get their number written in hexadecimal, together with the prefix and the zero padding, e.g. `E001F`. Existing items keep their number as it is written. A number that some item already has in the other form is skipped.
- `GET /api/items/by-label/{label}` finds an item by its number as shown, for CAD add-ons that know only the file name.

## [26.12.28]

**In short:** the interface is available in French, and moving a server between Windows and Linux or Docker keeps files with unusual names too.

Update as usual: run the new installer over the old one, or pull the new Docker images. The database does not change. The CAD add-ons work as before.

### Added
- **French.** The interface is available in French; everyone picks the language for themselves next to the bell or under Settings → Language. Translated by [@jpenalver64](https://github.com/jpenalver64) (#16). Labels on drawings and in CSV exports are built in for Polish, English and German as before, and French ones can be entered under Settings.

### Fixed
- **Files with an unusual ending in their name**, such as `notes.a:b` or `question.co?` from a Mac or Linux, could not be uploaded to a server on Windows. On a Linux or Docker server they were saved, but were missing after its backup was restored on Windows; restoring now finds them. The names people see stay as they were. Ordinary files such as STEP, PDF and CAD were not affected.
- **The history of an item** could show entries of the same moment in a different order after a restore.

## [26.12.27]

**In short:** closes a hole that let anybody who could reach the server stop it without an account, makes guessing passwords harder, and makes up for backups missed while the server was off. Every user can now change their own password, and has to give the current one. Updating is recommended to everyone.

Update as usual: run the new installer over the old one, or pull the new Docker images. The database is updated by itself at the first start; make a backup before. The CAD add-ons work as before.

### Added
- **The time zone in Docker.** `PDM_TIMEZONE` in `.env` (for example `Europe/Warsaw`) sets the server's time zone. Without it a container runs on UTC, so a backup planned for 02:00 ran at 03:00 or 04:00 in Poland, and a drawing released just after midnight got yesterday's date. `install-easypdm-docker.sh` writes the host's zone when none is set; with a `docker-compose.yml` of your own, take the new one too.
- **Changing your own password.** The key next to "Log out" (on a phone, in the menu) opens it for every user. Until now only an administrator could change a password in the app.
- **A reverse proxy.** `TrustedProxies` in the settings (`PDM_TRUSTED_PROXIES` in Docker) names a proxy in front of the server. The session cookie is then marked as Secure over HTTPS, and signing in a CAD program shows the address of the computer instead of the proxy's.

### Changed
- **A change of password asks for the current one.** An administrator who sets somebody else's password gives their own. The new password is typed twice. A script that sets passwords through `PATCH /api/users/{id}` has to send `currentPassword` too.
- **Restoring a backup** no longer brings back sign-ins that were revoked after it was made, such as the token of a stolen laptop.

### Security
- **A request without a login could take up the server's memory.** The server read a login request of any size into memory, so anybody who could reach it could stop it. Requests that are not files now have a limit, 64 KB where no login is needed.
- **Guessing passwords.** Guesses sent all at once passed the limit of 10 together, and an open session could try the current password without any limit. A login finished at the moment a password was being changed stayed valid. Many logins at once could take up all the connections to the database.

### Fixed
- **A weekly or monthly backup was skipped when the server was off on its day.** The next one came only a week or a month later, and a server switched off every Sunday made none at all. It is now made as soon as the server is on again. A backup that failed is tried again every 15 minutes until it succeeds, not only until midnight.
- **After the server's clock was put back**, a new revision's title block could show the signatures of the revision before it, and an older answer of a client could count as the latest one. Both now go by the order in which things happened.
- **Automatic backups made while the clock was ahead** took up all the places to keep, so each new backup was deleted right after it was made. The newest one is now always kept.
- **A clock put back** could also stop the retry of a failed backup, keep an account locked after wrong passwords and hold on to old upload rules, each until the clock caught up. A NAS with a wrong clock could lose an upload in progress.
- **Servers set to a Persian, Thai or Arabic locale** dated log files, backups and drawing stamps by their own calendar, and a Persian one deleted its logs at every start.
- **The date of a price** entered just after midnight was yesterday's. The times in "My work" follow the language of the app.
- **A backup right after a busy moment failed**, because the server held every connection the database takes. It now leaves some free. Many item lists opened at the same moment could also wait for each other until they failed.
- **Searching in a database made on Linux without a language set** told "śruba" from "Śruba". New installations make the database in UTF-8 always; an existing one stays as it is.
- **Messages of a failed login** are in the language of the app, and messages from the server no longer stand in quotation marks.

## [26.12.26]

**In short:** an item for a CAD file no longer keeps a name like "SolidCraft design" by accident: the form asks before it saves a name nobody changed.

Update as usual: run the new installer over the old one, or pull the new Docker images. The database does not change. The CAD add-ons work as before; the question comes with each of them.

### Added
- **A question about a name nobody changed** ([#14](https://github.com/pawelcel/EasyPDM/issues/14)). When a new item for a CAD file is saved under the name proposed for it (the file's name or the CAD program's default, such as "SolidCraft design"), the form asks whether to keep it: once the file is attached, the name can no longer be changed. "Change the name" goes back to the field with the name selected.

## [26.12.25]

**In short:** closes a hole that let any user with an account stop the server for everybody with a file made for it, and copes with a full disk. Updating is recommended to everyone.

Update as usual: run the new installer over the old one, or pull the new Docker images. The database does not change. This version does not need new CAD add-ons.

### Security
- **A file that ends the server.** A drawing PDF made for it ended the whole server when the drawing was sent for review, for everybody, and small 3D models could take all its memory or keep it busy for minutes. Any user with an account could send one. A drawing is now stamped in a process of its own, so a PDF that cannot be read only stays without its stamp, and models are checked before memory is taken for them.
- **A 3D model that calls another server.** A model could name pictures at any address, and the browser of everybody who looked at it in 3D fetched them. Only what is inside the model is shown now.

### Fixed
- **A full disk.** With no room for the log, requests broke off without an answer and automatic backups stopped until the server was started again. The server now goes on without the log. When its temporary folder or the disk of the database is full, the message says so instead of an empty error; nothing already saved is lost.
- **A stored file another program has open** was reported as missing. The message now says that the file is there but could not be read.
- **An STL with impossible coordinates** ended in an error; it is refused with a message.
- **The 3D view without WebGL** (switched off in the browser, or some remote desktops) took the whole page with it; it now says that the model cannot be shown.

## [26.12.24]

**In short:** closes a hole that let any user with an account delete stored files of others, no longer hands out damaged files as good ones, restores backups made by older versions, and fits a phone screen. Updating is recommended to everyone.

Update as usual: run the new installer over the old one, or pull the new Docker images. The database does not change. This version does not need new CAD add-ons.

### Security
- **Deleting files that belong to somebody else.** Any user with an account, even without a project, could add the stored file of another item or of a project to an item of their own, and delete it together with that. The same worked for the mark by which the server recognises its storage; without it no files are accepted. Only a file that belongs to nothing else can be added this way now. Attachments of items (STEP, PDF, CAD files) were not affected. Thanks to Ugur Celik ([@ucsurf](https://github.com/ucsurf)), who found this and reported it privately.

### Added
- **EasyPDM on a phone.** On a narrow screen the pages no longer run off the edge. The menu, the language and Log out are behind one button at the top; the list and the details of an item, project, client or manufacturer are two separate screens, and the phone's own Back returns to the list. The model preview, attachments, history and dialogs fit the width, and a wide table such as the BOM scrolls sideways. On a computer nothing changes.
- **See a file on its way.** While a CAD program uploads, the row of the item in progress in the transfer panel slowly fills as its file arrives, so a large file no longer looks stuck. An item is sent as several files (the CAD file, STEP, the 3D view, a picture), and the row fills for each of them. Works with the add-ons you have; files SolidWorks copies straight to the storage folder show only the spinner, as before.

### Fixed
- **A network disk that disconnects while a file is being saved.** The upload ended with an empty error 500. It now says that the storage is not available and nothing was saved, the same as when the disk was gone before the upload; the previous file stays and the upload can be repeated. The server also makes sure the whole file has reached the disk before it confirms it.
- **Translations sent as a whole list.** Pages opened before the update to 26.12.23 and scripts save all name translations of an item at once, and could still put back a translation a colleague had changed. Such a list may now only add translations; when it would change or remove one, nothing is saved and the answer says to reload the page.
- **Restoring a backup made by an older version.** When a later version had added tables, the restore ended with errors and could leave the database a mixture of both versions. The present database is now set aside, the backup goes into an empty place and is then brought up to date. If it fails, or the program is stopped in the middle, the database comes back as it was. Tried with backups made by 0.6, 0.9.1, 0.10.1 and 26.12.8.1. Views of your own on EasyPDM's tables that you keep in a separate schema have to be created again after a restore.
- **A restore from backup that is cut short.** When the disk filled up or the program was stopped while the files were being copied, the database was already restored and an attachment could be left with only its beginning, handed out and backed up as if it were whole. The files are now copied to the storage first: without room for them the restore stops and nothing is changed. If it is cut short later, the files are put in place when the program starts again. A file damaged by an earlier restore is repaired by restoring the same backup once more.
- **A stored file that got damaged.** The server now compares files with the size and checksum recorded when they were saved. A backup lists those that differ in `damaged-files.txt`, and administrators are notified when an automatic backup has any. Restoring such a backup no longer replaces a good file in the storage with the damaged one, and the page names the files that are still damaged afterwards. Files of projects, problems and client verifications have only their size recorded, so there a change that keeps the length is not noticed.
- **A damaged file handed out as a good one.** Downloads and documentation ZIPs sent whatever was in the storage, so a damaged STEP of a released part could reach the workshop without a warning. A file that differs from the size or checksum recorded when it was saved is no longer sent: the page says that it is damaged, or missing, and the ZIP leaves it out and lists it in "DAMAGED FILES.txt". A damaged drawing is not stamped either. Files of projects, problems and client verifications have only their size recorded, so in them only a changed length is noticed.
- **Uploading the original again to repair an attachment.** The server recognised the file, answered that it was saved and left the damaged copy in place; when the stored file was missing, every attempt added one more entry. The upload now repairs the existing entry. The same goes for files of clients and, when the stored file is missing or cut short, of projects.
- **The database out of reach.** While PostgreSQL was stopped or restarting, requests ended with an empty error 500. They now say that the database is not available. An upload cut off just as it was being saved keeps its file until the server can check whether it was.
- **Remains of interrupted work in the temporary folder.** Uploads, backups and restores that did not finish because the program was stopped are cleared from the server's temporary folder after a day.
- **Requests before logging in.** The login page already asked for projects, items and tags, was refused, and left errors in the browser's console. They are now asked for after the login.
- **The Close button of dialogs for screen readers.** It was announced in English in every language.
- **Two administrators removing each other.** When two administrators took the role from each other or deleted each other's accounts at the same moment, both succeeded and nobody was left who could manage users. One of them is now refused.
- **Values a request cannot have.** A zero character in a text, a number out of range or an empty entry in a list ended with an error 500. They are now refused with a message. The next item number can be set to at most 1000000000: close to the largest number the database takes, no more items could have been made.

## [26.12.23]

**In short:** a file storage on a network disk that gets disconnected no longer loses uploads, and people translating the same item no longer undo each other's changes. Updating is recommended above all when the files are on a NAS or another network disk.

Update as usual: run the new installer over the old one, or pull the new Docker images. When the storage is on a network disk, have it connected at the first start. The database is brought up to date by itself then, which can take a little longer when it holds very many items. This version does not need new CAD add-ons.

### Fixed
- **A file storage on a network disk that gets disconnected.** The empty folder left in its place was taken for the storage: uploads were confirmed and saved on the server's own disk, and neither the new nor the previous file could be downloaded once the network disk was back. The storage is now marked with a small file (`.easypdm-storage`), and while the server does not see it, uploads and downloads answer that the storage is not available and nothing is saved. It goes on by itself when the disk is back. Settings → File storage says so too.
- **Backups while the storage is disconnected.** No backup is made then, and an automatic one is reported as failed and tried again. Before, a backup without any files was saved like the others, and could push out the last complete one.
- **Name translations edited by two people.** Saving sent all translations of the item, so somebody translating into German put back the English text a colleague had just changed. Only the changed languages are saved now, and when someone else has changed the same one, or renamed the item, the window says what is there now and saves nothing until you save again.
- **Order of the history.** Changes made at the same moment by several people could be listed the wrong way round. They are now listed in the order they were made; entries from before the update keep their times.
- **Leftovers of broken uploads.** When the server or the network disk stopped in the middle of an upload, the half of a file stayed in the storage and in every backup. Unfinished uploads are now kept apart, left out of backups and deleted after a day, and a file that could not be deleted because the storage was away is deleted when it is back. Leftovers from before the update stay where they are.
- **Large downloads can be resumed** after the connection breaks, instead of starting from the beginning.
- **The same attachment sent twice.** When the confirmation of an upload got lost and the file was sent again, it was listed twice. The same file under the same name is now kept once: on an item (in one revision), in a project and in a client's folder.
- **Search and upper/lower case.** In a database created with the PostgreSQL locale `C`, searching for "śruba" did not find "Śruba": only the letters A–Z were compared without regard to case. Searching items, item names, clients, manufacturers and clients' files now treats every letter the same way in every database, and so does replacing an attachment whose name differs only in case. The database is updated by itself at the first start (migration 098).
- **Choosing an item while the server does not answer.** The list in the window opened by a CAD program, and in "Existing item", said "No matching items" when it could not be loaded. It now says that loading failed, and asks again by itself every few seconds.
- **Enter in that list** no longer wipes the typed number. It takes the item when it is the only match; with more matches, or before they arrive, the text and the list stay.

## [26.12.22]

**In short:** fixes that protect files and released data, and large databases that open and search many times faster. Updating is recommended for everyone: before this version, files or items could be lost in rare cases when a file was replaced, the recycle bin emptied or a backup restored.

Update as usual: run the new installer over the old one, or pull the new Docker images. The database is brought up to date by itself at the first start, which can take a little longer when it holds very many items. The CAD add-ons stay as they are.

![Cancelling an item that is in released assemblies: the confirmation lists them with their revision and project](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/cancel-released-warning.png)

### Added
- **A warning before cancelling an item that is in released assemblies.** The confirmation lists them, at any depth, with their revision and project. Cancelling stays possible; the assemblies stay released, with a cancelled item in their BOM.
- **A notification when the automatic backup fails.** Administrators get it with the first failure of the day and the reason; until now it was only in the server log. It can be switched off under Settings → Notifications.

### Changed
- **Much faster with large databases.** Opening a project loaded every item in the database; it now loads the project and the components it uses, also those shared from other projects. Searching unpacked the properties of every item; it now reads text prepared in advance. With 100 000 items, finding a number took about 3 seconds on our test machine and now takes 0.1, and opening a project of 1000 items fetches 0.8 MB instead of the whole database. Search finds the same things as before, and also the full name with the number, such as "C0014(Shaft)".
- **Choosing an existing item.** "Existing item" in the Add window, and the window that opens for a CAD transfer, search on the server as you type, by number, name or properties, and show the first 50 matches: the item with exactly the typed number first, then the newest. They used to load the whole database first. Typing drops the item chosen or suggested before, so what is sent is always what the field shows.

### Fixed
- **Forms asked for by the CAD program.** The browser tab opened the form for a component even when the server answered that the request was no longer there, so it could be about the wrong component or be a second one for the same. It opens it now only when the request is still waiting. And when the connection broke at that moment, the tab never took that request again; now it tries again two seconds later.
- **A request replaced by an older one.** When the CAD program asked for the next form in the very moment the tab took or cleared the previous one, the new request could be lost. The two can no longer overwrite each other.
- **A decision's comment under the wrong name.** When a problem was accepted with a comment and then someone else closed it without one, the first person's comment was shown under the second person's name. A comment now stays only with the person who wrote it.
- **Two people with the same name in the history graph.** Their changes made close together were folded into one row; the graph now tells people apart by their account.
- **Language names that differ only in case.** On a database created with the C locale, "Język" and "JĘZYK" could both be added under Settings → Language. They are now refused as duplicates whatever the database's locale, also when they are saved at the same moment.
- **A released assembly changed by duplicating a part in it.** Duplicating a part or subassembly inside an assembly adds the copy to its BOM, but did not check that the assembly may be changed, so a released one got a new line without a new revision. It is refused now, as adding a component is, and so is duplicating into an assembly locked by someone else or in a project you have no access to. A copy outside the assembly can still be made.
- **A restored item deleted for good.** Restoring an item from the recycle bin while someone emptied the bin, or while its time ran out, could delete the item just restored, with its files. The two now take turns.
- **A failed replacement took the old file with it.** When saving a new PDF, STEP, picture or CAD file of the same revision failed, the previous one was already gone. It is now removed only after the new one is saved.
- **A loop in the structure after restoring from the bin.** While an assembly was in the bin, the one that held it could be put under one of its components; restoring it then made an assembly contain itself. The item is restored without the link that would close the loop, and the page says so.
- **A restored part in a BOM released without it.** A part deleted from an assembly in progress came back into it from the recycle bin even when the assembly had been reviewed or released since, which changed the approved BOM without a new revision. The part is now restored outside such an assembly, and the page says so. An assembly that was released with the part before it was deleted gets it back, and so does one in progress.
- **Documentation without some of its files.** An attachment whose file is missing from the server's storage was left out of the ZIP without a word. The ZIP now has a "MISSING FILES.txt" that lists them.
- **The panel jumping to another item.** In the Whole database, a slow answer about an item opened by a link could arrive after another one was chosen and take the panel over.
- **A deleted CAD file still counted as the current one.** After the newest CAD file of an item was deleted, the CAD add-ons were still told that a copy of it is current and that a copy of the file left is older. The file that is there is now the current one.
- **CAD forms and several tabs.** A tab with a form already open confirmed the CAD program's next request, which then waited for a form nobody saw; it now leaves the request for a tab of its own. And of two tabs of the same upload (a duplicated tab), only one opens the form.
- **Items in no project.** Deleting an attachment of such an item, or duplicating it next to itself, ended with a server error.
- **Searching by a number with its zeros.** With numbers padded to a set length, searching for "C000014" found nothing; only "C14" did. Both work now.
- **Changes that slipped into an item while it was being approved.** A component, a STEP or any other change started just before an item was sent to review or released could still be saved just after, so a released assembly could hold a component in progress, or a part under review a file nobody reviewed. Every change of an item and its BOM now asks about the status again at the moment it is saved, and waits for a status change under way; and a status change looks at the BOM only once nothing can be added to it.
- **Files lost by restoring an incomplete backup.** When a file could not be reached while a backup was made (a disk not mounted, for example), restoring that backup deleted the file even though it was back by then, and the server reported that nothing was missing. A file the restored database names is now kept when the backup lacks it, files that are nowhere are counted, and the page shows both. A backup made without some files lists them in its "missing-files.txt", and the server log says so. When it was an automatic one, administrators also get a notification, once for the same files; it can be switched off under Settings → Notifications.
- **Files left after restoring a backup.** After restoring a backup made with an empty storage, the files added later stayed although nothing used them. Restoring now removes every file that neither the backup nor its database knows.
- **A file replaced while a backup was being made.** The database was saved first and the files copied after it, so a file replaced in between was in the backup only under its new name, and after a restore the item had none. The two are now of one moment: until a backup is finished, files it still needs are not deleted. Restoring a backup, moving the storage and clearing the database are refused while a backup is being made.
- **Decisions based on what was there a moment ago.** Several operations looked at an item, waited for someone else's change, and then went by what they had seen before it. Now they look once nothing can change: an assembly is not released with a part cancelled at that moment; a part released at that moment is not left locked by an owner; the kind of a part does not change once a STEP has been saved; deleting an old STEP that has just been replaced no longer takes the new one's picture and 3D view; filling in name translations does not write over one just saved by someone else; and a copy made in an assembly stands right after its original even when that was just dragged elsewhere. Deleting an item, moving it to a project and ordering a project's items follow the same rule.

## [26.12.21]

**In short:** an item's history is drawn as a graph, with its revisions, statuses and problems on one line.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing changes in the database, and the CAD add-ons stay as they are.

![A part's history as a graph: revisions A to C on a line coloured by status, a problem reported in A that joins the line again where revision B fixed it, a rejected one, and one still open](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/history-graph.png)

### Added
- **An item's history as a graph.** The History under a Part or Assembly is now drawn as a line, newest at the top: it has the colour of the status in force, a circle with the letter marks each revision, and one person's changes made close together are a single row that opens on a click. A reported problem is a branch that leaves the line where it was reported and joins it again where it was fixed; a rejected one ends beside it and an unresolved one runs to the top. A revision started without a comment is shown too, which the list only gives as a status change. The list stays one click away, and the browser remembers which one you use.

## [26.12.20]

**In short:** EasyPDM now works with MitCad, and Autodesk Inventor is no longer supported.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing changes in the database. MitCad gets its own program, [EasyPDM for MitCad](https://github.com/pawelcel/EasyPDM-MitCad-Addon) (26.12.20), and the SolidCraft companion (26.12.20) now sits in the system tray. If your server has a list of allowed file types, add `.mitcad` to it under Settings → File storage.

![MitCad with an assembly downloaded from EasyPDM: the components in its tree carry their EasyPDM numbers and revisions](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/mitcad-window.png)

### Changed
- **Suggested file types.** Settings → File storage suggests `.mitcad` (MitCad designs) among the types CAD programs send, and no longer Inventor's `.ipt`, `.iam` and `.idw`. A list already set stays as it is.

### Removed
- **Autodesk Inventor.** The Upload and Download macros are gone from the repository and from the releases: they were no longer developed and could not be tested any more. The last release with them is [26.12.18](https://github.com/pawelcel/EasyPDM/releases/tag/v26.12.18). Items, files and history already sent from Inventor stay as they are.

## [26.12.18]

**In short:** report a problem on a part or assembly, with a photo, and see it through to the fix.

Update as usual: run the new installer over the old one, or pull the new Docker images; the database is updated at the first start. The add-ons for FreeCAD and SolidWorks (26.12.18.1) and SolidCraft (26.12.18) have a button for it.

![An item with an unresolved problem: the Report a problem button in the bar, the mark in the list and the link by the name](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/problem-button.png)

![The problems reported on an item](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/problem-list.png)

### Added
- **Report a problem.** **Report a problem** stands in the bar over the list and the project tree for every Part and Assembly, whatever its status: say what is wrong, add a photo or a file, and it is kept with the item and the revision it was seen in. Anyone signed in can report. The person holding the item, or its author when nobody holds it, is notified and finds it under **My work → Problems to deal with**; they or an administrator mark it *to be fixed*, *fixed* (with the revision that has the fix) or *rejected* with a reason, and the person who reported it is told — or withdraws it. Items with unresolved problems carry a mark in the lists and the project tree and a link to them beside their name, and releasing one warns first, without blocking it. Closed problems stay with the item as its history. This is separate from client verification, which records a client's answer about a released item in one project. The CAD add-ons open the same form on the active document's item (`/?item=<id>&report=1`).

## [26.12.17]

**In short:** a security release — fixes from a review of EasyPDM and its add-ons; updating is recommended.

Update as usual: run the new installer over the old one, or pull the new Docker images. Also update the FreeCAD add-on (26.12.17) and, when it is out, the SolidWorks macros: the server now strips paths from uploaded file names, and the add-ins check the names they download too.

### Security
- **No redirect to another site after a CAD sign-in.** The address a CAD program opens the browser with could be bent to send the browser to any site (a tab or a backslash in the path, which browsers read as "//"), without any login — a link starting with your server's address could have led to a fake login page. Only paths on the server itself are followed now.
- **Uploaded files keep only their own name.** A file name sent with a path (`..\..\Desktop\x.FCStd`) was stored as it came, and the FreeCAD and SolidWorks add-ins joined it to their download folder — a user of the server, or anyone between it and the add-in on plain HTTP, could have had a download written outside that folder. The server now keeps the last part of the name only; the add-ins check it themselves too, from their next releases.
- **A warning while the administrator still has the password "admin".** It shows on every page, with a button to change it: the lockout after failed logins does nothing against a password anyone can guess on the first try.
- **A program's sign-in request says where it came from.** Approving a CAD program's sign-in now shows the address of the computer that asked, in red when it is not the computer approving it — the program's name is whatever the program sends, so it proves nothing.
- **Build tools updated.** `npm audit` found 23 advisories (3 critical) in the tools that build the web app — none in what runs in the browser — and they are fixed; `shadcn`, a command-line tool, moved to the development dependencies. The workflows that publish the Docker images now pin the Docker actions to a commit instead of a tag, so a moved tag cannot run someone else's code with the right to push images.

### Fixed
- **Numbering rewind explains itself in the UI's language.** Refused because a number is still taken, Settings → Naming showed the server's English message even in Polish and German. It now says so in the UI's language, and that an item in the recycle bin keeps its number until it is deleted for good there; the highest assigned number is marked as counting the bin.

## [26.12.8.1]

**In short:** translating one item's name can now be passed on to its namesakes in the project, and an assembly nobody is assigned to no longer shows an empty "Progress" card.

Update as usual: run the new installer over the old one, or pull the new Docker images. The fourth number marks a second release on the day 26.12.8 is dated; it installs over 26.12.8.

### Added
- **Name translations passed on to namesakes.** After translating an item's name, EasyPDM offers the same translations to the other items of the project with exactly that name that lack them — translate one "Płyta" and its namesakes get "Plate" in one click. Their own translations stay; released items and items locked by their owner are left out.

### Changed
- **No empty "Progress" card.** With milestones off, an assembly nobody is assigned to no longer shows a "Progress" card with a warning; it appears once someone is assigned. With milestones on, the card stays and still says a responsible person should be assigned.

## [26.12.8]

**In short:** milestones per project — the ones from Settings that a project keeps, its own in between, due dates and a switch to turn them off for one project — with the project's progress at a glance and an assembly's milestones in its panel; and the BOM gets the series/type and subtype of bought parts, with a choice of which columns it shows.

Update as usual: run the new installer over the old one, or pull the new Docker images; the database is updated on start. Every project starts with the milestones from Settings, all on and in their order, so nothing changes until a project's lead or an administrator edits its list.

![The project view: the project's milestones with due dates, and the progress of its assemblies](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-project-milestones.png)

![An assembly's milestones and My work entries in its panel](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-assembly-milestones.png)

### Added
- **Milestones per project.** The project view lists the project's milestones: the ones from Settings, any of which the project can switch off, and milestones of its own, in an order dragged like BOM rows (an own milestone can go between those from Settings); each can have a due date. The project's assemblies report progress on this list in My work. The project's lead or an administrator changes it.
- **Milestones on or off per project.** A switch at the top of the project's milestones turns them off for one project: its assemblies then report one percentage in My work and the project's progress summary is hidden, while other projects keep their milestones. They apply only when on both there and in Settings.
- **Milestones in the assembly's panel.** An assembly shows its milestones and the progress entries written in My work, with the lead's reviews, read-only — they are still written and reviewed only in My work. With nobody assigned, it says the project's lead should assign a responsible person.
- **The project's progress at a glance.** Below the milestones, every milestone across the project — mean progress, how many assemblies have it done and accepted, and whether it is overdue — then every assembly with its milestones, a sub-assembly below the assembly it is used in.
- **Series/type and subtype in the BOM.** Next to the manufacturer, the BOM in the item panel and both CSV exports show a bought part's series/type and subtype, as chosen from the manufacturer's catalogue; their CSV headings can be renamed under Settings → Language like the others.
- **Choose the BOM's columns.** Settings → BOM lists the optional columns — material, processes, standard, manufacturer, series/type, subtype, order numbers — and an administrator ticks which the BOM shows, in the item panel and in both CSV exports. All are on after the update.

## [26.12.7]

**In short:** a fix for SolidWorks uploads, which could leave two copies of the same CAD file on an item.

Update as usual: run the new installer over the old one, or pull the new Docker images.

### Fixed
- **One CAD file per revision, whatever the case of its name.** SolidWorks names a part "…A.sldprt" when it is sent on its own and "…A.SLDPRT" when it goes with an assembly; the server took them for two files and kept both. Names are now compared without case, as Windows does.

## [26.12.6]

**In short:** a recycle bin — a deleted item, or a whole folder, can be brought back exactly for 30 days — and the 3D view now also takes STL and Draco-compressed models, for CAD programs that do not write a plain glTF.

Update as usual: run the new installer over the old one, or pull the new Docker images; the database is updated on start. The recycle bin is on after the update, with 30 days: deleted items keep their files on disk until the bin lets them go, so space is freed later than before. Set 0 days under Settings → Recycle bin to have deleting remove at once, as before.

![Settings → Recycle bin: how long items wait, and what is in the bin](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/settings-recycle-bin.png)

![Deleting asks to move the item to the recycle bin](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-delete-to-bin.png)

### Added
- **A recycle bin.** "Delete completely" now puts the item — and a folder's contents with it — into a recycle bin, from which an administrator restores it exactly, with its files, history and place in the structure, under Settings → Recycle bin. After 30 days (set there; 0 switches the bin off) the server deletes it for good. Only administrators see the bin, restore from it or change how long it keeps items.
- **The 3D view from an STL.** A CAD program that saves STL but not glTF can send it as the item's 3D model: the server turns it into the light file the viewer reads, with round faces shading round and sharp edges kept sharp. The SolidWorks add-in uses this from its next release. On a server with a list of allowed file types, add `.stl` to it.
- **Draco-compressed 3D models.** The 3D view also reads models compressed with Draco, as SolidWorks' Extended Reality export can write them for large assemblies; the decoder (about 250 kB) is fetched only when a model needs it.

## [26.12.1]

The first release numbered by date: year.month.day of the release. It follows 0.10.1.

**In short:** a model to turn in 3D right in the item panel, made light by the CAD add-on and shrunk again by the server, and milestones that split an assembly's work in My work into stages.

Update as usual: run the new installer over the old one, or pull the new Docker images; the database is updated on start. Two things to know: the 3D view needs [EasyPDM for FreeCAD 26.12.1](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/releases/tag/v26.12.1) or [EasyPDM for SolidCraft 26.12.1](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon/releases/tag/v26.12.1) and, with a list of allowed file types, `.glb` on it; and milestones are on after the update, so progress entries written before it belong to no milestone and an assembly starts again from 0 % until its current state is reported — switch milestones off under Settings → Milestones to keep one percentage per assembly.

![The model's picture with the "Turn in 3D" button](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-model-3d-button.png)

![The model turned in 3D in the preview box](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-model-3d.png)

![Settings → Appearance: the 3D view on or picture only](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/settings-appearance.png)

![My work with milestones: the steps of an assembly and entries per milestone](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-my-work-milestones.png)

![Settings → Milestones: the stages in order, with their translations](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/settings-milestones.png)

### Added
- **Turn a model in 3D.** An item sent from SolidCraft or FreeCAD gets a "Turn in 3D" button on its picture, with the file's size: the model loads in the preview box and turns, moves and zooms with the mouse, its edges drawn as in CAD. It is a light GLB the CAD add-on makes at upload next to the STEP, never the STEP itself, and it loads only when the button is clicked. Needs EasyPDM for FreeCAD 26.12.1 or EasyPDM for SolidCraft 26.12.1; on a server with a list of allowed file types, add `.glb` to it.
- **Smaller 3D files.** The server shrinks every uploaded 3D model once (16-bit positions, 8-bit normals) and sends it gzipped: a 111 kB file from SolidCraft travels as 37 kB.
- **Switch the 3D view off on a weak computer.** Settings → Appearance → 3D view: "Picture only" hides the button in this browser; the picture stays.
- **Milestones of an assembly's work.** Settings → Milestones (administrator) holds the stages every assembly goes through, in order — four to start from: Agreements, 3D model, 2D drawings, Documentation — named in the default documentation language with the other documentation languages as translations, reordered by dragging, and switched off as a whole if not wanted. My work names them in each project's main language. In My work the milestones show as steps on each assembly; an entry reports on the current milestone, and the assembly's overall progress is the mean over the milestones that apply (50 % of the first of four is 12.5 %). "Not applicable" skips a milestone for one assembly and moves on to the next; the done tick needs every applicable milestone at 100 % and accepted.

## [0.10.1]

**In short:** "My work" stays short with many assemblies, and shows which of them are done.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

![My work with the project's assemblies folded to one line each](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-my-work-folded.png)

![My work as the project's lead: a tick by the assembly once its 100 % entry is accepted](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-my-work-lead.png)

### Added
- **Done tick.** A green tick next to an assembly's name in "My work" shows the work on it is done: its latest entry says 100 % and the lead has accepted it. A newer entry takes the tick away until it is reviewed too.

### Changed
- **Folding in "My work".** Each assembly folds with the arrow to the left of its name down to one line with the progress bar, hiding its entries, reviews and the form for a new one. A button at the right of the project's name folds or unfolds all of the project's assemblies at once, and the browser remembers what was folded.
- **Larger project names in "My work",** so the project stands out above its assemblies.

## [0.10.0]

**In short:** who is involved in a project, on both sides. A project names its lead and the people taking part in the company, with their roles, and the people on the client's side with theirs; each assembly lists who of the team works on it and who leads that work, and a new "My work" page collects their progress entries for the lead to accept or comment on. The item and project panels are split into cards, and a client's second name lists its projects.

![My work: an assembly's progress entries, one accepted and one with the lead's remarks, and the form for a new one](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-my-work.png)

![My work as the project's lead: Accept and Remarks next to each entry](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-my-work-lead.png)

![A project's people in the company: the lead and the people taking part with their roles](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-project-team.png)

![An assembly's card of people working on it, the lead marked with a star](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-assembly-assignees.png)

![The project's order documents and, below them, the people on the client's side with their roles](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/using-project-people.png)

Update as usual: run the new installer over the old one, or pull the new Docker images. The database is updated by itself on the first start.

### Added
- **My work.** A new page in the main menu lists the projects you take part in (as their lead, on their team or assigned to an assembly) and, in each, the assemblies assigned to you, led by their number; clicking one opens it in its project. Under each assembly you add progress entries — what was done and how far along it is, in percent — one below the other, with a progress bar showing the latest. You can delete your latest entry for a while after adding it (15 minutes by default, set under Settings → Users) and only until it is reviewed. The project's lead sees every assembly of the project that has people on it, with everyone's entries, and accepts an entry or adds remarks with a comment; the author gets a notification.
- **People in the company on a project.** A project has a card for its side of the company: the project lead, picked among EasyPDM users, and the people taking part, each with a role (design, process planning…); one person can hold several roles. They are picked from the users who can see the project and the administrators. An administrator edits it; whoever loses access to the project leaves its team.
- **People working on an assembly.** An assembly in a project has a card listing who of the project's team works on it — any number of people, and a person can work on several assemblies — with a star for the one who leads the work. Only the project's lead in the company assigns them, and each person assigned gets a notification (it can be turned off under Settings → Notifications); people who leave the project's team are taken off its assemblies.
- **People on the client's side of a project.** A project has a section of its own, below the order documents, for the people on the client's side: the project lead and everyone else involved, each with a role (purchasing, acceptance, commissioning…) and an ⓘ that shows their phone, e-mail and position. They are picked from the same contacts as the lead (the client's own and those of the project's second name), and one person can be added several times with different roles. An administrator adds them, edits their roles and removes them; when the project's client or second name changes, the people who no longer belong are taken off.
- **Projects of a second name.** A client's second name now lists the projects filed under it, as the client lists its own, each with a jump to the project.

### Changed
- **Sections in the project panel.** The project panel is now a stack of cards like the item panel: the project's fields, the order documents (quote, order confirmation, other attachments) and the client verification overview each in a card of their own.

## [0.9.9]

**In short:** the item panel is split into cards, so its BOM, "Used in" and history stand apart, and all notifications can be deleted at once.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

### Added
- **Delete all notifications.** The notifications panel has a "Delete all" button next to "Mark all as read", so a long list no longer has to be cleared one by one. It asks once, in place: the first click turns it into a red "Really delete?", the second deletes your notifications (only yours).

### Changed
- **Sections in the item panel.** The item panel is now a stack of cards on the page background, like the sections of Settings: the fields, the BOM of an assembly, the attachments, "Used in" and the history each in a card of their own, instead of one long column.

## [0.9.8]

**In short:** the Docker images now run on ARM too (Raspberry Pi 4/5, ARM servers), and the Windows installer finds PostgreSQL installed outside `C:\Program Files`.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

### Fixed
- **Docker on ARM.** Both images on GHCR (`easypdm-api`, `easypdm-postgres`) were built for amd64 only, so a Raspberry Pi or another ARM machine could run EasyPDM only by building it itself, and updating it by pulling the new images (as Dockhand and similar dashboards do) failed. They are now published for linux/amd64 and linux/arm64. ([#9](https://github.com/pawelcel/EasyPDM/issues/9))
- **Windows installer: PostgreSQL not found.** The installer only looked in `C:\Program Files\PostgreSQL\<version>`, so a PostgreSQL installed into another folder or onto another drive was reported as missing. It now also checks the PostgreSQL installer's registry entries, the PostgreSQL Windows services and the folders on PATH, and when nothing is found it lets you choose `psql.exe` yourself before offering the download page. ([#10](https://github.com/pawelcel/EasyPDM/issues/10))

## [0.9.7]

**In short:** a documentation download is named after what it came from and the day, and its files are no longer sorted into a folder per item.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

### Changed
- **Name of the documentation ZIP.** "Download documentation" no longer saves every archive as `dokumentacja.zip`: it is named after the item it was downloaded from (number, name and revision, as in its CAD file names) or the project, followed by the date as year-month-day, e.g. `5(Assembly).A 2026-11-25.zip`, so several downloads do not get mixed up and sort by date.
- **All files on one level.** The archive no longer has a folder per item: every file is at its top, as the CAD add-ons already put the record name into their file names. Two attachments with the same name from different items are kept as `name.ext` and `name (2).ext`.

## [0.9.6]

**In short:** the BOM option of "Download documentation" now shows wherever the button is, not only in the item's panel.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

### Fixed
- **BOM missing from "Download documentation".** 0.9.5 added the BOM and the aggregated BOM to the dialog only when it was opened from the item's panel; the same button in the bar above the item list and above the project tree still showed the file types alone. All three now open the same dialog, with the BOM options for an assembly.

## [0.9.5]

**In short:** "Download documentation" on an assembly can now put its BOM into the ZIP as well.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

### Added
- **BOM in "Download documentation".** For an assembly the dialog now also offers the BOM and the aggregated BOM, the same CSV files as under the BOM list, packed into the ZIP next to the attachments. Both are unticked by default, and ticking only a BOM downloads just the CSV, without the attachments.

## [0.9.4]

**In short:** assembly drawings get a parts list. The server now hands the add-ons an assembly's direct components, numbered by their position in the structure in EasyPDM, with their drawing numbers, manufacturer, standard, order numbers and quantities, and [EasyPDM for FreeCAD 0.9.9](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/releases/tag/v0.9.9) draws them as a table above the processes table and sets the drawing's balloons to the same numbers.

![An assembly drawing in FreeCAD: balloons numbered from the parts list](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/drawing-sheet-parts-list.png)

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

### Added
- **Parts list for assembly drawings.** The title block data an add-on reads for a drawing now carries an assembly's parts list: its direct components with their number, drawing number, name translations, manufacturer, standard, order numbers 1 and 2 (the same properties as the BOM CSV export) and quantity. The number is the component's position in the assembly's structure in EasyPDM, so a list on the drawing follows the order set there. Five new labels for its headers (number, drawing number, manufacturer / standard, order number, quantity) can be changed under Settings → Language like the others. [EasyPDM for FreeCAD 0.9.9](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/releases/tag/v0.9.9) draws the list on the sheet and numbers the drawing's balloons from it.

## [0.9.3]

**In short:** a point release with one fix: Duplicate in the form for a new item from CAD now takes the name from the item it copies, not from the CAD file. Alongside it, [EasyPDM for FreeCAD 0.9.5](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/releases/tag/v0.9.5) opens each component of an assembly in FreeCAD while its form is filled in, so it can be measured, closes it again afterwards with the assembly back in front, and no longer leaves the windows opened for the components' pictures behind. The SolidCraft guide has moved to [the SolidCraft add-on's own wiki](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon/wiki).

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

### Fixed
- **Duplicate takes the name from the item it copies.** Creating an item from a CAD upload with Duplicate filled in the kind, material and the rest from the chosen item but left the name of the CAD file in the Name field. The name now comes from the chosen item too; the hint above the form still says which CAD file the form is for.

## [0.9.2]

**In short:** a point release with two fixes. The drawing preview in the item panel now shows "drawn by" and "approved by" as soon as an item is sent for review or released, instead of the PDF it had loaded before; and the "Add the types the CAD macros use" button in the allowed file types includes SolidCraft's `.sc`. Alongside it, [EasyPDM for FreeCAD 0.9.3](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/releases/tag/v0.9.3) keeps to the rules of FreeCAD's Addon Index, makes the sheet's SCALE field follow the page's scale and drops the fake bold that showed as doubled lettering in drawing PDFs.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

### Fixed
- **"Add the types the CAD macros use" left out SolidCraft.** The list in Settings → File storage → Allowed file types did not include `.sc`, the file the SolidCraft companion uploads as an item's CAD file, so a server limited with that button refused every SolidCraft upload. `.sc` is now on the list.
- **The drawing preview shows the signatures as soon as the item is sent for review or released.** The server writes "drawn by" and "approved by" into the drawing PDF at that moment, but under the same attachment, so the preview in the item panel kept showing the PDF it had loaded before, without them, until the page was reloaded, and a browser could keep the old copy longer still. The attachment list now gives each file a version that changes with its content, the preview puts it into the file's address and reloads, and attachment downloads tell the browser to check for a newer file first.

## [0.9.1]

**In short:** every CAD integration now has a repository and releases of its own: [SolidWorks](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon), [FreeCAD](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon) and [SolidCraft](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon). SolidWorks gets its first add-in, with an EasyPDM tab, a document panel and an Upload that refuses work built on outdated components. The server keeps the version stamp of files the SolidWorks macros copy into its storage, and the tag field of an item suggests the tags already in use. This release attaches only the server installers and the Inventor macros; take each CAD integration from its own release, below.

Update as usual: run the new installer over the old one, or pull the new Docker images. Nothing to change in the database by hand.

### Web app

- **The tag field suggests existing tags.** Clicking into an item's tag field lists the tags already in use (without the ones the item has), narrowing as you type; choosing one adds it at once. A new tag is still added by typing it and pressing Enter.

### SolidWorks: an add-in, released on its own

![The EasyPDM tab in SOLIDWORKS: Upload, Download, Lock and Log in/out](https://raw.githubusercontent.com/pawelcel/EasyPDM-SolidWorks-Addon/v0.9.0/docs/images/ribbon.png)

![SOLIDWORKS with the EasyPDM document panel in the Task Pane](https://raw.githubusercontent.com/pawelcel/EasyPDM-SolidWorks-Addon/v0.9.0/docs/images/panel-part.png)

[**EasyPDM for SolidWorks 0.9.0**](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon/releases/tag/v0.9.0), the first release from [its own repository](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon), with the add-in, the compiled macros and the drawing sheets. Installing step by step, with screenshots: [its wiki](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon/wiki).

- **An EasyPDM tab** in the CommandManager for parts, assemblies and drawings: Upload, Download, Lock and Log in/out.
- **A document panel** in the Task Pane: the item's record, name, revision, status and who holds the lock; for an assembly every component marked ✓ newest, ⚠ newer file in EasyPDM, • changed here or – not in EasyPDM yet.
- **Upload refuses work built on outdated files**: when a component has a newer file in EasyPDM, Upload lists them with who uploaded it and when.
- **Lock and Log in/out are one button each**, shown pressed while you hold the lock or are signed in.
- **Signing in through the browser** whenever the login is missing or expired, instead of a password typed into SolidWorks.
- **Fixed:** the macros of EasyPDM 0.9.0 lost their login after signing in through the browser; they kept sending an old cookie from an earlier password login.
- English, Polish and German, following SOLIDWORKS' own language.
- **This server release:** files the macros copy into EasyPDM's shared storage keep their version stamp, so the outdated-component check recognises them after SOLIDWORKS saves them again unchanged (`POST /api/items/{id}/attachments/register` takes `contentVersion`).

The SolidWorks macros are no longer attached to EasyPDM releases.

### FreeCAD: unchanged

![The EasyPDM workbench in FreeCAD: its menu, its toolbar and the document panel](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM-FreeCAD-Addon/images/workbench.png)

[**EasyPDM for FreeCAD 0.9.0**](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/releases/tag/v0.9.0) stays current and works with EasyPDM 0.9.1. Install or update it through FreeCAD's Addon Manager; where everything is: [its wiki](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/wiki).

### SolidCraft: released on its own

![SolidCraft's Plugins menu with EasyPDM's Upload, Download, Log in and Log out](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/solidcraft-plugins-menu.png)

[**EasyPDM for SolidCraft 0.9.0**](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon/releases/tag/v0.9.0), from [its own repository](https://github.com/pawelcel/EasyPDM-SolidCraft-Addon): the same plugin and companion as attached to EasyPDM 0.9.0, nothing to reinstall if you have it. The companion zips are no longer attached to EasyPDM releases. Installing step by step: [SolidCraft](https://github.com/pawelcel/EasyPDM/wiki/SolidCraft) on the wiki.

### Inventor

- **Fixed:** signing in through the browser left the Inventor macros logged out, for the same reason as the SolidWorks macros; they now talk to the server the same way. Log in on a server before 0.9 now says the server is too old, instead of reporting a failed login.

## [0.9.0]

**In short:** EasyPDM moves into the CAD programs themselves. FreeCAD gets an EasyPDM workbench, now in its own repository and released on its own ([EasyPDM for FreeCAD 0.9.0](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/releases/tag/v0.9.0)), with a document panel that shows which components of an assembly are outdated and an Upload that refuses work built on them. SolidCraft gets Upload, Download, Log in and Log out in its Plugins menu, with assemblies of linked designs. Programs sign in by approving it in the browser instead of typing a password, and the server now remembers every CAD file version an item has had. SolidWorks gets an add-in, released on its own too ([EasyPDM for SolidWorks 0.9.0](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon/releases/tag/v0.9.0)): an EasyPDM tab and the same document panel and outdated-component check as FreeCAD.

![FreeCAD with the EasyPDM workbench: its menu, its toolbar and the document panel](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM-FreeCAD-Addon/images/workbench.png)

![The FreeCAD document panel for an assembly: one component has a newer file in EasyPDM, and Upload would refuse it](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM-FreeCAD-Addon/images/panel-assembly.png)

![SolidCraft's Plugins menu and ribbon with EasyPDM's Upload, Download, Log in and Log out](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/solidcraft-plugins-menu.png)

![SolidWorks with the EasyPDM tab and the document panel in the Task Pane](https://raw.githubusercontent.com/pawelcel/EasyPDM-SolidWorks-Addon/v0.9.0/docs/images/panel-part.png)

![Signing a CAD program in by approving it in the browser, with the same code as the program shows](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/device-login.png)

The FreeCAD add-on is released on its own: [EasyPDM for FreeCAD 0.9.0](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/releases/tag/v0.9.0), with [a wiki showing where everything is](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/wiki). SolidCraft, installed step by step: [SolidCraft](https://github.com/pawelcel/EasyPDM/wiki/SolidCraft) on the wiki (the companion it needs is the `EasyPDM_SolidCraft_Companion` zip below); the other integrations: [CAD Integrations](https://github.com/pawelcel/EasyPDM/wiki/CAD-Integrations). The SolidWorks add-in and its compiled macros come from [EasyPDM for SolidWorks 0.9.0](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon/releases/tag/v0.9.0); the SolidWorks sheet formats and drawing templates (A3, A2, A1) are no longer attached to a release: take them from [templates](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon/tree/v0.9.0/templates) at that version.

### Added
- **SolidCraft integration: Upload, Download, Log in and Log out in SolidCraft's Plugins menu.** Needs SolidCraft 0.43 or later (0.42 cannot grant a plugin the file access Upload needs). SolidCraft plugins run without network access, so the integration has two parts: an EasyPDM plugin that prepares each action in an outbox folder in Documents (the design as `.sc`, a STEP and a request), and the new EasyPDM companion program on the same computer, which talks to the server the way the FreeCAD and SolidWorks macros do. A new design's item is created or picked in the browser through the same ticket flow; after its first upload the design remembers its item, and SolidCraft's part number and revision show the EasyPDM record name and revision. A released item gets a new revision only with a comment. The design goes up as `<record name>.<revision>.sc` with its STEP, a preview image and the mass. Download picks an item in the browser, saves its current `.sc` in Documents/EasyPDM/designs with the item link written in, and opens it in the running SolidCraft when its control channel is on (Preferences > Assistant > Let AI agents connect). `easypdm-companion setup-solidcraft` prepares the plugin for the computer and `easypdm-companion autostart` starts the companion in the background at login, without a console window, reporting each outcome as a desktop notification; releases carry the companion for Windows and Linux as one self-contained program with the plugin package beside it. SolidCraft has no drawing workspace yet, so there is no title block or drawing PDF for it.
- **SolidCraft uploads and downloads show in the web app's transfer panel**, file by file and as the assembly's tree, as FreeCAD's and SolidWorks' do.
- **SolidCraft previews with a transparent background, and the browser brought to the front.** The companion cuts the viewport's gradient out of SolidCraft's preview, so the item looks as one uploaded from FreeCAD on a light or dark theme; and when it hands a request to an EasyPDM tab already open, or opens one in a browser that is running, it brings the browser window up (KWin on KDE, also under Wayland; wmctrl or xdotool under X11; the window API on Windows).
- **SolidCraft assemblies made of linked designs.** Uploading an assembly first sends each design it links to as an item of its own — a new one is created or picked in the browser as a component, a released one is used as it is — then the assembly, whose BOM gets SolidCraft's quantities. The uploaded copy points at its components under their EasyPDM names, so Download brings the assembly and its linked designs into one folder and the links resolve, also when a component has moved on to a newer revision. Uploading the assembly again finds its components without the browser. Components inside a single design are not split into items.
- **FreeCAD add-on: an EasyPDM workbench, in its own repository.** Installed from [pawelcel/EasyPDM-FreeCAD-Addon](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon) (Addon Manager custom repository, or the zip in [its 0.9.0 release](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon/releases/tag/v0.9.0)); its own changelog lists the details. Upload, Download, Log in and Log out from the EasyPDM workbench's menu and toolbar, and optionally from a menu in every workbench (off by default, as FreeCAD's Addon Index asks). EasyPDM for FreeCAD now lives and is released in [pawelcel/EasyPDM-FreeCAD-Addon](https://github.com/pawelcel/EasyPDM-FreeCAD-Addon): add it under Edit → Preferences → Addon Manager → Custom repositories and install it from the Addon Manager. Its Upload and Download are the FreeCAD macros, unchanged; the macro files are no longer attached to EasyPDM releases, and running them on their own is no longer a supported way to install. Log in approves the sign-in in the browser (a password login is kept for servers older than 0.9). Menu texts follow FreeCAD's language (English, Polish, German).
- **SolidWorks: an add-in with an EasyPDM tab**, released on its own as [EasyPDM for SolidWorks 0.9.0](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon/releases/tag/v0.9.0) from [its own repository](https://github.com/pawelcel/EasyPDM-SolidWorks-Addon): Upload, Download, Lock and Log in/out on an EasyPDM tab in the CommandManager, and a document panel in the Task Pane with the item's record, revision, status and lock and, for an assembly, which components are outdated, with an Upload that refuses work built on them, as in FreeCAD. Log in is approved in the browser (`LoginInBrowser` in the Upload macro), so the password never passes through SolidWorks. Without the add-in, the same commands can be put on toolbar buttons from the macros (Tools → Customize → Commands → Macro).
- **Inventor: log in through the browser.** The Inventor Upload macro has the same `LoginInBrowser` procedure as the SolidWorks one, so Inventor can sign in without the password passing through it.
- **A link straight to an item.** `/?item=<id>` opens that item in the whole-database view, also after the login screen; the FreeCAD add-on's "Open in browser" uses it.
- **Programs sign in by approval in the browser instead of a password.** A program asks the server for a sign-in, opens EasyPDM in the browser, and the logged-in person sees which program asks and a code and allows or refuses it; the program then gets its own macro token, listed and revocable under Settings → Users like any macro login. The password never passes through the program. The EasyPDM companion uses it today; the FreeCAD and SolidWorks add-ins are meant to as well.
- **The server knows every CAD file version an item has had.** Each CAD file upload is recorded, also when a later upload of the same revision replaces the file, and `POST /api/items/cad-versions` tells a CAD program whether its local copy of a component is the current file, an older one (with who uploaded the newer one and when) or one the server has never seen. CAD programs can stamp the file they send (`contentVersion`), so a file saved again unchanged is still recognised; files without a stamp are recognised by their content. The FreeCAD add-on uses it to show which components of an assembly are outdated and to refuse uploading work built on them.

### Fixed
- **The browser no longer shows the previous version after the server is updated.** The page was sent without caching rules, so browsers kept the old one for hours on their own reckoning (seen as an "Open in browser" link from a CAD program landing on the start screen). The page is now checked on every load, while the bundle files, whose names change with every build, are kept for good.

## [0.8.2]

**In short:** SolidWorks gets the same EasyPDM drawing sheet as FreeCAD — A3, A2 and A1 formats with the title block, processes and revision tables and the company logo filled in on upload. "Drawn by" and "approved by" now come from the server: whoever sends a drawing for review and whoever releases it are written into its PDF at that moment, for FreeCAD and SolidWorks alike. An administrator can limit which file types the server accepts and how large each may be, and an item's History shows who changed its name, properties and tags. Drawing sheets are complete for FreeCAD and SolidWorks; there is no Inventor version for now.

![SolidWorks drawing with the EasyPDM title block: processes table, company logo, and "drawn by" / "approved by" stamped by the server](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/solidworks-sheet-title-block.png)

![The whole EasyPDM A3 sheet in SolidWorks, with the revision table in the top-right corner](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/solidworks-sheet-a3.png)

### Added
- **Drawing sheets with a title block filled in from EasyPDM, in SolidWorks.** A one-time setup macro, EasyPDMSheetFormat, draws the EasyPDM A3, A2 or A1 sheet format — the same frame, grid references and title block as in FreeCAD — and saves it as a sheet format and a drawing template. The SolidWorks Upload macro then fills in the title block of a drawing that uses it before saving and sending it: drawn by and approved by with dates, name with translations, drawing number, revision, material, mass, company, labels in the project's main language, a processes table above the title block, a revision table in the top-right corner and the company logo. Running Upload again replaces its own tables and logo and leaves the rest of the drawing alone. The finished sheet formats and drawing templates (A3, A2, A1) are attached to the release, so the setup macro is optional. That makes drawing sheets complete for FreeCAD and SolidWorks; there will be no Inventor version for now, as there is no Inventor licence to develop and test it on.
- **Sending an item for review writes "drawn by" into its drawing PDF, and releasing it writes "approved by".** Drawn by is whoever sends the current revision for review — the person who finished the drawing answers for it, not whoever exported it first — and approved by whoever releases it, each with the date of that moment. Neither is known when the drawing is uploaded, and a released item cannot be uploaded again, so the server writes them into the item's PDF at the status change, components moved along with an assembly included; the FreeCAD and SolidWorks Upload macros no longer fill in drawn by. Only a PDF the Upload macro exported from an EasyPDM A3, A2 or A1 sheet is touched (the macros now mark it as such); the stamped PDF replaces the original, whatever the fields showed is painted over, and any other PDF is left as it is. A PDF that cannot be stamped does not stop the status change.
- **Allowed file types, each with its own size limit.** Settings → File storage → Allowed file types lets an administrator list the extensions the server accepts, each with a limit in MB or none; with an empty list every file is accepted as before. Any other type is refused, and so is a file over its type's limit, in every place that stores a file — CAD macro uploads, attachments, project and client documents — and an oversized upload is stopped before it is written to disk. A button adds the types the CAD macros send, and the page warns when one of them is missing. The backup restore is not limited.
- **An item's History now shows who changed its name, properties and tags, with the value before and after.** Each write and its history row go in one statement or one transaction, so neither lands without the other. Only a real change is recorded: properties are compared as `jsonb` (1.50 equals 1.5), so the mass and material a CAD macro sends on every save add nothing, and the price signature the server stamps (`priceBy`) is not a change of its own. Re-adding a tag the item has, removing one it lacks, removing a missing property or renaming to the same name add nothing either. An administrator deleting a tag from the whole database (Settings) leaves a "tag removed" line on every item that had it. Long values are cut at 60 characters in the panel. Properties appear under the names the item form uses (Material, Kind, Processes…), processes as what was added, changed or removed, and name translations as language codes with the names.

### Changed
- **The FORMAT field of the drawing title block lines up with the logo square above it and shows the sheet size larger.** Its left edge moved 1 mm right, in line with the logo's, and "A3" / "A2" / "A1" is set at 5 mm instead of 3.5 so it fills the field; the REVISION field beside it is 1 mm wider. Applies to the FreeCAD templates and the SolidWorks sheet format alike; an existing drawing picks it up when FreeCAD Upload or Download refreshes its sheet, a SolidWorks sheet format when EasyPDMSheetFormat is run again.
- **Settings → File storage is split into separate panels.** Location, allowed file types, backup and restore, automatic backup and the danger zone each get their own panel instead of one long box, and the danger zone has a red outline; its description now names every category it can clear, processes and company included.

### Fixed
- **Uploading a part or assembly from SolidWorks or Inventor no longer replaces the drawing PDF.** The macros asked whether to export a PDF for a part or assembly too, and a yes saved a picture of the 3D view into the item's PDF slot — the one that holds the drawing. A PDF is now exported only when a drawing is uploaded; the question is gone for parts and assemblies, and a PDF ticked in the browser form for them is skipped.
- **The start-up migration lock is released by hand.** `pg_advisory_lock` belongs to the database session, and a pooled connection keeps its session when it is closed: Npgsql resets it only when that connection is next rented. The lock therefore stayed held on an idle pooled connection, and the next start in the same process (or a second instance beside a running one) waited on it until the command timeout and failed.

### Security
- **Browser sessions are stored as a SHA-256 of their token, like CAD macro tokens.** The `sessions` table held the cookie's token as it is, so anyone who could read the table — a backup copy, read-only database access, a dump — could sign in as every logged-in user. Migration 073 hashes existing sessions in place, so nobody is signed out.

## [0.8.1]

![The EasyPDM title block in FreeCAD, filled in from EasyPDM: name with translations, processes, people and dates, company logo](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM/images/drawing-sheet-title-block.png)

### Added
- **Drawing sheets with a title block filled in from EasyPDM, in FreeCAD.** New EasyPDM sheets in A3, A2 and A1 landscape (ISO 5457 frame with grid references, the same title block on each) show drawn by and approved by with dates for the current revision, the name with its translations in multilingual projects, drawing number, revision, material, mass, company name and logo, scale and sheet number, a processes table above the title block and a revision table in the top-right corner. The FreeCAD Upload macro fills it in before saving and sending, so the CAD file and the PDF in EasyPDM carry the current title block, and for a document's ordinary TechDraw page asks on every upload whether to put the sheet on it (its views stay); the Download macro refreshes it after opening, which is how the approval reaches a drawing sent before release. Labels follow the project's main language and can be changed under Settings → Language → Labels in documents, in a new Drawing title block group. An empty sheet can be inserted by hand in TechDraw (the templates are attached to the release), and custom templates work when their fields use the same pdm_* names.
- **The item panel shows who did what, not only when.** A CAD file, drawing, PDF, STEP or other attachment shows who uploaded it next to its date and size, each revision comment shows who opened the revision and when, and the price shows who entered it ("Price entered on: 2026-11-12 by Anna Nowak"). Names are first and last name, or the display name on accounts that do not have them yet. Files sent before this update get their uploader from the item's history; the price gets a name the next time it is changed. The item's History list uses first and last name too, instead of the display name.

## [0.8]

_0.8 will get point releases (0.8.x) as drawing sheets — title block templates filled in from EasyPDM — are created._

**In short:** 0.8 is a development release that lays the groundwork for drawing title blocks filled in from EasyPDM. It adds:

- **Processes** — a catalog of what is done to a part or assembly (cutting, bending, welding, hardening, painting…), picked per item and shown in the BOM and its CSV exports.
- **Documentation in several languages** — company documentation languages, a main language per project, multilingual projects, and translated item names, processes and BOM headers.
- **Title block data** — users' first and last names, a Company page with name and logo, and document labels translated per language.
- **Administrator control** — optional admin-only releasing and admin-only catalog editing, tag management across the whole database, and revocable login tokens for CAD macros.
- **Safety and reliability** — assembly structure locked outside In progress, names locked once a CAD file uses them, backups and restores that work across servers and large storage, and stronger password rules.

Details of every change follow.

### Added
- **CAD macros log in with their own revocable token.** Each macro login (FreeCAD, SolidWorks, Inventor) now gets a separate token instead of a browser session; Settings → Users lists the logged-in macros with when each was last used and can sign out any of them, and changing a user's password signs out all their macros. Opening the browser from a macro starts its own browser session. The updated macros fall back to the old login on a server older than 0.8, and older macros keep working with this server.
- **Items in progress get translations for processes picked before 0.8.** An update migration adds the catalog's translations to their processes; released items are left as they were.
- **A process picked in an item can be refreshed from the catalog.** When the catalog has a newer description or new translations, a refresh button appears next to the process in an item that is In progress; released items keep their specification.
- **Processes: a catalog of what is done to a part or assembly, picked in manufactured items.** A new Processes menu holds the company's processes — laser cutting, bending, welding, hardening — each with a description and whether it applies to parts, assemblies or both. The same name can appear several times with different descriptions, e.g. hardening to 50 HRC and induction hardening. A manufactured part or assembly picks any number of them, or none: click the field to choose from the list or type to narrow it by name and description, and the picks are listed under the field with their descriptions, each with an × to remove it. The item keeps the name and description it picked, so a released item keeps its specification when the catalog changes. They can be picked already when creating an item, appear as a column in the BOM and in both CSV exports, and the catalog has its own category when clearing the database in Settings. The Processes view can be filtered by text and by whether a process applies to parts or assemblies.
- **Documentation languages, separate from the interface language.** Settings → Language lists the languages the company documents in, each with a full name and a code of up to three capital letters, and sets the default documentation language. It starts with English (default) and Polish; administrators edit the list, and a language still used in a project or holding a process's only name cannot be deleted.
- **Projects have a main language and can be multilingual.** The project properties pick the main documentation language — the default one for a new project — and, when the project is marked multilingual, the languages its documentation is written in. The add-item dialog names the project's language in its title, e.g. "Add item (Polish)".
- **Processes in every documentation language.** A button next to each process opens its translations: the default-language version on top and one other language at a time below, picked from a list that shows which are translated. The catalog shows processes in the default documentation language, switching with it, and marks those still without a translation; name fields suggest existing names in the same language.
- **An item shows its processes in its project's main language.** A process picked in a part or assembly keeps its name and description in every language, so the item panel, the BOM and both CSV exports follow the project's main language, while a released item still keeps the specification it was released with.
- **Part and assembly names can be translated.** A button left of the name field opens the name's translations, offering the project's languages in a multilingual project. When adding an item, the name field suggests names existing parts or assemblies have in the project's language, and picking one brings its translations along.
- **Company name and logo in the settings.** A new Settings → Company page, for administrators, holds the company name and a logo (PNG or JPEG, up to 2 MB) for the drawing title block the CAD macros will fill in; the logo is stored in the database, so every backup includes it, and clearing the database in Settings has it as a category of its own.
- **Users have a first and last name.** They are required for a new account and can be filled in on existing ones through a new edit button in Settings → Users, which marks accounts still missing them; the display name stays separate.
- **Tags can be deleted from the whole database.** Removing a tag from an item left the tag itself behind for good, in the suggestions and the Whole database filter, even when no item carried it any more. Settings → Tags, for administrators, lists every tag with how many items carry it, can show only the unused ones, and deletes a tag from all items at once, released ones included, after a confirmation that says how many items it is on.
- **An option to let only administrators change the catalogs.** Settings → Users has a second switch, off by default: when it is on, Materials, Processes, Manufacturers and Clients can be changed only by an administrator, while everyone still browses them and picks from them when describing items. The server refuses the change, not just the page, and every catalog view hides its editing controls from ordinary users.
- **An option to let only administrators release items.** Settings → Users has a new switch, off by default: when it is on, the "Released" status can be set only by an administrator, so an author sends an item for review and someone with the rights releases it. For other users the button is greyed out with an explanation, and the server refuses the change too, also when it comes from a CAD macro or with an assembly's components. Items already released stay released. Inspired by @research655 (Spark Robotic), who added this rule in their fork.

### Changed
- **A restore that reports database errors no longer replaces the files.** The database and the file storage could otherwise come from different moments; the errors are shown, and restoring again with "Replace files despite errors" ticked replaces them.
- **The whole database list shows the first 500 matching items.** A note asks to narrow the search or filters when more match, instead of loading every item at once; the CAD macros and pickers still get the full list.
- **New passwords must be at least 8 characters long.** It applies when creating an account and when changing a password; existing passwords, including the default admin/admin, keep working until changed.
- **An assembly's structure can only be changed while it is In progress.** Adding, detaching, reordering or changing the quantity of components of an assembly in review, released or cancelled is refused, like its name and properties; setting it back to In progress starts a new revision. A released item can still be added as a component of an assembly in progress.
- **Server error messages are in English.** Messages returned by the server — shown in the web application and in the CAD macros — and the server logs were in Polish whatever the interface language; they are now in English everywhere.
- **A new project's main language is chosen when creating it.** The New project dialog has the language list, preset to the default documentation language, so the first items are described in the right language without a trip to the project properties.
- **BOM CSV column headers follow the project's main language and can be translated in the settings.** They were always Polish; the export now takes them from a new Labels in documents section under Settings → Language, with built-in Polish, English and German that an administrator can change, and any other documentation language can be given its own (English until then). The columns and their order are unchanged.
- **Assemblies have an Additional information field, like parts, instead of the key-value list.** The list of free keys and values left it unclear what to put there. Every assembly kind now shows Mass and Additional information; the key-value list appears only on an assembly that already has keys typed into it, so nothing entered before is hidden.
- **Several tags can be picked at once in the whole-database search.** The tag filter took only one; it now keeps the list open for ticking more, and shows the items that carry all the ticked tags, the same way the other filters narrow the list. Saved filters with a single tag still load.
- **An item's name can no longer be changed once it has a file in a dedicated slot**, just like its kind. The name is part of the CAD file's name, e.g. `C0005(plate).A.sldprt`, so a new name would no longer match the file on disk or what the CAD macros look for. The field is greyed out with an explanation, and the server refuses the change. Items created without the name in their record name, e.g. `C0005.A.sldprt`, can still be renamed.

### Fixed
- **Backups of large file storage work.** The backup and the documentation download were built in memory, so storage over about 2 GB failed and smaller ones took as much RAM as they weighed; both are now written to a temporary file and streamed.
- **Searching the whole database matches values, not property names.** Typing a word such as "name" or "rodzaj" returned almost every item, because the search looked through the raw property text including its keys.
- **Changing a password signs out the account's other sessions.** A password changed by the user keeps only the session it was changed from, and one set by an administrator signs the user out everywhere, so a session taken over earlier stops working.
- **Failed logins no longer add up over months.** Ten mistyped passwords spread over a long time locked the account like ten tries in a minute; the count now restarts after a quiet period.
- **An item can no longer be added under an assembly in a project the user cannot access.** Creating an item without a project but with a parent skipped the check on the parent's project.
- **Clearing the projects also removes tags no item uses.** They stayed in the suggestions and the search filter of an empty database.
- **Restoring a backup works in Docker and native installs.** It logged in to the database as `postgres` without a password, a role those deployments do not have; it now uses the application's own database account, and a backup from another installation, owned by a different role, restores cleanly.
- **A restored backup from an older version works without a restart.** The database is brought up to date right after restoring instead of at the next start, which left the program failing on missing columns until then.
- **Files open after restoring a backup on a different server.** The backup now records where its file storage was, and restoring points every file at this server's storage, so files no longer return "not found" when the storage folder differs; older backups are matched file by file.
- **Moving the file storage keeps project documents and client verification files.** Order documents (quotes, confirmations) and files attached to client verifications were left pointing at the old, deleted location after moving the storage in Settings.
- **A tag with a slash in its name can be removed from an item.** Removing a tag such as `a/b` did nothing, because the slash arrived encoded in the address and matched no tag; it is now removed like any other.
- **A link straight to an administrator's settings page opens that page.** Opening or refreshing an address such as `?view=settings&section=users` sent an administrator to Appearance, because the page checked the rights before it knew who was logged in. Ordinary users are still sent to Appearance.

## [0.7.3]

### Fixed
- **The FreeCAD macro always uploads over HTTP, so a server on another machine works.** It asked the server where its storage was and took that path for a shared disk. With FreeCAD on Windows and the server in Docker it created the folder locally and copied the file there, so the upload ended in an error, and sending the same revision again reported success with nothing sent. Earlier revisions stay as before, and a repeated upload still replaces only its own revision.
- **A failed upload of the main file no longer leaves the progress panel spinning.** The FreeCAD macro stopped with the error only in the Report View, while the panel kept showing the file as being sent and no report reached the notifications. The file is now marked red, the run closes with its report, and a window in FreeCAD, brought to the front, says what went wrong.
- **Dates follow the language of the interface.** They were always in the Polish format, also in English and German.

## [0.7.2]

### Added
- **The FreeCAD macro names the part's solid after the PDM item, without the revision**, e.g. `1(Cube)` in `1(Cube).A.FCStd`. An assembly lists object labels, not file names, when a component is inserted, so every part used to show up as "Body". The single final solid is renamed, or the outermost App::Part container holding it; a part with several solids and assemblies are left as they are.
- **The FreeCAD macro names an assembly's links after their components in the PDM**, e.g. `2(Plate 1)` instead of `Body001`. A link keeps the label it got when it was inserted, so the assembly tree still read "Body", "Body001"… after its parts had been renamed. Links are renamed each time the assembly is sent, also one already in the PDM; a second copy of a part gets FreeCAD's own suffix, and links to files outside the PDM are left alone.

### Changed
- **In an item's attachments the 3D (STEP) slot sits under the CAD files and the PDF slot under the drawings**, so each export stands under what it is made from. They were the other way round.
- **The list of items to pick when a CAD macro asks for one is ordered by number, newest first.** It came sorted by name alone, so the numbers jumped about and the order looked random. Applies to downloading, and to attaching to or duplicating an existing item on upload.

### Fixed
- **The main assembly's form opens in the same browser tab as its components'.** Its components' forms already went to the tab left open by the first of them, but the main document, sent last, always opened a new tab, so every assembly upload ended with a second tab just for its own form. The main document now goes to that tab too and opens one only when no tab of this run is there to take it, as a single part still does. Applies to the FreeCAD, SolidWorks and Inventor macros.
- **The FreeCAD download macro's summary window comes to the front.** It opened while the browser, where the item had just been picked, was on top, and as a window of its own it stayed hidden behind it, so there was no telling whether the download had finished. FreeCAD is now brought forward first (through KWin on KDE, as the macro already does for the browser) and the summary opens over it; so do the error messages shown after the pick.

## [0.7.1]

### Added
- **The FreeCAD macro sends a part's material and mass to the PDM**, as the SolidWorks and Inventor macros already did. The material assigned in FreeCAD is filled in, locked, in the browser form and saved in the item after upload, together with the mass, computed as volume × the material's density since FreeCAD stores none. The material is sent only when all of the part's solids share it, the mass only when every solid has a material with a density, and FreeCAD's "Default" material counts as none. Assemblies are skipped.

### Fixed
- **Uploading a single part shows the progress panel too.** The panel on the right of the app appeared only when an assembly was sent; for a lone part or an assembly without components the macro never opened a list, so there was nothing to watch and no report in the notifications. A single upload now gets a one-line list that ticks off like any other, and the main document shows as in progress while it is being sent, also at the end of an assembly. Applies to the FreeCAD, SolidWorks and Inventor macros.

## [0.7]

### Added
- **Folders and files can be added as existing items, and shared like parts.** "Existing item" in the add dialog offered only parts and assemblies, so a folder or file taken out with "Remove from structure" stayed in the database with no way to use it again, and a datasheet could not sit in two folders. Under a folder or at the project root it now lists every folder and file in the database too; the same folder or file can stand in several places, and putting a folder into its own subfolder is refused. A folder brought back into a project brings its contents with it. Under an assembly the list stays parts and assemblies, as the BOM holds nothing else.
- **The Linux uninstaller asks whether to remove the database and data as well.** It used to leave them and print the commands to do it by hand. Now it asks up front — before anything is removed, default no — and removes the database, its role and everything in `/var/lib/easypdm` (files, backups, logs) only on a yes. A database not created under EasyPDM's own name gets an extra warning first, since something else may be using it. Without a terminal nothing is asked and the data stays; `sudo PDM_REMOVE_DATA=yes` removes it without asking.

### Changed
- **Re-sending an assembly also updates the components that are already in the PDM.** They used to be only attached to the structure, so changes made to them locally never reached the server, CAD file, STEP and PDF alike. Now "Yes" in the "Assembly detected" window also updates every component in work, and the main assembly when it is in work too: each CAD file replaces the same revision, and STEP and PDF are sent again as chosen — two checkboxes in that window in FreeCAD, two short questions in SolidWorks and Inventor. Released and under-review files are marked in the list and named in one information window instead of at the end of the run.
- **Assembly components sent from a CAD macro no longer ask where to put them.** The form for each new component offered a project and a parent, so a part could be filed anywhere and the BOM stopped matching the real assembly. Only the top-level item, sent last, is placed now; its components follow the tree from the CAD program and join its project when the macro attaches them. Applies to the FreeCAD, SolidWorks and Inventor macros.
- **The "Assembly detected" question in the CAD macros lists the files as a tree.** The main assembly comes first, its parts and sub-assemblies one level in, and a sub-assembly's parts one level further, with quantities above one shown, and a part used in several assemblies under each of them. It used to be a flat list in upload order, leaves first. Same layout as the progress panel in the browser.
- **A part used in several assemblies now appears under each of them in the progress panel**, instead of only under the first. It is still sent once, so all its rows tick off and strike through together, and the counter still counts files, not rows.
- **Finished assemblies fold up in the progress panel.** Once an assembly or sub-assembly and everything under it is in the PDM, its contents collapse into one line with a "+N" count, so the list keeps showing what is still in progress. A failure anywhere in a branch keeps it open. The arrow next to it opens or closes it by hand for the rest of the run.
- **The PDF and 3D attachment fields show when the file was uploaded and its size**, like CAD files already did. A new STEP or PDF replaces the old one under the same name, so without a date there was no way to tell whether an upload had actually replaced it.
- **Material group and subgroup fields list the existing ones as soon as you click in.** They still accept any new name, narrow the list as you type, and offer only the subgroups of the group you entered. A name that differs from an existing one only in capitals — `stal` next to `Stal` — gets a prompt to use the existing spelling, so the filter doesn't split into two groups.
- **The native Linux installer picks a free port, keeps it on update and only says it is running once it is.** The port used to be fixed at 5000: with something else already there — say EasyPDM in Docker on the same machine — the service died on start while the installer still announced it at `:5000`. A fresh install now takes the first free port from 5000, an update keeps the port the service already uses, and `sudo PDM_PORT=8080 ./install-easypdm-linux.sh` sets one explicitly. The address is printed only after EasyPDM itself has answered on it.
- **The native Linux installer and uninstaller speak your language**, picking Polish, German or English from the system settings like the Docker installer and the CAD macros; `sudo EASYPDM_LANG=en ./install-easypdm-linux.sh` forces one.
- **The Windows uninstaller says at the end that the database and files were kept**, naming the database and role to drop and the folder to delete if you want them gone too. It always kept them, but said nothing about it.

### Fixed
- **Dragging a row to a new place in the tree or the BOM no longer looks like it springs back.** The list only reordered once the server had answered, so at the moment of the drop the row was still in its old slot and the animation flew there, before the list jumped into the right order. The new order now shows the instant the row is dropped; if the server refuses the change, the list returns to the previous order with the error shown, as before.
- **"Remove from structure" removes only the place you clicked.** An item standing in several places in a project — say at the root and inside a folder — disappeared from all of them when removed from one, because removing it from a folder also took it out of the project. It now loses its project only when it stands nowhere else in it, so a wrongly placed copy can be removed without touching the right one. The same applies when removing several selected items at once, and to the × on a row in the tree, which now does exactly what "Remove from structure" does and is labelled so.
- **The file picker in "Add item → Other file" follows the app's language.** It was the browser's own control, so its "Browse… / No file selected" text came in the browser's language, e.g. Polish next to an English interface. It is now a regular button with the chosen file's name beside it.
- **The CAD macros no longer mistake an ordinary file name for a PDM item.** A file called `bracket2` was read as item #2 and attached to whatever item #2 was, because any letters before a number passed for a kind prefix. A file now counts as a PDM item only when its name is exactly that item's record name, such as `14(plate).A` or `C0005 (bracket).B`. This covers recognising assembly components and the main document in FreeCAD, and matching a drawing to its part in SolidWorks and Inventor.
- **Sending the same revision of a CAD file again replaces it instead of adding another copy.** Re-uploading revision A of a part while it was in work added a new `…A.FCStd` row each time, so the panel listed several identical files. With shared storage they all pointed at the same file on disk, so deleting one removed the file from under the others. A file with the same name, which means the same revision, now replaces the previous entry; earlier revisions stay. An update removes the duplicates already in the database and keeps the newest of each.
- **The FreeCAD macro's questions no longer open behind the FreeCAD window.** Uploading an item that already exists asks whether to export STEP and PDF; on KDE Wayland (seen on CachyOS) those questions could land underneath FreeCAD, so you had to dig for them. They, the new-revision window and the question about removed components now belong to the FreeCAD window and always stay on top of it.
- **The FreeCAD upload macro always saves the open documents at the end, however the run finishes.** It used to save only after a fully successful upload, and once only. After a cancel in the browser, a declined revision or an error halfway through, the parts already had their new names on disk while the assembly file still pointed at the old ones, until you pressed Ctrl+S yourself. A file that cannot be saved is now reported instead of skipped silently.
- **The project access list in Settings → Users no longer silently edits the first project.** The list said "Select a project…", yet the first project was already chosen behind it, so ticking a user granted them that project without saying which. Nothing is selected now, and the users stay greyed out until you pick a project.
- **The native Linux installer and the Windows installer no longer take over an existing `pdm` database.** They used the names `pdm` and `pdm_user` — the same as a development setup — so on a developer's machine they adopted that database and silently changed its role's password. A fresh install now creates its own database and role named `easypdm`; an update keeps whatever the installation already uses, so installations from 0.6 stay on their data. On Linux, updates also stopped generating a new database password on every run.
- **On Arch and CachyOS, the PostgreSQL the installer sets up no longer lets every local user in without a password.** It created the database cluster with a bare `initdb`, which allows any local user to connect as any role, the database superuser included. New clusters now require the system account locally and a password over the network, as Debian and Ubuntu do by default. A cluster created by an earlier version is left untouched; to tighten it, change `trust` in `/var/lib/postgres/data/pg_hba.conf` to `peer` for local and `scram-sha-256` for host lines and restart PostgreSQL.

## [0.6]

### Added
- **A list of every file being sent or fetched, ticking itself off as the macro works.** It sits on the right of the app: the file in progress spins, finished ones are struck through, a counter says "3 of 7" and the bar turns red if something fails. For an assembly the list follows its structure, with sub-assemblies and parts indented under the assembly they belong to; a part used in several places is listed once, under the first of them. Until now sending an assembly was a wait with nothing to look at. It works the same from SolidWorks, Inventor and FreeCAD, for uploads and downloads alike.
- **A transfer can be cancelled from the app.** The list's Cancel button asks first, then stops the rest of the upload or download. What has gone through stays — the macro stops before the next file, so the one on its way is finished rather than left half-written — a macro form waiting on screen goes away, and a downloaded assembly is not opened with parts missing.
- **Several items can be removed from the structure at once.** Select rows with Ctrl+click (the "Select multiple" button and its checkboxes are still there), then use "Remove selected from the structure", next to the existing delete. The items stay in the database and remain findable under "Whole database".
- **The app can call you back to the form.** When a form from the macro arrives while you are looking at another window, EasyPDM shows a desktop notification naming the component; clicking it switches to the tab. Permission is asked once, and declining changes nothing else.

### Changed
- **Sending an assembly no longer opens a browser tab per component, nor asks you to click OK before each one.** The macro hands each form to the tab you already have open. On an assembly with forty parts that used to mean forty clicks and forty tabs — the OK was never a confirmation, only a way around Windows letting just the first browser-open of a run take focus. If no browser is open, the macro falls back to opening one.
- **A finished run reports itself in the app's notifications instead of a window you had to click away in the CAD program.** That window opened behind the browser and waited for a click nobody could see. The report says how many files went up, which failed and which were skipped as already in the PDM, says so if the run was cancelled, and stays in the bell to be found later. One window remains on purpose: components already in the PDM with status "in review" or "released" are never updated by the macro, so a local change to one of them did not go up.
- **The browser tab is titled "EasyPDM — CAD item browser" in every language.** The CAD macros recognise the browser window by it, so it has to be one fixed value.
- **The Docker installer speaks your language.** `install-easypdm-docker.sh` now prints Polish, German or English according to the system language, and `EASYPDM_LANG=en` (or `pl`, `de`) forces one. Its closing note about the port appears only when a port other than 5000 was actually chosen — it used to claim on every install that 5000 had been taken.

### Fixed
- **Each part now gets a picture of itself, not of the assembly it came from.** The screenshot captured the active view, which while an assembly is being sent is the assembly; the macros now bring the right document forward for the capture and put the previous one back.
- **An assembly sent from CAD is no longer offered as a Part by default.** The "Add item" window preselected Part whatever was sent, so an assembly became a Part unless you noticed — and the macro then failed with "Nothing can be added to this item in the structure". The macros now say what the document is.
- **A downloaded FreeCAD assembly opens with its components attached.** All files land in one folder, but the assembly still pointed at the subfolders its parts had come from and opened with every link broken. The macro now repoints those links at the files next to it; a link to something that was not downloaded is left alone.
- **The macros' message windows no longer open hidden behind the browser.** In SolidWorks and Inventor they are now shown always-on-top.
- **FreeCAD no longer puts a "Waiting for the browser" window in front of the form.** It took focus straight back, so you had to click into the browser again, and then stayed on screen through the whole upload. FreeCAD now waits with a message in its status bar, as the SolidWorks and Inventor macros do; to stop a run, use Cancel in the app's progress list.
- **FreeCAD brings the browser to the front on Linux.** It used to open the tab in the background and only highlight the browser in the taskbar. On KDE this now works even when the browser is already running.
- **The delete confirmation no longer reads as though what you selected will survive.** It now says first that every selected item is deleted from the database, then what stays: components that were not selected only lose their link, while a folder's contents go with it.
- **"Whole database" shows the current state when you open it**, instead of keeping items deleted elsewhere until Refresh was pressed.

### Notes
- Progress reporting can never interrupt a transfer: with no connection, a restarted server or an older server, the upload or download runs exactly as before, just without the list.

## [0.5]

### Changed
- **The 3D preview is now a picture taken by the CAD macro, not a STEP rendered in your browser.** Opening an item used to download its STEP file, parse it with OpenCascade compiled to WebAssembly, tessellate every surface and compute the edges of every solid — all to produce a **still image**: there was never anything to rotate or drag. That work was repeated on every item, for every user, on top of a 7.6 MB WebAssembly binary each browser had to download and compile. It also did not scale with the STEP file's size but with the model's complexity, so a 40 kB part full of fillets could bring a machine to a crawl. The macros now save a PNG of the model at upload time and send it along; the browser just shows it. The published app is **7.8 MB smaller**.
- **The STEP file itself is unchanged** — still exported, still uploaded, still there to download. It simply no longer drives the display.
- **Deleting the STEP also deletes its picture.** The screenshot exists only to depict that model, so leaving it behind would fill the store with images nothing shows and nothing can trace back to a model.
- **The model picture is taken on a plain dark background**, so every item's preview looks the same regardless of what each person has their CAD viewport set to. Dark grey rather than black, because all three programs draw the model's edges in a dark colour and a black background would swallow the part's outline. SolidWorks and Inventor use the same grey; FreeCAD only accepts named backgrounds for a screenshot, so it writes a transparent one and the model sits on the panel behind it, which keeps the edges visible on a light and a dark theme alike. In Inventor the colour is an argument of the screenshot call, so nothing outside it is touched; in SolidWorks it is a system setting, so the macro saves the background mode and its three colours, switches them for the capture and puts them straight back — before the upload, and also when the export fails, so a bad run never leaves you working on the wrong background. The mode matters: with SolidWorks set to use the document's scene background, which is the common default, the colours are ignored entirely and the capture comes out on whatever the person happens to be working on.
- **A warning appears under the "export STEP" option for models over 10 MB.** That export runs in your CAD program before anything is sent, and at that size it can take minutes with the program busy throughout — worth knowing before confirming the window, not after.

### Fixed
- **Deleting an item completely now also removes its client-verification files.** Everything else it owns — the CAD file, the drawing, the PDF, the STEP, the preview picture and any ordinary attachment — was already deleted from storage, but files attached to a client verification were not: their rows vanished with the item while the files stayed behind, with nothing left to find them by.
- **Deleting a project now also removes the project's own attachments** (the offer and order files) from storage, for the same reason. Items are unaffected: deleting a project does not delete them, it only detaches them, so their files stay in use.

### Removed
- **STEP, IGES and STL files are no longer previewable in the browser**, in the item box or in the attachment preview window; they get a download button. Items uploaded before this version keep their STEP and show no preview until they are sent up again — there is no renderer left to fall back to, which is the point: keeping one would have meant keeping the 7.6 MB dependency for everybody.

## [0.4.3]

### Changed
- **The material now shows up in the "Add item" window**, filled in from the CAD document. Until now that field started empty, there was nothing to go on when filling it in, and the material from SolidWorks appeared on the item straight after the upload anyway — as if out of nowhere. The macros read it off the document before opening the browser and pass it along, so it is visible and deliberate from the start. Duplicating an existing item still copies that item's material: there the choice was made explicitly.
- **That material is shown but no longer editable there.** Right after the upload the macro writes the material onto the item from the document anyway, so anything picked in the "Add item" window was overwritten moments later — offering a choice that would not survive was the confusing part. The field now shows the CAD material greyed out, with a note saying where it came from; the deliberate change is made on the item once it exists, where the field works as before. A duplicate's material stays editable, because it was copied from an item someone picked.

### Fixed
- **A material coming from CAD is now added to the materials list when the item is created**, not only after the file has been uploaded. Creating an item carried the material through without registering it, so until the upload finished it was a name the list did not have — impossible to pick again or to filter by. Both paths now go through the same rule.

## [0.4.2]

### Added
- **The item's name can be left out of the record name.** Until now a record always read `C0001(plate)`, and that is the name the CAD macros give the file on disk. A new switch in Settings → Numbering drops the name, leaving `C0001` — useful where the number alone identifies the part and the name is long or still changing. Like the prefix and the padding, the choice is frozen on an item when it is created, so existing items keep the form their files already carry.
- **The SolidWorks and Inventor macros now write the item's name into a custom property**, `EasyPDM_Name`, alongside the link properties they already wrote. Drawing templates and title blocks can pull it — `$PRP:"EasyPDM_Name"` in SolidWorks, the iProperty of the same name in Inventor. This matters most with the name left out of the file name: the property is then the only place in the document where the name appears at all.
- **Mass and material now fill themselves in.** On upload the macros add two custom properties, `EasyPDM-Mass` and `EasyPDM_Material`, and read them back into the item's Mass and Material fields in EasyPDM. In SolidWorks neither holds a value but a SolidWorks expression — `"SW-Mass@@Default@<file name>"` and `"SW-Material@@Default@<file name>"`, quotes included, since without them SolidWorks never evaluates it — which the program resolves itself, so both keep up with the model. A value that comes back still looking like the expression is logged and dropped rather than sent. Inventor has no equivalent expression, so there the two properties hold a snapshot taken at upload time. Drawings are skipped, assemblies get no material (they have none of their own), and a value that is empty or not a plain number is logged and left alone rather than guessed at.
- **A material EasyPDM has never seen is added to the catalog automatically.** The macros read the material off the document, not from a list, so the catalog may not know it yet — without this the item would carry a material that could neither be picked again nor used as a filter. Only the name is created; group and subgroup stay empty for someone to fill in.

### Changed
- **Mass is now a field of every Part and Assembly**, not just a Purchased Part. It used to be a property of one kind only, and on an Assembly it fell through to the raw-properties editor — so the mass the macros now fill in landed somewhere nobody looks. It sits above the kind-specific fields, since it is the one property they all share, and changing an item's kind no longer clears it.
- Zero padding now stands on its own in Settings → Numbering, instead of sitting inside the prefix list where it read as if it belonged to one of the kinds.
- **The project selector is three times wider.** A project name of any real length was cut off, and the client and Name 2 that follow it made that worse. It keeps its old width on a narrow window, where a wider field would have run off the screen.

### Fixed
- **The digit count in Settings → Numbering could not be typed into**, only nudged with the arrows. It was clamped on every keystroke, so clearing the field snapped it straight back to the default and there was no way to get a new value in. It now holds what you type and clamps when you leave the field, and accepts whole numbers only.

## [0.4.1]

### Added
- **An Assembly can no longer get ahead of its own bill of materials.** Moving an Assembly to "In review" now requires every component one level below it to be at least in review, and moving it to "Released" requires every one of them to be released — because an assembly that is "done" while the parts it is made of are still being drawn is a promise nobody can keep. Only the direct children are checked: what sits deeper is guarded by the same rule applied to the sub-assembly when its own turn comes, so the message always names something visible on screen rather than a part five levels down that means nothing to whoever is looking.
- When components are not there yet, the status change is **offered rather than refused**: a window lists exactly which ones are behind and asks whether to move them along with the assembly. Declining changes nothing at all. Accepting moves the components first and the assembly second, in one transaction — a half-released bill of materials would be worse than not starting. Each component moved this way gets its own history entry and its author gets the same notification they would have had if someone had moved that part on its own.
- Two cases deliberately stop short of that offer. A **sub-assembly** that is behind has a bill of materials of its own, so it is named and left alone — walking it automatically would cascade changes nobody asked for. A component that is **cancelled, locked by someone else, or in a project the person has no access to** is named together with the reason and nothing is touched: bringing a cancelled part back into circulation is a decision, not a side effect of releasing an assembly.

- **The number format is now shown while you set it, not after.** Each prefix field in Settings -> Numbering carries a live example to its left, so typing "C" immediately shows `C0001` instead of leaving you to guess whether the letter is glued to the number or gets a separator.
- **Numbers can be zero-padded to a fixed width.** Switch padding on, set the digit count, and new numbers read `0001`, `0002`; switched off, everything behaves exactly as before. A number longer than the width is not truncated — it is a minimum, not a fixed-length format. Padding is frozen on an item when it is created, exactly like the prefix, and so applies only to items created after the change: the item's number is also the name its file carries on disk and as an attachment, and those cannot be rewritten after the fact. A database that has been running for a while will therefore hold a mix of `4` and `0005` — the same way it already holds items with and without a prefix.

### Changed
- **Correcting a Part's kind now corrects its prefix too** — as long as nothing has been uploaded to it yet. Picking "Manufactured" instead of "Purchased" used to leave the item stuck with the wrong letter forever, because the prefix is frozen when the item is created. It is frozen for a reason: the CAD macros build a file's name out of that number, so the file carries it on disk and in the database. The prefix therefore follows the kind only until something lands in one of the four dedicated slots — CAD file, drawing, PDF or 3D model. Ordinary attachments (a mill certificate, a photo) keep their own names and block nothing. Once a dedicated slot is filled the kind itself can no longer be changed: the buttons grey out and say why, because a kind that disagrees with the number would be worse than not being able to correct it. The number itself never changes either way.
- **The space between the number and the name is gone**: an item now reads `C0001(plate)` and its file is written as `C0001(plate).A.sldprt`. This is the same convention everywhere — the tree, the bill-of-materials exports, the folders inside a documentation ZIP and all three CAD macros. Files written before the change keep their space and are still recognized, because the macros' name matching never required one.

### Fixed
- **The CAD macros now name files the way the database does.** They built every file name from the bare number, so a Part whose kind had the prefix "C" was `C5` in EasyPDM but `5 (Name).A.sldprt` on disk — the prefix existed only in the database. All three macros now take the ready-made number from the server (prefix and padding included), for the CAD file, the STEP and the PDF alike, and their name-matching accepts both the new names and the ones they wrote before.
- Rows of buttons no longer spill outside their panel in English and German. Several rows — the kind of a Part/Assembly in the "Add item" window, the four statuses, the item and project toolbars, and the client header — were laid out without wrapping, which held as long as the labels were the short Polish ones. "Standard part", "Dokumentation herunterladen" or "Aus der Struktur entfernen" did not fit, and since the detail panel's width is dragged by the person using it, a narrow panel could push the buttons out of the frame in Polish too.

## [0.4]

### Added
- **Client verification** for released Parts/Assemblies. With a released item selected, a "Client verification" button in the toolbar opens a window holding the running record of what the client said: each entry has a result (Verified / Needs work), an optional comment and its own attachments (e.g. the confirmation e-mail). Entries accumulate — a round of remarks followed by an acceptance stays visible as history, with who added it and when. The latest result also shows as a marker next to the item in the project tree and as a section in its properties panel. Verification belongs to the pair (item, project), not to the item alone: the same Part used in two projects is accepted by two different clients, so each project keeps its own record and none of it shows up in "Whole database", where there is no project context. Each entry remembers the revision it applied to, so after a new revision is released the old acceptance stays visible but is clearly marked as no longer covering what the item is now.
- The project panel now carries a **client verification overview**: three tables, one per result — needs work first (that is what requires action), then in progress, then verified. Each row names the item, the revision the entry covered and when it was made, with an arrow that jumps straight to that item in the structure. Until now the only view of verification was per item, so answering "what is still with the client?" on a project of any size meant clicking through parts one by one.
- Client verification now raises **notifications**: one when the client comes back with remarks, another when they accept. They go to the item's author — verification only applies to released items, and a released item never has an owner, so the author is the only person the system can point at. Each type can be switched off separately in Settings, and an entry with no result picked ("in progress") deliberately stays silent: it records that something went out, not that anyone needs to act.
- **Order documents on a project**: a quote and an order confirmation each get their own highlighted slot in the project panel — the same shape as the CAD file slots on an item — plus a third, open category for everything else that arrives with a job (correspondence, the client's specifications, meeting notes). Both highlighted roles accept several files rather than replacing the previous one: a quote gets revised and re-sent, and the earlier version is worth keeping. Unlike "Whole database", which is deliberately open to every logged-in user, these are commercial terms — so both reading and uploading require access to the project itself.
- Each project attachment now shows when it was uploaded and by whom, under the file name. Nothing forces attachment names to be unique — and rightly so, since a revised quote is usually named exactly like the one before it — so two entries could look identical with no way to tell which was which.
- A project can now have a "Project lead" — a contact picked from the client's own contact list (either a contact belonging to the client directly, or one belonging to the specific Name 2 the project is linked to), shown right in the project's properties panel next to Client/Name 2.
### Changed
- The "Close project" button moved from the project's properties into the toolbar above the tree, next to the other project actions. It also stopped sending the whole project on every toggle — closing now touches that one flag through its own endpoint, so clicking it right after editing a field can no longer race that field's own save and quietly undo it.
- Updating an existing Windows installation no longer asks for the `postgres` superuser password, and no longer changes the `pdm_user` role's password. The installer reads the existing password out of the previous installation's `appsettings.Production.json` and leaves the role and database untouched — so anything else connecting to that database (backup scripts, pgAdmin with a saved password) keeps working across updates, and an update is now just "next, next" with no credentials to hunt down.
- The Windows installer refuses to install an older version over a newer one, explaining why instead of failing obscurely afterwards: database migrations only ever move forward, so an older build cannot read a schema that has already been migrated.

### Fixed
- "Delete completely" on an Assembly deleted its components along with it. A Part/Assembly is a first-class catalog entry (own number, revisions, history, attachments) that can be used in any other assembly, so deleting one assembly it happened to sit in must not take it down. Deletion now recurses **only through Folders** (a Folder owns its contents; an Assembly only *uses* its components), so removing an assembly deletes just that record and leaves every component in place, losing only that one BOM relation.
- The FreeCAD upload macro sent assemblies to the PDM still pointing at their components' pre-upload filenames, so downloading such an assembly again produced a wall of "Link broken". Three separate causes, all found from a live Report View log:
  - The copy into the PDM ran *before* the local Save As under the PDM name, so the file that reached the server was always the pre-rename one. The order is now reversed — the document is renamed (and every link pointing at it refreshed) first, and only the finished file is copied/uploaded.
  - A component opened only as a link dependency is loaded *partially* by FreeCAD, and a partially loaded document silently refuses to save ("Partial loaded document ... cannot be saved"), so the renamed file never actually appeared on disk. Such documents are now pulled in fully before saving, and a save that produces no file is reported instead of being counted as a success.
  - Links to an `App::VarSet` (shared parameters, which two documents often point at in both directions) were treated as assembly components — that fabricated a cycle in the BOM, which the backend then rightly rejected, and inflated component quantities. The tree walk now skips them.
- The project's Name/Description/date fields saved on every blur regardless of whether they'd actually changed, which could race a genuinely intended change made right after (e.g. picking a Project lead immediately after clicking away from another field) and silently revert it if the stale, unrelated save happened to finish second.
- A Part/Assembly shared as a component under an item in a *different* project (via "Add existing item") showed up in that project's tree as a leaf, with its own already-existing sub-components missing — `GET /api/projects/{id}/relations` filtered relations by the *parent's* `project_id`, which excluded the shared component's own children (their parent is the shared component itself, filed under its original project). Now walks the structure recursively from the project's own items, the same pattern already used for a single item's BOM.

## [0.3]

### Added
- Technical drawings are now handled properly instead of being confused with a rendered 3D-view PDF. FreeCAD detects an actual TechDraw drawing page in the document (activating it first if needed) and exports the PDF from that page instead of guessing from raw shapes. SolidWorks recognizes an open Drawing (.SLDDRW) and matches it to the Part/ Assembly it documents by reading its views' own references to already-linked models first, falling back to the item number in the drawing's filename only when that finds nothing — if the drawing's views point at more than one distinct item (e.g. an assembly drawing with a detail view of a single part), a browser window opens to pick the right one (with a Cancel button, and a clear message if none of the candidates could actually be found), with an "export PDF" option right there too. Either way it uploads as its own "Rysunki"/"Drawings" attachment — separate from, and accumulating alongside, the part's own CAD file (one drawing per revision) — and can optionally export/upload the drawing sheet itself as the item's PDF, upgrading it from a rendered 3D-view snapshot to a real print-quality drawing. Downloading a Part/Assembly now also fetches its current drawing (if any) and saves it next to the model file, without opening it. If the drawing documents a Part/Assembly that has never itself been uploaded to EasyPDM, the macro now offers to upload that Part/Assembly first (full flow, including picking its number/name/revision in the browser) and then continues straight into the drawing upload, instead of requiring a separate macro run on the part first. If the drawing instead documents SEVERAL distinct elements and only some of them are already in EasyPDM (e.g. an assembly drawing with an extra detail view of one of its own components that was never uploaded on its own), the upload is now blocked with a message listing what's missing, rather than silently  attaching the drawing to just the linked item(s) and leaving the rest untracked — this also catches a component whose local link is stale (the item it used to point at was since deleted from EasyPDM), which previously still counted as "linked" and let the upload through.
- Clients tab: hovering a client's row in the list now reveals a small "+" button next to its name — a shortcut to add another Name 2 to that client without going through the regular "Add client" dialog's search. The client's own name comes pre-filled and locked; only the new Name 2 needs typing. A Name 2's own detail panel now shows which client it belongs to right at the top, and its delete button moved out of the list (no more trash icon next to each Name 2 row) into the panel itself, in the same spot the client's own delete button already sits. Its confirmation dialog no longer says "Name 2" (a term with no meaning to most users) — just a plain "Delete?" naming the entry itself, with "No"/ "Delete" buttons.
- SolidWorks: uploading a document that has never been saved no longer just fails with "save it first" — the macro now asks whether to save it as a new item (name/revision picked in the browser, same as any other new upload) and, on confirmation, gives it its first location on disk itself once that's resolved, instead of requiring a manual Ctrl+S beforehand. If an assembly being uploaded contains several such never-saved (virtual) components, a single warning now lists all of them upfront — they still won't be uploaded (there's nothing to read them from), but at least it's no longer silent.
- A project can now optionally point at one specific Name 2 of its client (not just the client itself), picked right next to the Client field in the project's own form. The project selector dropdown and the project's own row at the top of its structure now show "Project (Client, Name 2)" instead of the item count in parentheses, which wasn't particularly useful there.
- A project can now be closed (and reopened) with a single button in its own properties. A closed project drops out of the project selector, "My projects", and the picker shown when adding a new item — but nothing about it actually changes: its items stay fully searchable through "Whole database", and the button flips it back open at any time. The project list everywhere is also now sorted by client name, then the client's Name 2, then the project's own name, instead of just alphabetically by project name.
- New CAD integration: `EasyPDM.Inventor/EasyPDMUpload.bas` and `EasyPDMDownload.bas`, VBA macros for Autodesk Inventor, ported from `EasyPDM.SolidWorks/` with the same browser-based upload/download flow, STEP/PDF export, and automatic assembly-tree detection, and PDM-link tracking via custom iProperties (`EasyPDM_LinkId`/`EasyPDM_LinkNumber`). Live-tested end to end on Autodesk Inventor 2027.1, including two install-specific COM automation quirks worth knowing about if this ever needs touching again — see `EasyPDM.Inventor/README.md`'s "Known risks" section: `PropertySet.Add` rejects a value passed as a bare variable (must be forced by-value, e.g. `value & ""`), and the `kFileBrowseIOMechanism` translator constant is `13059`, not a small number as its name might suggest.
- The "New item" dialog (both the plain web-UI one and the CAD-macro browser-ticket popup) now has an "Add to a project" checkbox, checked by default, next to the project picker — unchecking it creates the Part/Assembly in the database without assigning it to any project (same state as "Remove from structure" + detaching from a project: reachable only through "Whole database"). Meant for assembly components a CAD macro creates automatically while uploading: the macro attaches each new component to the parent assembly's BOM in a separate call regardless of the component's own project, so unchecking this for those avoids every one of them also cluttering some project's tree as an independent root item — they end up visible only as BOM entries under the assembly. Only shown for Part/Assembly (a project-less Folder wouldn't have anywhere to exist).

### Fixed
- `EasyPDM.SolidWorks/EasyPDMUpload.bas`/`EasyPDMDownload.bas` had Unix line endings (LF only) — SolidWorks' VBA "Import File" expects Windows-style CRLF and fails outright with "Input past end of file" on LF-only source, so these macro files failed to import at all. Content is otherwise unchanged.
- All three CAD macros (SolidWorks, Inventor, FreeCAD): uploading to an item already linked to PDM asked "export STEP?"/"export PDF?" before checking whether the item's status even allows the upload to proceed — a released item's own "create a new revision?" confirmation (or an under-review item's hard block) came AFTER those export questions, so answering them was wasted whenever the user then declined the revision or the upload turned out to be blocked. The export questions now come last, only once the status/revision check has actually passed.
- Item properties: the CAD and drawing attachment lists (each accumulates one entry per revision) now show the newest revision at the top, with a small visual gap before the older revisions below, instead of listing them in upload order (oldest first) with no distinction between the current file and its history.
- FreeCAD: declining to create new components while sending an assembly ("No" on the "N new components detected" prompt) used to drop the ENTIRE component tree, including components already linked to PDM that only needed a BOM relation, not a new upload. "No" now does what it always said it did — skips creating/uploading not-yet-linked components only; already-linked ones (regardless of their status) still get attached to the structure, matching the SolidWorks/Inventor macros' existing, correct behavior.
- The "pending request from a CAD macro" new-item dialog now shows which local file it's currently for (`Zapisywany plik: …`) — an assembly upload can pop this dialog once per newly-discovered component, and without a reminder of which file is currently open it was easy to lose track partway through picking the item kind.
- Every CAD macro's download flow (SolidWorks, Inventor, FreeCAD) now asks the server directly which attachment matches an item's current revision, instead of guessing it by parsing attachment filenames against the macros' own naming convention. Attachments now carry the item's revision number from the moment they're uploaded (`item_attachments.revision_number`); the old filename-parsing guess stays only as a fallback for attachments uploaded before this change. This closes the same category of bug fixed earlier in this release (a PDF export attachment being picked instead of the real CAD file) at the source, rather than only patching around it.
- Item responses now carry two more server-computed fields the CAD macros (and, for `isLocked`, the web frontend) previously each recomputed on their own: `sanitizedFileName`/`sanitizedName` (the Windows-illegal-character stripping every macro used to do independently before building a target filename, with a previously-diverging fallback for an empty name — now one shared implementation) and `isLocked` (the "does attaching a file to this item require a new revision" rule, now read from the server instead of re-derived from the raw status string in three separate macro files).
- FreeCAD: matching the active document against an already-existing PDM item (the "this file looks like it was already sent before" check on upload) no longer downloads the entire item table just to check one document — it now looks the parsed item number up directly, the same targeted endpoint SolidWorks/Inventor already use for their drawing-to-item matching. The assembly-tree scan (checking many components at once) still fetches the full list once and reuses it, since that stays cheaper than one request per component for a non-trivial assembly.
- SolidWorks: downloading an item whose name contains characters outside the Windows machine's current ANSI code page — e.g. Polish diacritics on a non-Polish system — could fail outright with "Bad file name or number", since VBA's legacy file I/O statements convert the path through that code page before touching disk. Local file writes for downloaded attachment bytes now go through ADODB.Stream instead, which handles the full Unicode filename correctly.
- SolidWorks: uploading a file whose PDM-derived name contains non-ASCII characters (e.g. Polish diacritics) sent that name mangled through the Windows machine's current ANSI code page inside the upload's multipart HTTP request, arriving at the server (which assumes UTF-8 throughout) as invalid byte sequences — visible as literal replacement characters wherever that file's name was shown afterward. It's now encoded as UTF-8 instead. Existing attachments already uploaded with a mangled name need re-uploading to pick up the fix.

## [0.2]

### Added
- Notifications: a bell icon (top right, next to your name) shows a scrollable list of events — an item you own waiting for review/released/reverted to "In progress", a new revision on your item, being assigned to or removed from a project, an assigned project being deleted, your password being changed by an admin, or (admins only) low disk space on the file storage. Each type can be turned off individually in Settings → Notifications, and each notification can be marked as read or deleted individually (an "X" button next to each one in the bell's dropdown).
- Item detail panel now shows a "Used in" section (right above History): every assembly that contains the item, directly or through a sub-assembly, across projects — with a button to jump straight to it. Scrollable, capped at 5 visible rows like History.
- Assemblies now have a kind of their own — Manufactured, Purchased or Client's — picked when creating one and changeable later, just like a Part's kind. Purchased and client assemblies are numbered with the prefix of the matching Part kind; only manufactured assemblies keep their own prefix (the existing "Assembly" one, now labelled accordingly in Settings → Numbering).
- Manufacturers can now have a two-level catalog of what they supply: Series/Types, and Subtypes within a series, added from one row (a series picker plus a subtype field plus Add) and listed in a filterable table below (Manufacturers tab). On a purchased item — Part or Assembly — the "Series/Type" and "Subtype" fields sit next to Manufacturer, always visible, side by side; each is simply disabled until the level above it is set (Series/Type needs a manufacturer, Subtype needs a series/type) and offers exactly the entries belonging to it, and changing a higher level clears the lower ones. In "Whole database" the kind filter now covers Parts and Assemblies together (choosing "Purchased" lists both), and the same Manufacturer → Series/Type → Subtype chain appears as dependent filters next to it.
- Client detail panel now lists the Projects assigned to that client (with a button to jump straight to each one), scoped to what the current user can actually see.
- A brand new, empty database now gets one sample project on first startup (an assembly with two parts in different statuses, forming a small BOM, plus a tag) — something to explore instead of a blank slate. A notification points it out and reminds you to clear it (Settings → File storage → Danger zone) before real use. Only ever created once, on a genuinely empty database.
- An assembly's BOM table (and both its CSV exports) now shows a "Norm" column, filled in from a Standard part's own Norm field.
- "Whole database" gained a "Clear filters" button next to the other filters — resets search, tag, and every filter dropdown in one click. Disabled when nothing is currently filtered.
- New item status, "Cancelled" — for a released Part/Assembly that turns out not to be needed. Selectable only from "Released", and reversible back to "In progress" (same revision bump + comment as coming back from "Released"). An assembly can't itself become "Released" while anything in its BOM — at any nesting depth — is cancelled; the attempt names the cancelled item(s) right in the status confirmation dialog. Cancelled items are always ownerless, same as released ones, and their icon in the tree/list turns red.
- The Client-supplied kind (Part or Assembly) now has a "Client" field, picked from the Clients catalog — previously there was no way to record which client a client-supplied item actually belongs to. Next to it, on the same line, "Name 2" — one of that client's second names/trade variants, offered only once a client is picked and cleared again if you change it. A client can now have any number of Name 2 entries instead of just one — so ten trade names for the same client no longer means ten disconnected "Client" catalog entries to pick from. The Clients tab's left-hand list now shows every client as a header row with its Name 2 entries indented underneath, and the "Add client" dialog is dynamic: its name field is a picker over existing clients, and typing/selecting one that already exists switches the dialog to adding that client a new Name 2 (confirmed with a single "OK") instead of creating a duplicate entry. Deleting a Name 2 is a one-click action right on its row in that list. Each Name 2 can now also have its own address, its own contacts, and its own files (e.g. different norms for "Bosch Rexroth" than for "Bosch Tabory"), all kept separate from the client's — its detail panel shows the client's own contacts and files read-only (inherited by every Name 2) above a second, fully editable section for the ones added directly under that Name 2.

### Changed
- Admins can now bypass another user's item lock for three actions: changing its status, taking over the lock (locking it to themselves), and releasing it — useful when a coworker is away and their in-progress item needs to move forward. Editing properties still requires actually being the owner.
- Deleting a project no longer deletes its Parts/Assemblies. It now only removes the project itself — the items become project-less (same state as "Remove from structure"), still fully intact with their files, attachments, tags, history, and BOM relations, reachable through "Whole database". This also protects items shared into another project's BOM: deleting the owning project used to silently remove that shared item from the other project's BOM too — it no longer does.

### Fixed
- Switching a Part or Assembly's kind (e.g. Purchased → Standard) didn't clear the fields that belonged only to the old kind — a Manufacturer typed in under "Purchased" stayed in the item's data even after switching away, invisible in the UI but still turning up in "Whole database" search. Now cleared as part of the kind change, both when editing an existing item and while still filling in the "New item" dialog.
- An Assembly's generic Properties editor duplicated its kind, Manufacturer, Series/Type and Subtype as plain, freely-editable rows underneath the dedicated fields for them further up — redundant, and easy to accidentally desync from the real fields.
- Adding a *new* item under a locked assembly bypassed the owner lock entirely — anyone with project access could insert a new BOM row under someone else's locked assembly, even though every other change to that assembly was correctly blocked.
- Editing a BOM row's quantity had no error handling — a failed save (e.g. the parent got locked by someone else) silently left the input showing the unsaved value with no indication anything went wrong.
- Deleting a Material had no confirmation dialog and no error handling — the only one-click, unconfirmed delete left in the app.
- The automatic backup schedule wrote a local-time timestamp into a column that expects UTC. If that write failed (or silently stored the wrong time), the "did it already run today" check could never engage, and the service would keep retrying — creating a fresh backup every 15 minutes and pruning older, legitimate ones well within a day.
- Deleting a contact (Clients/Manufacturers) had no confirmation dialog and no error handling — the last one-click, unconfirmed delete left in the app besides Materials (fixed above).
- A number of inline "save on blur"/"save on click" fields had no error handling — item name, custom properties, price/currency, part kind, removing a tag, saved filters, and per-project user access checkboxes. A failed save could look like it went through with no indication anything was wrong.
- Dragging to reorder items in the project tree, and "Remove from structure" there, silently swallowed errors with no feedback (the equivalent actions inside a BOM already showed errors correctly).
- Deleting or demoting the last administrator had a narrow race: two near-simultaneous requests (e.g. two admins demoting each other, or one deleting the other at the same moment) could both pass a stale "is this the last admin" check and leave the system with zero administrators.
- Releasing an item's owner lock as part of releasing it to "Released" status wasn't recorded in the item's History (unlike releasing it explicitly).
- Quickly switching the selected project while adding a new item without a fixed project could show parent-folder options from the previously selected project.
- The Logs page could show content for the wrong date if you switched dates or hit "Refresh" again before the previous request finished.
- Re-sending a status change that didn't actually change anything (e.g. re-confirming "Released" on an item already Released) could still fire a duplicate notification.
- The status-change confirmation dialog showed two buttons, "Cancel" and "Confirm", even when it was only displaying a blocking error (e.g. an assembly rejected from "Released" because it contains a cancelled item) — "Confirm" did nothing in that case. Now shows a single "OK" button instead.
- Deleting an item completely could silently corrupt a shared assembly's BOM: if a descendant of the deleted item was also used elsewhere (correctly kept), a part reachable ONLY through that surviving descendant could still get deleted along with it, breaking the surviving assembly's structure with no error or warning.
- Adding or removing a tag never checked the item's owner lock or status — anyone with project access could tag/untag an item locked by someone else, or one outside "In progress", unlike every other property of the item.
- The BOM CSV export didn't guard against formula/CSV injection: a manufacturer/ material/order-number value starting with `=`, `+`, `-` or `@` could execute as a formula when the exported file was opened in Excel/Sheets.
- Login had no rate limiting — the shipped default `admin`/`admin` account could be brute-forced with unlimited attempts. Now locks out after repeated failures.
- The session cookie was missing the `Secure` flag when served over HTTPS.
- Resetting the item-number sequence (Settings → Numbering) had a narrow race: a concurrently created item could grab a number just as the sequence was being rewound, risking a future duplicate `item_number`. Now serialized behind a transaction and table lock.
- In the "Add item" dialog, changing the selected parent could leave the create-mode selector on a mode the new parent doesn't accept (e.g. Folder under an Assembly), which the backend then rejected with a raw error instead of the UI preventing it.
- The CAD-macro "log the browser in automatically" bridge put the macro's actual, 30-day session token directly in the URL opened in the system browser, where it could persist in browser history. It now goes through a one-time, short-lived exchange ticket instead — the real session token never appears in a URL.

## [0.1.1]

### Added
- "Whole database" view: filter/search items and projects by Client.
- Clearing the database now lets you pick which categories to wipe (Whole database/Projects, Materials, Manufacturers, Clients) instead of all-or-nothing — each is its own checkbox in the confirmation dialog, all checked by default.
- Docker images now have a real release process: `:latest` (what `docker-compose.yml` pulls) only moves when a version tag (`vX.Y.Z`) is pushed, via the new `publish-docker-release.yml` workflow, which also tags the exact version (`:v0.1.1`, etc.). Every push to `main` still publishes a separate `:edge` tag for checking the newest state before cutting a release — it no longer touches `:latest`. Previously `:latest` was republished on every push to `main`, so a Docker deployment had no way to get a specific, deliberately released version.

### Fixed
- Clearing the database ("Danger zone") didn't delete project-less items (items with no project, only reachable via "Whole database" search) — they were left behind and could collide with the item-numbering sequence after a reset.
- Clearing the database didn't reset the item-numbering sequence, so the first item created afterwards continued the old numbering instead of starting at 1.
- Clearing the database left the Clients, Materials, and Manufacturers catalogs (contacts, groups/subgroups, and Clients' own file structure) untouched even though everything else was wiped.
- Selecting a Material on a Part didn't update the Group/Subgroup dropdowns shown right below it — they stayed on "All groups"/"All subgroups" instead of reflecting the chosen material's actual group/subgroup.
- Moving the storage location didn't rewrite file paths for Clients' own documents (`client_nodes`), only for items/attachments — after a move with "migrate existing files", every Client document permanently 404'd even though a copy existed at the new location.
- Adding a child to a BOM only checked project access for the parent item, never the child — a user with access only to project A could pull in an item from a private project B they have no access to.
- `PATCH /api/items/{id}/properties` and `POST /api/saved-filters` returned a raw 500 instead of a clean 400 for malformed request bodies (missing/wrong-shaped JSON).
- Deleting/demoting a nonexistent user threw a 500 instead of a 404 (`IsLastAdmin` DBNull/null cast bug, same class already fixed elsewhere).
- Closed two race conditions (TOCTOU) that could let two near-simultaneous requests double-bump an item's revision number or grant two different users a false sense of owning the same lock.
- Fast repeated clicks on "go to item" from a BOM row could show the wrong item if responses arrived out of order.
- Bulk delete (and other confirm-delete dialogs) had no error handling — a mid-batch failure left the dialog stuck open with no message and no refresh, and allowed double-submitting.
- Uploading a file into a folder that has no project (e.g. after "Remove from structure") silently failed — the button now shows an explanatory hint instead, since the backend has no route to create an item with no project directly.
- The project/item action buttons above the tree/list could render off-screen on a narrow window with a wide resized panel, and could visually overlap the bulk-selection controls when those wrapped to a second line.
- BOM child quantity wasn't validated server-side (zero/negative values could corrupt aggregated CSV totals).
- Database schema drift: `item_relations.position` had a default value on a fresh install but not on a database upgraded through the migration chain (migration 010 never set it) — added migration 035 to fix upgraded installs.
- `uninstall-easypdm-linux.sh` aborted partway through (skipping the rest of the cleanup) if run a second time, because of an unguarded command under `set -e`.
- "Change storage location" persisted the new path to `appsettings.json`, but on every deployment path (Windows installer's `appsettings.Production.json`, Docker/Linux's `StorageRoot` environment variable, or a developer's `appsettings.Local.json`) a higher-precedence config source still had the *old* path — so the change silently reverted to the old, already-deleted location on the next restart even though the database and files had already moved. Now persisted to `appsettings.Local.json`, which this app always loads last (highest precedence) regardless of deployment.
- The automatic backup schedule's "already ran today" check compared a UTC timestamp from the database against the server's local clock — for schedules close to midnight in a non-UTC timezone, the guard could never engage, so the service kept re-running the backup every minute until local time caught up with the UTC offset.
- Six confirm-delete dialogs (delete manufacturer, delete client, delete a client file/folder, change item status, delete user, reset item-numbering sequence) had the same missing error-handling issue already fixed elsewhere: a failed request left the dialog open with no feedback (or closed it before the result was known), with no guard against double-submitting.
- Manually editing a BOM row's L.p. (position) had a race: two near-simultaneous edits could both pass the "is this number free?" check and end up giving two different parts the same position. Added a database-level unique constraint (migration 036, deferred so the drag-to-reorder feature's temporary in-flight swaps still work) and made the check-and-update atomic.
- `AddTagRow` (adding a tag to an item, or to several at once in bulk) cleared the input and moved on regardless of whether the request actually succeeded — a failed add (e.g. a duplicate tag) silently discarded what you typed with no error shown.
- Fixed the same "stale response overwrites the screen" race (already fixed once for BOM cross-navigation) in the search behind "Whole database", the Manufacturers list, the Clients list, and a client's file search — fast typing could show results for an older, broader query instead of the latest one.
- The attachments panel and the item preview box could briefly show a previous item's attachments/preview for a moment after switching to a different item.
- `db/schema.sql` was missing the `GRANT` on the `sessions` table that migration 012 already has — harmless on both official install paths (where `pdm_user` owns the database outright) but a real drift from a fresh schema-only install.
- The Windows installer's PostgreSQL-version detection compared version folder names as plain text, which would pick an old PostgreSQL 9.x install over a newer 10+ one if both existed on the same machine (`"9.6" > "18"` alphabetically). Now compares the leading version number instead.

### Changed
- Clearing the database now shows a single dialog that walks through confirming → in progress → done, and reloads the page after confirmation to avoid leftover stale state in the browser.

## [0.1]

Initial public release.

### Added
- Parts and Assemblies with automatic numbering, revisions, status (In progress / Under review / Released), and full change history.
- Automatic bill of materials (BOM) for assemblies, exportable to CSV.
- Shared, company-wide catalogs of materials, manufacturers, and clients.
- Search across the whole database, not just the current project.
- Item locking while working on something, so nobody else overwrites changes.
- STEP/PDF file preview in the browser.
- CAD macros for FreeCAD and SolidWorks — upload/download files straight from the CAD program.
- Admin panel, users, and per-project permissions.
- Docker, Windows installer, and native Linux install paths.
