import type { TranslationKey } from "@/i18n/translations"

export type UserRole = "admin" | "user"

export const ROLE_LABEL_KEYS: Record<UserRole, TranslationKey> = {
  admin: "role.admin",
  user: "role.user",
}

// Zwracane przez GET/POST /api/auth/... — kim jest AKTUALNIE zalogowany.
export interface CurrentUser {
  id: string
  username: string
  displayName: string
  role: UserRole
  // An administrator still signing in with the seeded password "admin" (see GET /api/auth/me).
  defaultPassword?: boolean
}

// Zwracane przez GET /api/users — konta zarządzane przez administratora.
export interface ManagedUser {
  id: string
  username: string
  displayName: string
  // Imię i nazwisko — do tabelki rysunkowej. null tylko na kontach sprzed ich wprowadzenia.
  firstName: string | null
  lastName: string | null
  email: string | null
  role: UserRole
}

// Przypisanie użytkownika do projektu (project_users) — administrator zawsze widzi
// wszystkie projekty niezależnie od tych przypisań; dotyczą tylko roli "user".
export interface ProjectUserAssignment {
  projectId: string
  userId: string
}

export interface Project {
  id: string
  name: string
  description: string | null
  // Wolny tekst, historyczny -- nowe projekty łączy się ze strukturalnym Klientem przez
  // clientId (patrz Client/ClientDetail niżej), ten string zostaje tylko do odczytu.
  client: string | null
  clientId: number | null
  clientName: string | null
  // Klient może mieć wiele Nazw 2 (patrz ClientName2 niżej) -- projekt wskazuje co najwyżej
  // JEDNĄ konkretną, tym polem (prawdziwy klucz obcy, nie dopasowanie po nazwie jak przy
  // properties.clientName2 na elementach).
  clientName2Id: number | null
  clientName2Name: string | null
  // Opiekun ze strony klienta -- kontakt z client_contacts, albo kontakt samego klienta,
  // albo kontakt przypisany dokładnie do clientName2Id powyżej (zob. komentarz przy
  // ValidateLeadContactAsync w ProjectEndpoints.cs). leadContactName to gotowe "Imię
  // Nazwisko" do wyświetlenia -- pełne dane kontaktu (telefon/e-mail) dociąga front z listy
  // dostępnych kontaktów, którą i tak musi mieć załadowaną dla samego pickera.
  leadContactId: number | null
  leadContactName: string | null
  // A closed project drops out of the "active projects" lists (selector, "My projects", the
  // new-item project picker) but stays fully searchable through "Whole database" and can be
  // reopened.
  closed: boolean
  startDate: string | null
  endDate: string | null
  createdAt: string
  itemCount: number
  // Języki dokumentacji projektu. Język główny ma każdy projekt (na start domyślny z
  // ustawień); wielojęzyczny ma dodatkowo listę languageIds, na której zawsze jest też główny.
  // Jednojęzyczny ma listę pustą.
  mainLanguageId: number
  multilingual: boolean
  languageIds: number[]
}

export type ItemType = "folder" | "part" | "file" | "assembly" | "drawing"

export type ItemStatus = "w_pracy" | "sprawdzany" | "wydany" | "anulowana"

// Odpowiedź GET /api/items/{id}/status-precheck — "czy to Złożenie może teraz dostać ten
// status, a jeśli nie, to co stoi na przeszkodzie". Trzy rozłączne kubełki komponentów,
// które reguły NIE spełniają; komponenty spełniające ją nie są tu w ogóle wymieniane.
export type StatusPrecheckEntry = {
  id: string
  label: string
  status: ItemStatus | null
}

// Powód, dla którego komponentu nie da się pociągnąć razem ze złożeniem. Kod, nie zdanie —
// tekst składa front, bo trafia na listę w oknie dialogowym i musi być przetłumaczony.
export type BomBlockedReason = "anulowana" | "zablokowany" | "brak_dostepu"

export type StatusPrecheck = {
  ok: boolean
  subAssemblies: StatusPrecheckEntry[]
  blocked: (StatusPrecheckEntry & { reason: BomBlockedReason })[]
  promotable: StatusPrecheckEntry[]
}

// A part or an assembly in a documentation ZIP that is not released; label with the revision.
export interface UnreleasedItem {
  id: string
  label: string
  status: ItemStatus
}

export const STATUS_LABEL_KEYS: Record<ItemStatus, TranslationKey> = {
  w_pracy: "status.w_pracy",
  sprawdzany: "status.sprawdzany",
  wydany: "status.wydany",
  anulowana: "status.anulowana",
}

export function isLocked(item: Pick<Item, "itemType" | "status">): boolean {
  return hasLifecycle(item) && item.status !== "w_pracy"
}

// A status, revisions and an owner; a folder and a file have none.
export function hasLifecycle(item: Pick<Item, "itemType">): boolean {
  return item.itemType === "part" || item.itemType === "assembly" || item.itemType === "drawing"
}

// Folder/Część/Złożenie mają stałe, tłumaczone nazwy (klucz do t()) — Plik pokazuje zamiast
// tego swoje rozszerzenie (np. "PDF"), które nie jest tekstem do tłumaczenia.
export function itemTypeLabelKey(
  item: Pick<Item, "itemType" | "fileType">
): TranslationKey | undefined {
  switch (item.itemType) {
    case "folder":
      return "itemType.folder"
    case "part":
      return "itemType.part"
    case "assembly":
      return "itemType.assembly"
    case "drawing":
      return "itemType.drawing"
    case "file":
      return undefined
  }
}

export function fileTypeLabel(item: Pick<Item, "itemType" | "fileType">): string | undefined {
  return item.itemType === "file" ? item.fileType?.toUpperCase() : undefined
}

// Część/Złożenie mają numer z bazy (item_number) — wyświetlamy je zawsze jako "numer (nazwa)".
// Folder/Plik nie mają numeru, więc pokazują samą nazwę.
export function itemDisplayLabel(
  item: Pick<Item, "fileName" | "itemNumber" | "itemNumberPrefix" | "itemNumberLabel" | "recordName">
): string {
  // recordName liczy serwer (ItemNumbering.RecordName) -- uwzględnia prefiks, dopełnienie
  // zerami ORAZ to, czy nazwa elementu w ogóle wchodzi w nazwę rekordu. Reszta to zapas dla
  // odpowiedzi, które tego pola jeszcze nie niosą (starszy serwer pod nowym frontem).
  if (item.recordName) return item.recordName
  if (item.itemNumber === null) return item.fileName
  const number = item.itemNumberLabel ?? `${item.itemNumberPrefix ?? ""}${item.itemNumber}`
  return `${number}(${item.fileName})`
}

// W nawiasie Nazwa/Nazwa 2 klienta (gdy przypisane), potem nazwa samego projektu bez
// nawiasu -- brak klienta pokazuje samą nazwę projektu (bez pustego nawiasu), Nazwa 2 tylko
// gdy projekt ma ją faktycznie wybraną.
export function projectLabel(
  project: Pick<Project, "name" | "clientName" | "clientName2Name">
): string {
  const parts = [project.clientName, project.clientName2Name].filter(
    (v): v is string => !!v
  )
  return parts.length > 0 ? `(${parts.join(", ")}) ${project.name}` : project.name
}

// Rewizje wyświetlamy jako wielkie litery zamiast cyfr: 1->A, 2->B, ..., 26->Z, 27->AA...
// (jak numeracja kolumn arkusza) — sama liczba w bazie (revision_number) się nie zmienia.
// Backend liczy to samo (RevisionLabeling.cs) i dorzuca gotowe "revisionLabel" do każdej
// odpowiedzi z "revisionNumber" -- UŻYWAJ TEGO POLA zamiast tej funkcji wszędzie, gdzie dane
// już przyszły z serwera. Funkcja zostaje tylko na wypadek, gdy trzeba pokazać etykietę
// rewizji, której serwer jeszcze nie potwierdził (np. podgląd "rev. A -> rev. B?" w dialogu
// PRZED faktycznym bumpem rewizji, zob. status-control.tsx).
export function revisionLabel(n: number): string {
  let value = n
  let label = ""
  while (value > 0) {
    const remainder = (value - 1) % 26
    label = String.fromCharCode(65 + remainder) + label
    value = Math.floor((value - 1) / 26)
  }
  return label || "A"
}

export interface Item {
  id: string
  projectId: string | null
  fileName: string
  fileType: string | null
  filePath: string | null
  properties: Record<string, unknown>
  modifiedAt: string | null
  itemType: ItemType
  itemNumber: number | null
  itemNumberPrefix: string | null
  // Gotowa etykieta numeru z serwera: prefiks + numer dopełniony zerami wg ustawień
  // (Ustawienia -> Nazewnictwo). Serwer liczy to w jednym miejscu, tak samo jak revisionLabel,
  // żeby frontend i trzy makra CAD nie składały jej każde po swojemu.
  itemNumberLabel: string | null
  // Pełna nazwa rekordu z serwera: numer i -- zależnie od ustawienia zamrożonego na elemencie
  // -- nazwa w nawiasie. To jest to, co widać w drzewku i co makro nadaje plikowi.
  recordName: string | null
  // Rodzaju nie da się już zmienić: element ma plik w którymś z czterech wyróżnionych pól,
  // a ich nazwy zawierają jego numer, który od rodzaju zależy (zob. PropertyEndpoints).
  kindLocked: boolean
  // Nazwy też nie -- wchodzi do nazwy tych plików, chyba że element powstał bez nazwy w
  // nazwie rekordu ("C0005.A.sldprt").
  nameLocked?: boolean
  showInTree: boolean
  // Czy element jest czyimś dzieckiem w strukturze (folder, złożenie) -- zob. GET /api/items.
  hasParent?: boolean
  // A drawing of an item that has got a new revision since it was last checked.
  toCheck?: boolean
  status: ItemStatus | null
  revisionNumber: number | null
  revisionLabel: string | null
  rootPosition: number
  ownerId: string | null
  ownerLocked: boolean
  ownerDisplayName: string | null
  tags: string[]
}

// GET /api/items/{id}/drawing-links: of a drawing the items it shows, of a part or an assembly its drawings.
export interface DrawingLink {
  id: string
  itemType: ItemType
  fileName: string
  itemNumber: number | null
  itemNumberPrefix: string | null
  itemNumberLabel: string | null
  recordName: string | null
  status: ItemStatus | null
  revisionLabel: string | null
  documentNumber: string | null
  // Of the item shown, whichever side is asked for.
  shownRevision: number | null
  shownRevisionLabel: string | null
  checkedRevisionLabel: string
  toCheck: boolean
}

// Właściciel (part/assembly) — dopóki ownerLocked=true, tylko ownerId może edytować
// (nawet admin nie omija tego, patrz backend ItemEndpoints.CanEditOwnerLocked). Element
// bez właściciela (ownerId=null, elementy sprzed tej funkcji) traktujemy jak zwolniony.
export function isOwnerLocked(item: Pick<Item, "ownerId" | "ownerLocked">): boolean {
  return item.ownerLocked && item.ownerId !== null
}

export function canEditOwnerLocked(
  item: Pick<Item, "ownerId" | "ownerLocked">,
  currentUserId: string
): boolean {
  return !isOwnerLocked(item) || item.ownerId === currentUserId
}

export type Tag = string

// Ustawienia -> Język -> Języki projektu: języki dokumentacji firmy (nie interfejsu).
// Skrót to 1-3 wielkie litery A-Z.
export interface ProjectLanguage {
  id: number
  name: string
  code: string
  // Domyślny język dokumentacji — zawsze dokładnie jeden na liście.
  isDefault: boolean
}

// Podpowiedź nazwy przy tworzeniu elementu: nazwa istniejącego elementu w danym języku i jej
// tłumaczenia na inne języki (GET /api/item-names).
export interface ItemNameSuggestion {
  name: string
  texts: { languageId: number; name: string }[]
}

// Ustawienia -> Firma: nazwa i logo do tabelki rysunkowej.
export interface CompanyProfile {
  name: string | null
  hasLogo: boolean
  logoUpdatedAt: string | null
}

// Podpis w dokumentach (nagłówek CSV, pole tabelki rysunkowej) w jednym języku dokumentacji.
// custom = zmieniony przez administratora; inaczej text === defaultText (wbudowany).
export interface DocumentLabel {
  key: string
  text: string
  defaultText: string
  custom: boolean
  // Wbudowany podpis angielski — pokazywany obok tłumaczenia jako punkt odniesienia.
  baseText: string
}

// Token makra CAD (Ustawienia -> Użytkownicy): kto, z którego makra, kiedy ostatnio użyty.
export interface MacroToken {
  id: string
  userId: string
  username: string
  displayName: string
  client: string
  createdAt: string
  lastUsedAt: string
  expiresAt: string
}

// Ustawienia -> Tagi (administrator): tag z liczbą elementów, które go noszą.
export interface TagUsage {
  name: string
  itemCount: number
}

// Opcjonalny komentarz do rewizji (tylko rewizje, którym faktycznie nadano komentarz —
// nie każda rewizja go ma).
export interface RevisionComment {
  revisionNumber: number
  revisionLabel: string
  comment: string
  createdAt: string
  // Who opened the revision (moved the item back to In progress), first and last name.
  createdBy: string | null
}

// Historia Części/Złożenia (do panelu "Historia") — kilka rodzajów wpisów połączonych
// przez backend w jedną chronologiczną listę: utworzenie elementu, zmiana statusu,
// rewizja z komentarzem, dodanie/usunięcie załącznika, zablokowanie/zwolnienie właściciela.
// Pola nieistotne dla danego "type" przychodzą jako null.
export type HistoryEventType =
  | "created"
  | "status"
  | "revision"
  | "attachment_added"
  | "attachment_removed"
  | "attachment_restored"
  | "owner_locked"
  | "owner_released"
  | "name_changed"
  | "property_set"
  | "property_removed"
  | "tag_added"
  | "tag_removed"
  | "bom_added"
  | "bom_quantity"
  | "bom_removed"
  | "folder_added"
  | "folder_removed"
  | "project"
  | "candidate_accepted"
  | "drawing_linked"
  | "drawing_unlinked"
  | "drawing_checked"

export interface HistoryEntry {
  type: HistoryEventType
  at: string
  userDisplayName: string | null
  // Who did it, for telling apart two people with the same name (null: deleted user, old entry).
  userId: string | null
  fromStatus: ItemStatus | null
  toStatus: ItemStatus | null
  revisionNumber: number | null
  revisionLabel: string | null
  comment: string | null
  fileName: string | null
  // name_changed / property_* / tag_*: klucz właściwości oraz wartość przed i po
  // (null = po tej stronie nie istniała). bom_*: key is the component, the values its quantity;
  // folder_* and project: the values are names.
  key: string | null
  oldValue: string | null
  newValue: string | null
}

// One change of a project, client, manufacturer, process or material (GET /api/.../history).
export interface CatalogHistoryEntry {
  id: number
  entityName: string
  change: "created" | "deleted" | "changed" | "added" | "removed"
  // "" = the entry itself, else what inside it: contact, name2, folder, file, milestone, ...
  part: string
  label: string | null
  field: string | null
  oldValue: string | null
  newValue: string | null
  userName: string | null
  at: string
}

export interface ItemRelation {
  parentId: string
  childId: string
  quantity: number
  position: number
}

// Zagłębiony wpis BOM-u (głębiej niż bezpośrednie dziecko) — zwracany przez
// GET /api/items/{id}/bom. "path" to pełna ścieżka L.p. od bieżącego złożenia w dół,
// np. [2, 1] dla drugiego bezpośredniego dziecka, pierwszego elementu w jego BOM-ie.
export interface BomEntry {
  itemId: string
  quantity: number
  depth: number
  path: number[]
  itemNumber: number | null
  itemNumberPrefix: string | null
  // Gotowa etykieta numeru z serwera: prefiks + numer dopełniony zerami wg ustawień
  // (Ustawienia -> Nazewnictwo). Serwer liczy to w jednym miejscu, tak samo jak revisionLabel,
  // żeby frontend i trzy makra CAD nie składały jej każde po swojemu.
  itemNumberLabel: string | null
  // Pełna nazwa rekordu z serwera: numer i -- zależnie od ustawienia zamrożonego na elemencie
  // -- nazwa w nawiasie. To jest to, co widać w drzewku i co makro nadaje plikowi.
  recordName: string | null
  fileName: string
  revisionNumber: number | null
  revisionLabel: string | null
  properties: Record<string, unknown>
}

// L.p. zagłębionego wpisu BOM-u jako tekst, np. [2, 1] -> "2.1".
export function bomPositionLabel(path: number[]): string {
  return path.join(".")
}

// Złożenie, w którym dany element jest używany (bezpośrednio albo pośrednio) —
// zwracane przez GET /api/items/{id}/used-in. Odwrotność BomEntry: tam schodzimy
// w dół drzewa, tu wchodzimy w górę.
export interface UsedInEntry {
  id: string
  itemNumber: number | null
  itemNumberPrefix: string | null
  // Gotowa etykieta numeru z serwera: prefiks + numer dopełniony zerami wg ustawień
  // (Ustawienia -> Nazewnictwo). Serwer liczy to w jednym miejscu, tak samo jak revisionLabel,
  // żeby frontend i trzy makra CAD nie składały jej każde po swojemu.
  itemNumberLabel: string | null
  // Pełna nazwa rekordu z serwera: numer i -- zależnie od ustawienia zamrożonego na elemencie
  // -- nazwa w nawiasie. To jest to, co widać w drzewku i co makro nadaje plikowi.
  recordName: string | null
  fileName: string
  itemType: ItemType
  status: ItemStatus | null
  projectId: string | null
  projectName: string | null
  revisionNumber: number | null
  revisionLabel: string | null
}

export type NotificationType =
  | "status_review"
  | "status_released"
  | "status_regressed"
  | "new_revision"
  | "project_assigned"
  | "project_unassigned"
  | "project_deleted"
  | "password_changed"
  | "low_disk_space"
  | "backup_incomplete"
  | "backup_failed"
  | "sample_project"
  | "client_verification_needs_work"
  | "client_verification_verified"
  // Raport z zakończonego biegu makra CAD — zob. BuildReport w TransferProgressEndpoints.cs
  // po kształt "data" (kind/total/done/skipped/failed/pending/entries/omitted).
  | "cad_transfer_finished"
  // Assigned to work on an assembly by the project's lead (data: itemLabel, projectName, assignedBy).
  | "assembly_assigned"
  // The project's lead reviewed a progress report (data: itemLabel, projectName, status, reviewedBy).
  | "progress_reviewed"
  // A problem was reported on my item (data: itemLabel, reportedBy), or the one I reported was
  // decided (data: itemLabel, status, decidedBy).
  | "problem_reported"
  | "problem_decided"
  | "candidate_sent"
  | "candidate_decided"

// "data" niesie surowe dane zapisane w momencie zdarzenia (np. itemLabel, projectName) —
// treść jest renderowana po stronie frontu (i18n), zob. describe() w notification-bell.tsx.
export interface NotificationEntry {
  id: string
  type: NotificationType
  data: Record<string, unknown>
  itemId: string | null
  projectId: string | null
  readAt: string | null
  createdAt: string
}

export interface NotificationPreference {
  type: NotificationType
  enabled: boolean
}

// "group" jest wyłącznie polem porządkowym/filtrującym katalogu materiałów —
// nigdy nie trafia do właściwości Części (Część zapisuje tylko "name").
export interface Material {
  id: number
  name: string
  group: string | null
  subgroup: string | null
}

// Obróbka z katalogu (menu "Obróbka"). Nazwa nie jest unikalna: "Hartowanie" może mieć kilka
// wariantów różniących się opisem.
export interface Process {
  id: number
  // Nazwa i opis w domyślnym języku dokumentacji; gdy obróbka nie ma tłumaczenia na ten
  // język — tekst z innego, a languageId mówi z którego.
  name: string
  description: string | null
  languageId: number | null
  forParts: boolean
  forAssemblies: boolean
  // Teksty we wszystkich językach, w których obróbka je ma.
  texts: ProcessText[]
}

export interface ProcessText {
  languageId: number
  name: string
  description: string | null
}

// Obróbka wybrana w elemencie (properties.processes): identyfikator z katalogu i KOPIA nazwy
// oraz opisu z chwili wyboru. Identyfikator odróżnia warianty o tej samej nazwie, a kopia
// sprawia, że element wydany zostaje z tą specyfikacją, z którą go wydano, nawet gdy opis w
// katalogu się zmieni albo obróbka zniknie. id null = zapis sprzed wariantów (sama nazwa).
// texts to kopia nazwy i opisu we WSZYSTKICH językach z chwili wyboru — element pokazuje
// obróbkę w głównym języku projektu (zob. localizeProcess); name/description to wersja w
// domyślnym języku, a zarazem całość starszych wpisów, zapisanych jeszcze bez texts.
export interface ProcessRef {
  id: number | null
  name: string
  description: string | null
  texts?: ProcessText[]
}

export function readProcessRefs(value: unknown): ProcessRef[] {
  if (!Array.isArray(value)) return []
  return value.flatMap((entry): ProcessRef[] => {
    if (typeof entry === "string") return [{ id: null, name: entry, description: null }]
    if (entry && typeof entry === "object" && typeof (entry as { name?: unknown }).name === "string") {
      const e = entry as { id?: unknown; name: string; description?: unknown; texts?: unknown }
      const texts = Array.isArray(e.texts)
        ? e.texts.flatMap((t): ProcessText[] =>
            t && typeof t === "object" && typeof t.languageId === "number" && typeof t.name === "string"
              ? [{ languageId: t.languageId, name: t.name, description: typeof t.description === "string" && t.description ? t.description : null }]
              : []
          )
        : undefined
      return [
        {
          id: typeof e.id === "number" ? e.id : null,
          name: e.name,
          description: typeof e.description === "string" && e.description ? e.description : null,
          ...(texts && texts.length > 0 ? { texts } : {}),
        },
      ]
    }
    return []
  })
}

// Nazwa i opis obróbki w danym języku dokumentacji, z kopii zapisanej w elemencie; bez
// tłumaczenia na ten język (albo przy starszym wpisie bez kopii) — wersja domyślna.
export function localizeProcess(ref: ProcessRef, languageId: number | undefined): { name: string; description: string | null } {
  const text = languageId === undefined ? undefined : ref.texts?.find((t) => t.languageId === languageId)
  return text ? { name: text.name, description: text.description } : { name: ref.name, description: ref.description }
}

// "Hartowanie (50 HRC)" — opis w nawiasie, bo sama nazwa nie odróżnia wariantów.
export function processLabel(ref: ProcessRef, languageId?: number): string {
  const { name, description } = localizeProcess(ref, languageId)
  return description ? `${name} (${description.replace(/\s*\n\s*/g, " ")})` : name
}

// Lekki wpis do listy/wyszukiwarki producentów — bez osób kontaktowych (te dociągane są
// osobno, dopiero po zaznaczeniu konkretnego producenta).
export interface Manufacturer {
  id: number
  name: string
  contactCount: number
}

export interface ManufacturerContact {
  id: number
  firstName: string | null
  lastName: string | null
  phone: string | null
  position: string | null
  email: string | null
  address: string | null
}

// Podtyp w obrębie serii/typu (np. "NU" w serii "Łożyska walcowe") — element zapisuje
// samą NAZWĘ w properties.productSubtype, nie to id.
export interface ManufacturerProductSubtype {
  id: number
  name: string
}

// Seria/typ produktu w katalogu producenta (np. "Łożyska walcowe") — podpowiedź do wyboru
// przy elemencie zakupowym. Element zapisuje samą NAZWĘ w properties.productType, nie to id.
export interface ManufacturerProductType {
  id: number
  name: string
  subtypes: ManufacturerProductSubtype[]
}

export interface ManufacturerDetail {
  id: number
  name: string
  contacts: ManufacturerContact[]
  productTypes: ManufacturerProductType[]
}

// Wpis do listy/wyszukiwarki klientów (zakładka "Klienci") — bez osób kontaktowych (te
// dociągane są osobno, dopiero po zaznaczeniu konkretnego klienta), ale Z nazwami 2 (zob.
// ClientName2 niżej), bo lewa lista pokazuje osobny wiersz na każdą z nich (Nazwa / Nazwa 2),
// nie tylko listę samych klientów. Osobny typ od Manufacturer mimo podobieństwa — Klient ma
// dodatkowo location i własne drzewko plików (ClientNode), więc moduły są celowo niezależne.
export interface Client {
  id: number
  name: string
  location: string | null
  contactCount: number
  name2s: ClientName2[]
}

export interface ClientContact {
  id: number
  firstName: string | null
  lastName: string | null
  phone: string | null
  position: string | null
  email: string | null
  address: string | null
}

// An EasyPDM user as the project's team shows them: first and last name, else display name.
export interface TeamUser {
  userId: string
  name: string
}

// The company's side of a project: its lead and the people taking part with their roles
// (one person may hold several); candidates are the users who can see the project.
export interface ProjectTeam {
  leadUserId: string | null
  leadName: string | null
  members: (TeamUser & { id: number; role: string })[]
  candidates: TeamUser[]
}

// Who works on an assembly, from its project's team; canEdit for an administrator or the
// project's lead.
export interface AssemblyAssignees {
  assignees: (TeamUser & { isLead: boolean })[]
  candidates: TeamUser[]
  canEdit: boolean
}

// "My work": a progress report on an assembly, with the project lead's review.
export interface ProgressEntry {
  id: number
  authorId: string | null
  authorName: string
  note: string
  percent: number
  createdAt: string
  reviewStatus: "accepted" | "remarks" | null
  reviewComment: string | null
  reviewerName: string | null
  reviewedAt: string | null
  canDelete: boolean
  // The milestone the entry reports on; null with milestones off, or the milestone deleted.
  milestoneId: number | null
}

// Settings -> Milestones: names per documentation language (Settings -> Language) -- the default
// language's is the name, the others are translations.
export interface Milestone {
  id: number
  texts: { languageId: number; name: string }[]
}

export interface MilestoneSettings {
  enabled: boolean
  milestones: Milestone[]
}

// Settings -> Recycle bin (RecycleBinEndpoints.cs): one entry per deletion -- the item that was
// deleted, and how many went with it (a folder's contents). expiresAt is null while the bin is off.
// Settings -> BOM (BomEndpoints.cs): the optional BOM columns and whether each is shown, in the
// item panel and in both CSV exports.
export interface BomCost {
  totals: { currency: string; priceType: string; amount: number }[]
  missing: { id: string; label: string }[]
}

// Settings -> Import (ItemImport.cs). column: a key of ItemImport.Columns.
export interface ImportIssue {
  line: number
  column: string | null
  code:
    | "empty"
    | "tooManyRows"
    | "unknownColumn"
    | "columnTwice"
    | "missingColumn"
    | "missingValue"
    | "differs"
    | "badNumber"
    | "unknownWord"
    | "unknownClient"
    | "ambiguousName"
    | "unknownParent"
    | "parentIsPart"
    | "loop"
    | "notForKind"
    | "exists"
    | "parentExists"
    | "merged"
  value: string | null
}

export interface ImportResult {
  saved: boolean
  parts: number
  assemblies: number
  links: number
  existing: number
  newMaterials: string[]
  newManufacturers: string[]
  errorCount: number
  warningCount: number
  errors: ImportIssue[]
  warnings: ImportIssue[]
  items: {
    line: number
    number: string
    name: string
    itemType: "part" | "assembly" | ""
    kind: string
    parents: { number: string; quantity: number }[]
  }[]
}

export interface BomSettings {
  columns: { key: string; visible: boolean }[]
}

export interface RecycleBinEntry {
  id: string
  deletedAt: string
  expiresAt: string | null
  deletedBy: string | null
  itemId: string
  itemType: string
  label: string
  projectName: string | null
  itemCount: number
}

export interface RecycleBin {
  days: number
  entries: RecycleBinEntry[]
}

// An assembly's progress as the server computes it (MyWorkEndpoints.cs): per milestone, the
// overall mean over those that apply, the current one, and whether everything is done.
export interface AssemblyProgressState {
  overallPercent: number
  done: boolean
  currentMilestoneId: number | null
  milestones: { id: number; percent: number; accepted: boolean; skipped: boolean }[]
}

// A project's milestones (ProjectMilestoneEndpoints.cs): the company's, which the project can
// switch off, then its own; any of them with an optional due date (YYYY-MM-DD).
export interface ProjectMilestone {
  id: number
  name: string
  own: boolean
  disabled: boolean
  dueDate: string | null
}

export interface ProjectMilestones {
  // On in Settings and in this project (migration 092); both are given too.
  enabled: boolean
  companyEnabled: boolean
  projectEnabled: boolean
  canEdit: boolean
  milestones: ProjectMilestone[]
}

export interface ProjectMilestoneSummary {
  id: number
  name: string
  dueDate: string | null
  averagePercent: number
  doneCount: number
  applicableCount: number
  late: boolean
}

export interface ProjectAssemblyProgress {
  itemId: string
  label: string
  progress: AssemblyProgressState
  children: ProjectAssemblyProgress[]
}

export interface ProjectMilestoneProgress {
  enabled: boolean
  milestones: ProjectMilestoneSummary[]
  assemblies: ProjectAssemblyProgress[]
}

// An assembly's milestones and My work entries for the item panel, read-only (MyWorkEndpoints.cs,
// GET /api/items/{id}/progress); entries newest first.
export interface ItemProgress {
  assigned: boolean
  milestonesEnabled: boolean
  milestones: { id: number; name: string }[]
  progress: AssemblyProgressState
  entries: Omit<ProgressEntry, "authorId" | "canDelete">[]
}

export interface MyWorkAssembly {
  itemId: string
  label: string
  // The item number on its own (null when the item has none), the name and the revision letter.
  number: string | null
  name: string
  revisionLabel: string | null
  canReport: boolean
  // May mark a milestone "not applicable" here: someone assigned, or the project's lead.
  canSkip: boolean
  progress: AssemblyProgressState
  assignees: (TeamUser & { isLead: boolean })[]
  entries: ProgressEntry[]
}

export interface MyWork {
  deleteMinutes: number
  projects: {
    projectId: string
    projectName: string
    isLead: boolean
    // The milestones in order, named in the project's main language; empty with milestones off.
    milestones: { id: number; name: string }[]
    assemblies: MyWorkAssembly[]
  }[]
}

// A person on the client's side involved in a project, with their role in it.
export interface ProjectContact extends Omit<ClientContact, "id"> {
  // The row: one person can be on a project several times, with different roles.
  id: number
  contactId: number
  role: string
}

export interface ClientProjectSummary {
  id: string
  name: string
}

// Druga nazwa/wariant handlowy tego klienta (np. spółka-córka) — jeden klient może mieć
// kilka, stąd osobna, 1:N tabela zamiast kolumny 1:1 (zob. komentarz przy client_name2 w
// schema.sql). Element zapisuje samą NAZWĘ w properties.clientName2, nie to id. Ma WŁASNY
// adres (location), niezależny od adresu klienta-rodzica.
export interface ClientName2 {
  id: number
  name2: string
  location: string | null
}

// Pełne dane jednej Nazwy 2 -- oprócz podstawowych pól (jak w ClientName2, niesionych też
// przez listę klientów) dochodzą jej WŁASNE kontakty (name2_id ustawiony w bazie),
// widoczne WYŁĄCZNIE tutaj. Kontakty klienta-rodzica (odziedziczone, tylko do odczytu z
// tego poziomu) front dociąga osobno przez getClient(clientId).contacts.
export interface ClientName2Detail extends ClientName2 {
  contacts: ClientContact[]
  projects: ClientProjectSummary[]
}

export interface ClientDetail {
  id: number
  name: string
  location: string | null
  name2s: ClientName2[]
  contacts: ClientContact[]
  projects: ClientProjectSummary[]
}

// Wynik jednej rundy weryfikacji u klienta. Te same wartości co CHECK w bazie
// (item_client_verifications.result) — po polsku, tak jak statusy elementów.
// null = wpis bez rozstrzygnięcia, czyli "w trakcie weryfikacji": rzecz poszła do klienta
// i czekamy na odpowiedź. To świadomy wybór (w oknie żaden wynik nie jest domyślnie
// zaznaczony), nie brak danych.
export type ClientVerificationResult = "zweryfikowany" | "do_poprawy"

// Problems reported on a Part or Assembly (ProblemEndpoints.cs). open and to_fix are unresolved.
export type ProblemStatus = "open" | "to_fix" | "fixed" | "rejected" | "withdrawn"

export const PROBLEM_STATUS_KEYS = {
  open: "problem.status.open",
  to_fix: "problem.status.to_fix",
  fixed: "problem.status.fixed",
  rejected: "problem.status.rejected",
  withdrawn: "problem.status.withdrawn",
} as const satisfies Record<ProblemStatus, string>

export interface ItemProblem {
  id: string
  description: string
  status: ProblemStatus
  // The revision the problem was seen in.
  revisionNumber: number | null
  createdAt: string
  createdBy: string | null
  decisionComment: string | null
  decidedAt: string | null
  decidedBy: string | null
  fixedRevisionNumber: number | null
  canDecide: boolean
  canWithdraw: boolean
  attachments: { id: string; fileName: string; fileSize: number | null }[]
}

// Somebody's own version of an item's CAD file, waiting for the project's lead (CandidateEndpoints.cs).
export interface CandidateBom {
  added: { item: string; quantity: number }[]
  changed: { item: string; from: number; to: number }[]
  missing: { item: string; quantity: number }[]
  unchanged: number
  gone: number
}

export interface Candidate {
  id: string
  createdBy: string | null
  submittedAt: string
  revisionLabel: string | null
  comment: string | null
  // Against the item's present CAD file.
  basedOn: "current" | "older" | "unknown"
  files: { id: string; role: string; fileName: string; fileSize: number | null }[]
  bom: CandidateBom | null
  canDelete: boolean
}

export interface MyCandidates {
  itemId: string
  itemLabel: string
  projectName: string | null
  count: number
  lastAt: string
}

export interface MyProblem {
  id: string
  itemId: string
  itemLabel: string
  description: string
  status: ProblemStatus
  revisionNumber: number | null
  createdAt: string
  createdBy: string | null
}

export interface ClientVerificationAttachment {
  id: string
  fileName: string
  fileSize: number | null
  uploadedAt: string
}

// Pojedynczy wpis weryfikacji klienta. Należy do PARY (element, projekt) — ta sama
// Część/Złożenie w innym projekcie ma własne wpisy, bo akceptuje ją inny klient; dlatego
// tych danych nie widać w "Całej bazie", gdzie nie ma kontekstu projektu.
export interface ClientVerification {
  id: string
  result: ClientVerificationResult | null
  comment: string | null
  // Rewizja elementu w chwili wpisu — po wydaniu nowej rewizji stare wpisy zostają, ale
  // widać, że dotyczyły poprzedniej wersji.
  revisionNumber: number | null
  createdAt: string
  createdBy: string | null
  attachments: ClientVerificationAttachment[]
}

// Ostatni wynik weryfikacji dla jednego elementu w projekcie — zasila znaczniki w drzewku
// i sekcję w panelu właściwości, bez odpytywania serwera osobno dla każdego elementu.
export interface ClientVerificationSummary {
  itemId: string
  result: ClientVerificationResult | null
  // Rewizja, której dotyczył wpis — porównywana z itemRevisionNumber poniżej, żeby odróżnić
  // wynik dla AKTUALNEJ wersji od takiego, który został przy poprzedniej.
  revisionNumber: number | null
  createdAt: string
  // Dane samego elementu, dołączane przez serwer — zestawienie ma działać też tam, gdzie
  // drzewko projektu nie jest załadowane.
  itemNumber: number | null
  itemNumberPrefix: string | null
  // Gotowa etykieta numeru z serwera: prefiks + numer dopełniony zerami wg ustawień
  // (Ustawienia -> Nazewnictwo). Serwer liczy to w jednym miejscu, tak samo jak revisionLabel,
  // żeby frontend i trzy makra CAD nie składały jej każde po swojemu.
  itemNumberLabel: string | null
  // Pełna nazwa rekordu z serwera: numer i -- zależnie od ustawienia zamrożonego na elemencie
  // -- nazwa w nawiasie. To jest to, co widać w drzewku i co makro nadaje plikowi.
  recordName: string | null
  fileName: string
  itemRevisionNumber: number | null
}

// Wyróżnione kategorie załączników PROJEKTU (dokumentów całego zlecenia, nie pojedynczej
// Części). null = zwykły załącznik, bez własnego miejsca w panelu. Obie wyróżnione role
// dopuszczają wiele plików — oferta bywa poprawiana i wysyłana ponownie.
export type ProjectAttachmentRole = "oferta" | "zlecenie"

export interface ProjectAttachment {
  id: string
  fileName: string
  fileSize: number | null
  role: ProjectAttachmentRole | null
  uploadedAt: string
  uploadedBy: string | null
}

export type ClientNodeType = "folder" | "file"

// Węzeł struktury dokumentów klienta (folder albo plik) — płaska lista, front buduje
// drzewo po parentId, tak samo jak drzewo projektu z płaskiej listy ItemRelation.
export interface ClientNode {
  id: string
  parentId: string | null
  nodeType: ClientNodeType
  name: string
  fileSize: number | null
  createdAt: string
}

// Trafienie wyszukiwarki plików klienta — "path" to pełna ścieżka (breadcrumb) od korzenia.
export interface ClientFileSearchResult {
  id: string
  path: string
}

// What PATCH /api/items/{id}/name-texts answers with 409: the name and the translations as they
// are now, only those that differ from what the window was opened with.
export interface NameTextsConflict {
  name: string
  conflicts: { languageId: number; name: string | null }[]
}

export interface StorageInfo {
  path: string
  // false: the server does not see its files (a network disk is disconnected) and takes none.
  available: boolean
  // true: the server runs in a container and the folder is on none of its volumes.
  lostOnUpdate: boolean
  fileCount: number
  totalSizeBytes: number
}

export interface LogFile {
  date: string
  sizeBytes: number
}

export interface LogContent {
  lines: string[]
  totalLines: number
  truncated: boolean
}

export type BackupFrequency = "daily" | "weekly" | "monthly"

export interface BackupSchedule {
  enabled: boolean
  frequency: BackupFrequency
  // 0 = niedziela .. 6 = sobota, tylko dla frequency === "weekly".
  dayOfWeek: number | null
  // 1-31, tylko dla frequency === "monthly".
  dayOfMonth: number | null
  hour: number
  minute: number
  lastRunAt: string | null
  retentionCount: number
}

// Zapisany zestaw filtrów widoku "Cała baza" — prywatny dla każdego użytkownika (serwer
// zawsze bierze user_id z sesji, nigdy z ciała żądania). "filters" trzymane luźno — dokładny
// kształt narzuca DatabaseFilters we features/items/database-filters.ts.
export interface SavedFilter {
  id: string
  name: string
  filters: Record<string, unknown>
  createdAt: string
}

// Załącznik (plik dograny "z zewnątrz", np. plik CAD) — w odróżnieniu od struktury
// (item_relations) NIE jest osobnym elementem w drzewku, zarządzany tylko z panelu
// właściwości po prawej stronie.
export interface Attachment {
  id: string
  fileName: string
  fileSize: number | null
  uploadedAt: string | null
  // First and last name of whoever uploaded it (display name for accounts without them);
  // null for files from before this was recorded, or when the account was deleted.
  uploadedBy: string | null
  // "image" — zrzut modelu zrobiony przez makro CAD przy wysyłce, to on jest podglądem 3D
  // w panelu elementu (wcześniej renderowaliśmy w tym celu plik STEP w przeglądarce).
  // Wgrywany RAZEM ze STEP-em i razem z nim kasowany, zob. AttachmentEndpoints.cs.
  // "mesh" — light GLB of the model for the 3D view, made by the CAD add-on with the STEP
  // and deleted with it, like "image" (migration 087).
  role: "pdf" | "step" | "cad" | "drawing" | "image" | "mesh" | null
  // The item's revision when the file was sent; null for files from before this was recorded.
  revisionLabel: string | null
  // Changes with the stored file -- also when the server rewrites it in place, as the drawing
  // stamp does on review and release. Put into the file's URL so a preview reloads.
  version: string | null
}

// A CAD file, a drawing or an ordinary attachment (no role) that a later upload of the same revision replaced, or that was removed;
// kept only when Settings -> File storage says so (FileVersions.cs).
export interface FileVersion {
  id: string
  fileName: string
  role: "cad" | "drawing" | null
  fileSize: number | null
  revisionNumber: number | null
  revisionLabel: string | null
  uploadedAt: string | null
  uploadedBy: string | null
  replacedAt: string
  replacedBy: string | null
  currentRevision: boolean
}

export interface FileVersionsSetting {
  enabled: boolean
  // 0 = no limit.
  limit: number
  count: number
  size: number
}

// Postęp wysyłki/pobierania prowadzonego przez makro CAD — stan żyje w pamięci serwera,
// kluczowany zalogowanym użytkownikiem, więc przeglądarka pyta po prostu "co teraz robi
// moje makro?" bez znajomości jakiegokolwiek identyfikatora. Zob. TransferProgressStore.cs.
export type TransferProgressStatus = "pending" | "active" | "done" | "failed" | "skipped"

export interface TransferProgressEntry {
  key: string
  label: string
  status: TransferProgressStatus
  // Poziom zagłębienia w drzewie złożenia (0 = najwyższy), liczony na serwerze — zob.
  // ProgressTree.cs. Tylko do wcięcia; starszy serwer go nie przysyła.
  depth?: number
  // The file of this item the server is receiving right now. An item is sent as several files,
  // one after another; a new number means the next one has started. Older servers do not send it.
  file?: { number: number; percent: number } | null
}

export interface TransferProgress {
  kind: "upload" | "download"
  finished: boolean
  // Użytkownik poprosił o przerwanie (przycisk „Anuluj" w panelu). Makro zatrzymuje się
  // dopiero przed kolejnym plikiem, więc przez chwilę bieg jest anulowany, ale nie zakończony.
  cancelled: boolean
  startedAt: string
  // Liczone po stronie serwera, nie tutaj — ta sama zasada co przy itemNumberLabel.
  total: number
  done: number
  entries: TransferProgressEntry[]
}

// Prośba makra CAD o formularz, zostawiona na serwerze zamiast otwierania nowej karty —
// zob. CadRequestStore.cs. "taken" mówi makru, że jakaś otwarta karta ją podjęła; dopóki
// nie jest prawdą, makro po chwili wraca do otwierania karty (przeglądarka może być
// zamknięta).
export interface CadRequest {
  runId: string
  ticket: string
  mode: "create" | "download"
  name: string | null
  itemType: string | null
  material: string | null
  documentSize: number | null
  suggestedItemNumber: number | null
  // Komponent złożenia, nie element główny wysyłki — zob. PendingTicket.component.
  component?: boolean
  taken: boolean
}

// Dozwolony typ przesyłanego pliku (Ustawienia -> Magazyn plików): rozszerzenie z kropką, małymi
// literami, i limit w MB (null = bez limitu). Pusta lista = każdy typ.
export interface UploadRule {
  extension: string
  maxSizeMb: number | null
}

export interface UploadRulesInfo {
  rules: UploadRule[]
  // Rozszerzenia wysyłane przez makra CAD -- podpowiedź, żeby lista nie odcięła makr.
  cadMacroExtensions: string[]
}
