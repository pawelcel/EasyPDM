import { readStoredLanguage, translate } from "@/i18n/translate"
import type { TranslationKey } from "@/i18n/translations"
import { localDate } from "@/lib/local-date"
import type {
  UnreleasedItem,
  CatalogHistoryEntry,
  Attachment,
  Candidate,
  DrawingLink,
  FileVersion,
  FileVersionsSetting,
  BackupSchedule,
  UploadRule,
  UploadRulesInfo,
  BomCost,
  BomEntry,
  ImportResult,
  Client,
  ClientDetail,
  ClientFileSearchResult,
  ClientName2Detail,
  ProjectContact,
  ProjectTeam,
  AssemblyAssignees,
  MilestoneSettings,
  ItemProgress,
  ProjectMilestoneProgress,
  ProjectMilestones,
  RecycleBin,
  BomSettings,
  MyWork,
  ClientNode,
  ClientVerification,
  ClientVerificationSummary,
  ItemProblem,
  MyCandidates,
  MyProblem,
  ProblemStatus,
  CurrentUser,
  HistoryEntry,
  Item,
  ItemRelation,
  ItemStatus,
  ItemType,
  LogContent,
  LogFile,
  ManagedUser,
  Manufacturer,
  ManufacturerDetail,
  Material,
  NotificationEntry,
  NotificationPreference,
  NotificationType,
  Process,
  Project,
  ProjectAttachment,
  ProjectUserAssignment,
  RevisionComment,
  SavedFilter,
  StatusPrecheck,
  StorageInfo,
  CadRequest,
  Tag,
  TagUsage,
  MacroToken,
  DocumentLabel,
  CompanyProfile,
  ItemNameSuggestion,
  ProjectLanguage,
  TransferProgress,
  UsedInEntry,
  UserRole,
} from "./types"

// Zdarzenie globalne: dowolne wywołanie API, które dostanie 401, oznacza że sesja wygasła
// (albo nigdy nie było zalogowania) — AuthProvider nasłuchuje na to zamiast każdy komponent
// musiałby osobno sprawdzać ApiError.status.
export const UNAUTHORIZED_EVENT = "pdm:unauthorized"

const BASE = "/api"

type ProjectWriteBody = {
  name: string
  description: string | null
  clientId: number | null
  clientName2Id: number | null
  leadContactId: number | null
  closed: boolean
  startDate: string | null
  endDate: string | null
}

type ProcessWriteBody = {
  name: string
  description: string | null
  forParts: boolean
  forAssemblies: boolean
  // Język, w którym zapisuje się nazwa i opis; bez niego domyślny język dokumentacji.
  languageId?: number
}

type MaterialWriteBody = {
  name: string
  group: string | null
  subgroup: string | null
}

// Współdzielony przez osoby kontaktowe producenta i klienta (te same pola po obu stronach).
type ContactWriteBody = {
  firstName: string | null
  lastName: string | null
  phone: string | null
  position: string | null
  email: string | null
  address: string | null
}

type ClientWriteBody = {
  name: string
  location: string | null
}

export class ApiError extends Error {
  status: number

  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

const text = (key: TranslationKey, params?: Record<string, string>) => translate(readStoredLanguage(), key, params)

// No answer at all: the server or the network is gone. A change may have been saved all the same.
export class ConnectionError extends ApiError {
  constructor(saving: boolean) {
    super(0, text(saving ? "common.noAnswer" : "common.noConnection"))
  }
}

// The server is out of reach or broken, as opposed to refusing the request: what the user typed is
// not to blame, and it is not known whether it was saved.
export const isOutage = (err: unknown) => err instanceof ApiError && (err.status === 0 || err.status >= 500)

// The server's messages are in English (TECHNICAL.md). The ones of an outage can come up anywhere, to
// anybody, so these are translated.
function outageMessage(status: number, message: string): string {
  if (message.startsWith("The database is not available")) return text("common.databaseGone")
  if (message.startsWith("The file storage is not available"))
    return text("common.storageGone", { file: /named (\S+) in it/.exec(message)?.[1] ?? "" })
  if (message.startsWith("The file could not be saved in the server's file storage")) return text("common.storageFailed")
  if (message.startsWith("The server's disk is full")) return text("common.diskFull")
  if (message.startsWith("The disk of the database is full")) return text("common.databaseDiskFull")
  if (message.startsWith("A backup is being restored")) return text("common.restoreRunning")
  // A proxy in front of the server answers with a page of its own.
  return message && !message.startsWith("<") ? message : text("common.requestFailed", { status: String(status) })
}

// The item is a component of assemblies in review or released; their names, with the revision.
export class UsedInApprovedError extends ApiError {
  assemblies: string[]

  constructor(assemblies: string[]) {
    super(409, `Used in assemblies in review or released: ${assemblies.join(", ")}`)
    this.assemblies = assemblies
  }
}

// Someone changed the property since the page showed it; nothing was saved.
export class ChangedMeanwhileError extends ApiError {
  by: string | null

  constructor(by: string | null) {
    super(409, `The property was changed in the meantime${by ? ` by ${by}` : ""}.`)
    this.by = by
  }
}

// Endpointy zwracają błędy jako zwykły tekst (Results.BadRequest("..."),
// Results.Conflict("...")), nie jako JSON — dlatego czytamy body przez text(),
// nie json(), zanim rzucimy błąd.
// Results.BadRequest("...") sends the text as JSON, in quotes, which were shown with it.
function messageOf(text: string): string {
  if (!text.startsWith('"')) return text
  try {
    const message: unknown = JSON.parse(text)
    return typeof message === "string" ? message : text
  } catch {
    return text
  }
}

// Whether nothing else is answered either, so that a view that could not be read is worth reading again
// once waitForServer's own question is. With a failure of one request or of the file storage that
// question is answered at once, and the view would be read over and over.
const concernsEverything = (res: Response, message: string) =>
  res.status === 502 ||
  (res.status >= 500 && res.url.endsWith(`${BASE}/auth/me`)) ||
  message.startsWith("The database is not available") ||
  message.startsWith("A backup is being restored")

async function handleResponse<T>(res: Response): Promise<T> {
  if (!res.ok) {
    const body = await res.text().catch(() => "")
    if (res.status === 401) window.dispatchEvent(new Event(UNAUTHORIZED_EVENT))
    const message = messageOf(body)
    if (concernsEverything(res, message)) waitForServer()
    throw new ApiError(res.status, outageMessage(res.status, message))
  }
  if (res.status === 204) return undefined as T
  const body = await res.text().catch(() => {
    waitForServer()
    throw new ConnectionError(true)
  })
  return body ? (JSON.parse(body) as T) : (undefined as T)
}

// Sent after everything saved: a history on the page then reads itself again, whichever of the cards
// around it made the change.
export const SAVED_EVENT = "easypdm:saved"

// Requests that change something and have no answer yet, for the warning before the page is left.
let saves = 0
export const savesInProgress = () => saves

// Sent when the server answers again after an outage; the views read themselves anew (useReconnected).
export const RECONNECTED_EVENT = "easypdm:reconnected"
let waiting = false

function waitForServer() {
  if (waiting) return
  waiting = true
  const ask = async () => {
    try {
      const res = await window.fetch(`${BASE}/auth/me`, { cache: "no-store", signal: AbortSignal.timeout(5000) })
      if (res.status < 500) {
        waiting = false
        window.dispatchEvent(new Event(RECONNECTED_EVENT))
        window.dispatchEvent(new Event(SAVED_EVENT))
        return
      }
    } catch {
      // Still gone.
    }
    window.setTimeout(ask, 2000)
  }
  window.setTimeout(ask, 1000)
}

async function send(input: string, init: RequestInit | undefined, saving: boolean): Promise<Response> {
  try {
    const res = await window.fetch(input, init)
    if (saving && res.status >= 500) waitForServer()
    return res
  } catch (err) {
    // fetch reports a lost connection as a TypeError in every browser, with a text of its own.
    if (!(err instanceof TypeError)) throw err
    waitForServer()
    throw new ConnectionError(saving)
  }
}

async function fetch(input: string, init?: RequestInit): Promise<Response> {
  if (!init?.method || init.method === "GET") return send(input, init, false)
  saves++
  try {
    const res = await send(input, init, true)
    if (res.ok) window.dispatchEvent(new Event(SAVED_EVENT))
    return res
  } finally {
    saves--
  }
}

function json(body: unknown): RequestInit {
  return {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  }
}

export const api = {
  getProjects: () => fetch(`${BASE}/projects`).then((r) => handleResponse<Project[]>(r)),

  createProject: (body: ProjectWriteBody) =>
    fetch(`${BASE}/projects`, json(body)).then((r) => handleResponse<Project>(r)),

  updateProject: (id: string, body: ProjectWriteBody) =>
    fetch(`${BASE}/projects/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<Project>(r)),

  // Rusza WYŁĄCZNIE flagę "zamknięty" — przycisk stoi w belce nad drzewem, poza formularzem
  // właściwości, więc wysyłanie całego obiektu projektu wyścigałoby się z zapisem pola, z
  // którego użytkownik właśnie kliknął (zob. komentarz przy endpoincie).
  setProjectClosed: (id: string, closed: boolean) =>
    fetch(`${BASE}/projects/${id}/closed`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ closed }),
    }).then((r) => handleResponse<{ id: string; closed: boolean }>(r)),

  // Języki projektu — osobno od pełnego formularza, z tego samego powodu co "zamknięty".
  setProjectLanguages: (
    id: string,
    body: { mainLanguageId: number; multilingual: boolean; languageIds: number[] }
  ) =>
    fetch(`${BASE}/projects/${id}/languages`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  deleteProject: (id: string) =>
    fetch(`${BASE}/projects/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getProjectUsers: () =>
    fetch(`${BASE}/project-users`).then((r) => handleResponse<ProjectUserAssignment[]>(r)),

  grantProjectAccess: (projectId: string, userId: string) =>
    fetch(`${BASE}/projects/${projectId}/users/${userId}`, { method: "POST" }).then((r) =>
      handleResponse<void>(r)
    ),

  revokeProjectAccess: (projectId: string, userId: string) =>
    fetch(`${BASE}/projects/${projectId}/users/${userId}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),

  // Kilka tagów = element musi mieć wszystkie (zob. GET /api/items).
  // treeOf: everything a project's tree can show -- its items and the components reachable from
  // them, also those that belong to other projects.
  getItems: (params: { search?: string; tags?: string[]; projectId?: string; treeOf?: string }) => {
    const query = new URLSearchParams()
    if (params.search) query.set("search", params.search)
    for (const tag of params.tags ?? []) query.append("tag", tag)
    if (params.projectId) query.set("projectId", params.projectId)
    if (params.treeOf) query.set("treeOf", params.treeOf)
    const qs = query.toString()
    return fetch(`${BASE}/items${qs ? `?${qs}` : ""}`).then((r) => handleResponse<Item[]>(r))
  },

  // "Cała baza": pierwsze `limit` pasujących; truncated = coś zostało pominięte (serwer ustawia
  // nagłówek X-Truncated), więc trzeba zawęzić wyszukiwanie.
  getItemsPage: async (params: { search?: string; tags?: string[]; limit: number }) => {
    const query = new URLSearchParams()
    if (params.search) query.set("search", params.search)
    for (const tag of params.tags ?? []) query.append("tag", tag)
    query.set("limit", String(params.limit))
    const res = await fetch(`${BASE}/items?${query.toString()}`)
    const items = await handleResponse<Item[]>(res)
    return { items, truncated: res.headers.get("X-Truncated") === "true" }
  },

  // The first matches for a picker: the item whose number was typed, then the newest ones.
  findItems: (params: { search: string; itemTypes: ItemType[]; limit: number }) => {
    const query = new URLSearchParams({ sort: "number", limit: String(params.limit) })
    if (params.search) query.set("search", params.search)
    for (const type of params.itemTypes) query.append("itemType", type)
    return fetch(`${BASE}/items?${query.toString()}`).then((r) => handleResponse<Item[]>(r))
  },

  getItemByNumber: (itemNumber: number) =>
    fetch(`${BASE}/items/by-number/${itemNumber}`).then((r) => handleResponse<Item>(r)),

  getItem: (id: string) => fetch(`${BASE}/items/${id}`).then((r) => handleResponse<Item>(r)),

  uploadItem: (projectId: string, formData: FormData) =>
    fetch(`${BASE}/projects/${projectId}/items`, { method: "POST", body: formData }).then((r) =>
      handleResponse<{ id: string }>(r)
    ),

  createNode: (
    projectId: string,
    body: {
      name: string
      itemType: ItemType
      properties?: Record<string, unknown>
      parentId?: string | null
      ticket?: string
      exportStep?: boolean
      exportPdf?: boolean
    }
  ) =>
    fetch(`${BASE}/projects/${projectId}/nodes`, json(body)).then((r) =>
      handleResponse<{ id: string; itemNumber: number | null }>(r)
    ),

  // Sama nazwa (Node)Request co createNode, ale bez projektu w ogóle — element trafia do
  // bazy (i, jeśli podano parentId, do BOM-u tego rodzica) z project_id = NULL, widoczny
  // wyłącznie przez "Cała baza". Backend checkboxa "Dodaj do projektu" w AddNodeDialog.
  createNodeWithoutProject: (body: {
    name: string
    itemType: ItemType
    properties?: Record<string, unknown>
    parentId?: string | null
    ticket?: string
    exportStep?: boolean
    exportPdf?: boolean
  }) =>
    fetch(`${BASE}/nodes`, json(body)).then((r) =>
      handleResponse<{ id: string; itemNumber: number | null }>(r)
    ),

  // Druga (obok createNode z ticket) droga dopełnienia biletu z makra CAD — wskazuje JUŻ
  // ISTNIEJĄCY element zamiast tworzenia nowego (zob. pending-create-ticket.ts). Używane
  // przez oba tryby biletu: "create" (dogranie pliku do istniejącego, exportStep/exportPdf
  // mają znaczenie) i "download" (wskazanie, co pobrać — oba pomijane, nieistotne).
  // Nic nie tworzy — tylko mówi makru, o który element chodzi.
  attachExistingToTicket: (ticket: string, itemId: string, exportStep?: boolean, exportPdf?: boolean, drawingFile?: boolean) =>
    fetch(`${BASE}/create-tickets/${ticket}/attach-existing`, json({ itemId, exportStep, exportPdf, drawingFile })).then(
      (r) => handleResponse<void>(r)
    ),

  // Dopełnienie biletu "wybór elementu dla rysunku SolidWorks" (zob. pending-drawing-ticket.ts)
  // -- makro znalazło kilku kandydatów po drzewie widoków rysunku i nie potrafiło samo
  // rozstrzygnąć, do którego podpiąć plik, więc otworzyło przeglądarkę z listą do wyboru.
  getDeviceLogin: (code: string) =>
    fetch(`${BASE}/auth/device/${encodeURIComponent(code)}`).then((r) =>
      handleResponse<{ userCode: string; client: string; createdAt: string; address: string | null; sameAddress: boolean }>(r)
    ),

  approveDeviceLogin: (code: string) =>
    fetch(`${BASE}/auth/device/${encodeURIComponent(code)}/approve`, { method: "POST" }).then((r) =>
      handleResponse<{ client: string }>(r)
    ),

  denyDeviceLogin: (code: string) =>
    fetch(`${BASE}/auth/device/${encodeURIComponent(code)}/deny`, { method: "POST" }).then((r) =>
      handleResponse<void>(r)
    ),

  resolveDrawingTicket: (ticket: string, itemId: string, exportPdf: boolean) =>
    fetch(`${BASE}/drawing-tickets/${ticket}/resolve`, json({ itemId, exportPdf })).then((r) =>
      handleResponse<void>(r)
    ),

  // With the recycle bin on, the item (and what goes with it) lands in the bin; recycleBin says which.
  deleteItem: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}`, { method: "DELETE" }).then(async (r) => {
      if (r.status === 409) {
        const body = (await r.clone().json().catch(() => null)) as { assemblies?: string[] } | null
        if (body?.assemblies) throw new UsedInApprovedError(body.assemblies)
      }
      return handleResponse<{ deletedCount: number; recycleBin: boolean; recycleBinDays?: number }>(r)
    }),

  getBomSettings: () => fetch(`${BASE}/settings/bom`).then((r) => handleResponse<BomSettings>(r)),

  setBomHiddenColumns: (hidden: string[]) =>
    fetch(`${BASE}/settings/bom`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ hidden }),
    }).then((r) => handleResponse<BomSettings>(r)),

  // Other items of the same project and kind named the same, which lack some of this item's name
  // translations; POST gives them the missing ones.
  getNamesakesWithoutTranslation: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/name-texts/others`).then((r) => handleResponse<{ count: number }>(r)),

  passNameTranslationsToNamesakes: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/name-texts/others`, { method: "POST" }).then((r) =>
      handleResponse<{ updated: number }>(r)
    ),

  getRecycleBin: () => fetch(`${BASE}/recycle-bin`).then((r) => handleResponse<RecycleBin>(r)),

  restoreRecycleBinEntry: (entryId: string) =>
    fetch(`${BASE}/recycle-bin/${entryId}/restore`, { method: "POST" }).then((r) => handleResponse<{ linksLeftOut: number; releasedLinksLeftOut: number }>(r)),

  deleteRecycleBinEntry: (entryId: string) =>
    fetch(`${BASE}/recycle-bin/${entryId}`, { method: "DELETE" }).then((r) => handleResponse<{ deletedCount: number }>(r)),

  emptyRecycleBin: () =>
    fetch(`${BASE}/recycle-bin`, { method: "DELETE" }).then((r) => handleResponse<{ deletedCount: number }>(r)),

  setRecycleBinDays: (days: number) =>
    fetch(`${BASE}/settings/recycle-bin`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ days }),
    }).then((r) => handleResponse<{ days: number }>(r)),

  duplicateItem: (
    itemId: string,
    structure?: { parentId: string | null; insertAfterOriginal: true }
  ) =>
    fetch(
      `${BASE}/items/${itemId}/duplicate`,
      json(structure ?? { parentId: null, insertAfterOriginal: false })
    ).then((r) => handleResponse<{ id: string; itemNumber: number | null }>(r)),

  setShowInTree: (itemId: string, showInTree: boolean) =>
    fetch(`${BASE}/items/${itemId}/visibility`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ showInTree }),
    }).then((r) => handleResponse<void>(r)),

  moveItemToProject: (itemId: string, projectId: string | null) =>
    fetch(`${BASE}/items/${itemId}/project`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ projectId }),
    }).then((r) => handleResponse<void>(r)),

  renameItem: (itemId: string, name: string) =>
    fetch(`${BASE}/items/${itemId}/name`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }).then((r) => handleResponse<void>(r)),

  // promoteChildren — zgoda użytkownika na pociągnięcie w górę statusu bezpośrednich
  // komponentów Złożenia (zob. getStatusPrecheck). Domyślnie false: bez jawnej zgody serwer
  // odmawia zamiast po cichu zmieniać cudze elementy.
  setStatus: (itemId: string, status: ItemStatus, comment?: string, promoteChildren = false) =>
    fetch(`${BASE}/items/${itemId}/status`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ status, comment: comment || null, promoteChildren }),
    }).then((r) => handleResponse<{ status: ItemStatus; revisionNumber: number | null }>(r)),

  getStatusPrecheck: (itemId: string, target: "sprawdzany" | "wydany") =>
    fetch(`${BASE}/items/${itemId}/status-precheck?target=${target}`).then((r) =>
      handleResponse<StatusPrecheck>(r)
    ),

  getRevisionComments: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/revisions`).then((r) => handleResponse<RevisionComment[]>(r)),

  getItemHistory: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/history`).then((r) => handleResponse<HistoryEntry[]>(r)),

  // path: "projects/<id>", "clients/<id>", "materials/<id>", ... or a whole catalog: "materials".
  getCatalogHistory: (path: string) =>
    fetch(`${BASE}/${path}/history`).then((r) => handleResponse<CatalogHistoryEntry[]>(r)),

  getUsedIn: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/used-in`).then((r) => handleResponse<UsedInEntry[]>(r)),

  getNotifications: () =>
    fetch(`${BASE}/notifications`).then((r) =>
      handleResponse<{ unreadCount: number; items: NotificationEntry[] }>(r)
    ),

  markNotificationRead: (id: string) =>
    fetch(`${BASE}/notifications/${id}/read`, { method: "POST" }).then((r) => handleResponse<void>(r)),

  markAllNotificationsRead: () =>
    fetch(`${BASE}/notifications/read-all`, { method: "POST" }).then((r) => handleResponse<void>(r)),

  deleteNotification: (id: string) =>
    fetch(`${BASE}/notifications/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  deleteAllNotifications: () =>
    fetch(`${BASE}/notifications`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getNotificationPreferences: () =>
    fetch(`${BASE}/notification-preferences`).then((r) => handleResponse<NotificationPreference[]>(r)),

  updateNotificationPreference: (type: NotificationType, enabled: boolean) =>
    fetch(`${BASE}/notification-preferences`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ type, enabled }),
    }).then((r) => handleResponse<void>(r)),

  lockItem: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/lock`, { method: "POST" }).then((r) =>
      handleResponse<{ ownerId: string; ownerLocked: boolean }>(r)
    ),

  releaseItem: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/release`, { method: "POST" }).then((r) =>
      handleResponse<{ ownerId: string | null; ownerLocked: boolean }>(r)
    ),

  fileDownloadUrl: (itemId: string) => `${BASE}/items/${itemId}/file`,

  getTags: () => fetch(`${BASE}/tags`).then((r) => handleResponse<Tag[]>(r)),

  getProjectLanguages: () =>
    fetch(`${BASE}/project-languages`).then((r) => handleResponse<ProjectLanguage[]>(r)),

  addProjectLanguage: (body: { name: string; code: string }) =>
    fetch(`${BASE}/project-languages`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<{ id: number }>(r)),

  updateProjectLanguage: (id: number, body: { name: string; code: string }) =>
    fetch(`${BASE}/project-languages/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  setDefaultProjectLanguage: (id: number) =>
    fetch(`${BASE}/project-languages/${id}/default`, { method: "PUT" }).then((r) => handleResponse<void>(r)),

  removeProjectLanguage: (id: number) =>
    fetch(`${BASE}/project-languages/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getItemNames: (languageId: number, itemType: "part" | "assembly", search: string) =>
    fetch(
      `${BASE}/item-names?languageId=${languageId}&itemType=${itemType}&search=${encodeURIComponent(search)}`
    ).then((r) => handleResponse<ItemNameSuggestion[]>(r)),

  getCompany: () => fetch(`${BASE}/settings/company`).then((r) => handleResponse<CompanyProfile>(r)),

  setCompanyName: (name: string) =>
    fetch(`${BASE}/settings/company`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }).then((r) => handleResponse<void>(r)),

  uploadCompanyLogo: (file: File) => {
    const form = new FormData()
    form.append("file", file)
    return fetch(`${BASE}/settings/company/logo`, { method: "PUT", body: form }).then((r) => handleResponse<void>(r))
  },

  removeCompanyLogo: () =>
    fetch(`${BASE}/settings/company/logo`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  // Znacznik czasu w adresie omija pamięć podręczną przeglądarki po wgraniu nowego logo.
  companyLogoUrl: (version: string | null) => `${BASE}/settings/company/logo?v=${encodeURIComponent(version ?? "")}`,

  getDocumentLabels: (languageId: number) =>
    fetch(`${BASE}/document-labels/${languageId}`).then((r) => handleResponse<DocumentLabel[]>(r)),

  // Pusty tekst przywraca podpis wbudowany.
  setDocumentLabels: (languageId: number, labels: Record<string, string>) =>
    fetch(`${BASE}/document-labels/${languageId}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ labels }),
    }).then((r) => handleResponse<void>(r)),

  getMacroTokens: () => fetch(`${BASE}/macro-tokens`).then((r) => handleResponse<MacroToken[]>(r)),

  revokeMacroToken: (id: string) =>
    fetch(`${BASE}/macro-tokens/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getTagUsage: () => fetch(`${BASE}/settings/tags`).then((r) => handleResponse<TagUsage[]>(r)),

  deleteTagEverywhere: (name: string) =>
    fetch(`${BASE}/settings/tags/${encodeURIComponent(name)}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),

  addTag: (itemId: string, name: string) =>
    fetch(`${BASE}/items/${itemId}/tags`, json({ name })).then((r) => handleResponse<void>(r)),

  removeTag: (itemId: string, tagName: string) =>
    fetch(`${BASE}/items/${itemId}/tags/${encodeURIComponent(tagName)}`, {
      method: "DELETE",
    }).then((r) => handleResponse<void>(r)),

  // Single translations of an item's name, each with what it was when the window was opened. 409
  // (its body: NameTextsConflict as JSON) when someone has changed one of them, or the name, since.
  updateNameTexts: (
    itemId: string,
    forName: string,
    changes: { languageId: number; name: string; was: string }[]
  ) =>
    fetch(`${BASE}/items/${itemId}/name-texts`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ forName, changes }),
    }).then((r) => handleResponse<void>(r)),

  // `shown`: the properties as the page shows them. One of `props` that is different by now is not
  // overwritten (ChangedMeanwhileError). The date of a price is set anew each time.
  updateProperties: (itemId: string, props: Record<string, unknown>, shown: Record<string, unknown>) =>
    fetch(`${BASE}/items/${itemId}/properties`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        ...props,
        _was: Object.fromEntries(
          Object.keys(props)
            .filter((key) => key !== "priceDate")
            .map((key) => [key, shown[key] ?? null])
        ),
      }),
      // Typ jest opcjonalny CELOWO: handleResponse zwraca undefined dla odpowiedzi bez treści,
      // a ten endpoint zwracał puste 200 do wersji 0.4.1 — front musi to przeżyć, bo nowy
      // wwwroot bywa serwowany przez jeszcze nieprzeładowany, starszy proces API.
    }).then(async (r) => {
      if (r.status === 409) {
        const body = (await r.clone().json().catch(() => null)) as { error?: string; by?: string | null } | null
        if (body?.error === "changedMeanwhile") throw new ChangedMeanwhileError(body.by ?? null)
      }
      return handleResponse<{ prefixRecalculated: boolean } | undefined>(r)
    }),

  deleteProperty: (itemId: string, key: string) =>
    fetch(`${BASE}/items/${itemId}/properties/${encodeURIComponent(key)}`, {
      method: "DELETE",
    }).then((r) => handleResponse<void>(r)),

  getProjectRelations: (projectId: string) =>
    fetch(`${BASE}/projects/${projectId}/relations`).then((r) =>
      handleResponse<ItemRelation[]>(r)
    ),

  // W odróżnieniu od getProjectRelations (całe drzewko jednego projektu naraz) — bezpośrednie
  // dzieci JEDNEGO elementu jako pełne obiekty Item, do widoków bez wcześniej załadowanego
  // drzewka relacji (np. "Cała baza", gdzie zaznaczony element może być z dowolnego projektu).
  getItemChildren: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/children`).then((r) =>
      handleResponse<{ item: Item; quantity: number; position: number }[]>(r)
    ),

  addChild: (parentId: string, childId: string, quantity: number) =>
    fetch(`${BASE}/items/${parentId}/children`, json({ childId, quantity })).then((r) =>
      handleResponse<void>(r)
    ),

  removeChild: (parentId: string, childId: string) =>
    fetch(`${BASE}/items/${parentId}/children/${childId}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),

  setChildPosition: (parentId: string, childId: string, position: number) =>
    fetch(`${BASE}/items/${parentId}/children/${childId}/position`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ position }),
    }).then((r) => handleResponse<void>(r)),

  reorderChildren: (parentId: string, childIds: string[]) =>
    fetch(`${BASE}/items/${parentId}/children/reorder`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ childIds }),
    }).then((r) => handleResponse<void>(r)),

  reorderRoots: (projectId: string, itemIds: string[]) =>
    fetch(`${BASE}/projects/${projectId}/roots/reorder`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ itemIds }),
    }).then((r) => handleResponse<void>(r)),

  getBom: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/bom`).then((r) => handleResponse<BomEntry[]>(r)),

  getBomCost: (itemId: string) => fetch(`${BASE}/items/${itemId}/bom/cost`).then((r) => handleResponse<BomCost>(r)),

  // Items that already have this order number from this manufacturer.
  getSameOrderNumber: (number: string, manufacturer: string, except?: string) => {
    const query = new URLSearchParams({ number, manufacturer })
    if (except) query.set("except", except)
    return fetch(`${BASE}/items/same-order-number?${query}`).then((r) => handleResponse<{ id: string; label: string }[]>(r))
  },

  importTemplateUrl: (language: string) => `${BASE}/import/items/template?language=${language}`,

  // Without save the server only says what the file would do.
  importItems: (file: File, projectId: string, language: string, save: boolean) => {
    const form = new FormData()
    form.append("file", file)
    form.append("projectId", projectId)
    form.append("language", language)
    form.append("save", String(save))
    return fetch(`${BASE}/import/items`, { method: "POST", body: form }).then((r) => handleResponse<ImportResult>(r))
  },

  bomCsvUrl: (itemId: string) => `${BASE}/items/${itemId}/bom/csv`,

  bomAggregatedCsvUrl: (itemId: string) => `${BASE}/items/${itemId}/bom/aggregated-csv`,

  getItemDocumentationExtensions: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/documentation/extensions`).then((r) => handleResponse<string[]>(r)),

  getItemDocumentationUnreleased: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/documentation/unreleased`).then((r) => handleResponse<UnreleasedItem[]>(r)),

  itemDocumentationUrl: (itemId: string, extensions: string[], bom: string[], releasedOnly: boolean) =>
    `${BASE}/items/${itemId}/documentation?${[
      ...extensions.map((e) => `ext=${encodeURIComponent(e)}`),
      ...bom.map((b) => `bom=${encodeURIComponent(b)}`),
      ...(releasedOnly ? ["releasedOnly=true"] : []),
      `date=${encodeURIComponent(localDate())}`,
    ].join("&")}`,

  getProjectDocumentationExtensions: (projectId: string) =>
    fetch(`${BASE}/projects/${projectId}/documentation/extensions`).then((r) => handleResponse<string[]>(r)),

  getProjectDocumentationUnreleased: (projectId: string) =>
    fetch(`${BASE}/projects/${projectId}/documentation/unreleased`).then((r) => handleResponse<UnreleasedItem[]>(r)),

  projectDocumentationUrl: (projectId: string, extensions: string[], releasedOnly: boolean) =>
    `${BASE}/projects/${projectId}/documentation?${[
      ...extensions.map((e) => `ext=${encodeURIComponent(e)}`),
      ...(releasedOnly ? ["releasedOnly=true"] : []),
      `date=${encodeURIComponent(localDate())}`,
    ].join("&")}`,

  getMaterials: () => fetch(`${BASE}/materials`).then((r) => handleResponse<Material[]>(r)),

  addMaterial: (body: MaterialWriteBody) =>
    fetch(`${BASE}/materials`, json(body)).then((r) => handleResponse<{ id: number }>(r)),

  updateMaterial: (id: number, body: MaterialWriteBody) =>
    fetch(`${BASE}/materials/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  removeMaterial: (id: number) =>
    fetch(`${BASE}/materials/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getProcesses: () => fetch(`${BASE}/processes`).then((r) => handleResponse<Process[]>(r)),

  addProcess: (body: ProcessWriteBody) =>
    fetch(`${BASE}/processes`, json(body)).then((r) => handleResponse<{ id: number }>(r)),

  updateProcess: (id: number, body: ProcessWriteBody) =>
    fetch(`${BASE}/processes/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  setProcessTexts: (id: number, texts: { languageId: number; name: string; description: string | null }[]) =>
    fetch(`${BASE}/processes/${id}/texts`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ texts }),
    }).then((r) => handleResponse<void>(r)),

  removeProcess: (id: number) =>
    fetch(`${BASE}/processes/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getManufacturers: (search?: string) =>
    fetch(`${BASE}/manufacturers${search ? `?search=${encodeURIComponent(search)}` : ""}`).then(
      (r) => handleResponse<Manufacturer[]>(r)
    ),

  getManufacturer: (id: number) =>
    fetch(`${BASE}/manufacturers/${id}`).then((r) => handleResponse<ManufacturerDetail>(r)),

  createManufacturer: (name: string) =>
    fetch(`${BASE}/manufacturers`, json({ name })).then((r) => handleResponse<{ id: number }>(r)),

  updateManufacturer: (id: number, name: string) =>
    fetch(`${BASE}/manufacturers/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }).then((r) => handleResponse<void>(r)),

  removeManufacturer: (id: number) =>
    fetch(`${BASE}/manufacturers/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  addManufacturerContact: (manufacturerId: number, body: ContactWriteBody) =>
    fetch(`${BASE}/manufacturers/${manufacturerId}/contacts`, json(body)).then((r) =>
      handleResponse<{ id: number }>(r)
    ),

  updateManufacturerContact: (manufacturerId: number, contactId: number, body: ContactWriteBody) =>
    fetch(`${BASE}/manufacturers/${manufacturerId}/contacts/${contactId}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  removeManufacturerContact: (manufacturerId: number, contactId: number) =>
    fetch(`${BASE}/manufacturers/${manufacturerId}/contacts/${contactId}`, {
      method: "DELETE",
    }).then((r) => handleResponse<void>(r)),

  addManufacturerProductType: (manufacturerId: number, name: string) =>
    fetch(`${BASE}/manufacturers/${manufacturerId}/product-types`, json({ name })).then((r) =>
      handleResponse<{ id: number }>(r)
    ),

  updateManufacturerProductType: (manufacturerId: number, typeId: number, name: string) =>
    fetch(`${BASE}/manufacturers/${manufacturerId}/product-types/${typeId}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }).then((r) => handleResponse<void>(r)),

  removeManufacturerProductType: (manufacturerId: number, typeId: number) =>
    fetch(`${BASE}/manufacturers/${manufacturerId}/product-types/${typeId}`, {
      method: "DELETE",
    }).then((r) => handleResponse<void>(r)),

  addManufacturerProductSubtype: (manufacturerId: number, typeId: number, name: string) =>
    fetch(`${BASE}/manufacturers/${manufacturerId}/product-types/${typeId}/subtypes`, json({ name })).then(
      (r) => handleResponse<{ id: number }>(r)
    ),

  updateManufacturerProductSubtype: (
    manufacturerId: number,
    typeId: number,
    subtypeId: number,
    name: string
  ) =>
    fetch(`${BASE}/manufacturers/${manufacturerId}/product-types/${typeId}/subtypes/${subtypeId}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }).then((r) => handleResponse<void>(r)),

  removeManufacturerProductSubtype: (manufacturerId: number, typeId: number, subtypeId: number) =>
    fetch(`${BASE}/manufacturers/${manufacturerId}/product-types/${typeId}/subtypes/${subtypeId}`, {
      method: "DELETE",
    }).then((r) => handleResponse<void>(r)),

  getClients: (search?: string) =>
    fetch(`${BASE}/clients${search ? `?search=${encodeURIComponent(search)}` : ""}`).then((r) =>
      handleResponse<Client[]>(r)
    ),

  getClient: (id: number) => fetch(`${BASE}/clients/${id}`).then((r) => handleResponse<ClientDetail>(r)),

  createClient: (body: ClientWriteBody) =>
    fetch(`${BASE}/clients`, json(body)).then((r) => handleResponse<{ id: number }>(r)),

  updateClient: (id: number, body: ClientWriteBody) =>
    fetch(`${BASE}/clients/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  removeClient: (id: number) =>
    fetch(`${BASE}/clients/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  addClientContact: (clientId: number, body: ContactWriteBody) =>
    fetch(`${BASE}/clients/${clientId}/contacts`, json(body)).then((r) =>
      handleResponse<{ id: number }>(r)
    ),

  updateClientContact: (clientId: number, contactId: number, body: ContactWriteBody) =>
    fetch(`${BASE}/clients/${clientId}/contacts/${contactId}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  removeClientContact: (clientId: number, contactId: number) =>
    fetch(`${BASE}/clients/${clientId}/contacts/${contactId}`, {
      method: "DELETE",
    }).then((r) => handleResponse<void>(r)),

  addClientName2: (clientId: number, name2: string) =>
    fetch(`${BASE}/clients/${clientId}/name2`, json({ name2 })).then((r) =>
      handleResponse<{ id: number }>(r)
    ),

  getProjectContacts: (projectId: string) =>
    fetch(`${BASE}/projects/${projectId}/contacts`).then((r) => handleResponse<ProjectContact[]>(r)),

  addProjectContact: (projectId: string, contactId: number, role: string) =>
    fetch(`${BASE}/projects/${projectId}/contacts`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ contactId, role }),
    }).then((r) => handleResponse<{ id: number }>(r)),

  updateProjectContactRole: (projectId: string, id: number, role: string) =>
    fetch(`${BASE}/projects/${projectId}/contacts/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ role }),
    }).then((r) => handleResponse<void>(r)),

  removeProjectContact: (projectId: string, id: number) =>
    fetch(`${BASE}/projects/${projectId}/contacts/${id}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),

  getProjectTeam: (projectId: string) =>
    fetch(`${BASE}/projects/${projectId}/team`).then((r) => handleResponse<ProjectTeam>(r)),

  setProjectLeadUser: (projectId: string, userId: string | null) =>
    fetch(`${BASE}/projects/${projectId}/lead-user`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ userId }),
    }).then((r) => handleResponse<void>(r)),

  addProjectTeamMember: (projectId: string, userId: string, role: string) =>
    fetch(`${BASE}/projects/${projectId}/team`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ userId, role }),
    }).then((r) => handleResponse<{ id: number }>(r)),

  updateProjectTeamRole: (projectId: string, id: number, role: string) =>
    fetch(`${BASE}/projects/${projectId}/team/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ role }),
    }).then((r) => handleResponse<void>(r)),

  removeProjectTeamMember: (projectId: string, id: number) =>
    fetch(`${BASE}/projects/${projectId}/team/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getMyWork: () => fetch(`${BASE}/my-work`).then((r) => handleResponse<MyWork>(r)),

  addProgress: (itemId: string, note: string, percent: number, milestoneId: number | null = null) =>
    fetch(`${BASE}/items/${itemId}/progress`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ note, percent, milestoneId }),
    }).then((r) => handleResponse<{ id: number }>(r)),

  skipMilestone: (itemId: string, milestoneId: number, skipped: boolean) =>
    fetch(`${BASE}/items/${itemId}/milestones/${milestoneId}/skip`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ skipped }),
    }).then((r) => handleResponse<void>(r)),

  getItemProgress: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/progress`).then((r) => handleResponse<ItemProgress>(r)),

  getProjectMilestones: (projectId: string) =>
    fetch(`${BASE}/projects/${projectId}/milestones`).then((r) => handleResponse<ProjectMilestones>(r)),

  addProjectMilestone: (projectId: string, name: string) =>
    fetch(`${BASE}/projects/${projectId}/milestones`, json({ name })).then((r) => handleResponse<ProjectMilestones>(r)),

  renameProjectMilestone: (projectId: string, milestoneId: number, name: string) =>
    fetch(`${BASE}/projects/${projectId}/milestones/${milestoneId}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }).then((r) => handleResponse<ProjectMilestones>(r)),

  deleteProjectMilestone: (projectId: string, milestoneId: number) =>
    fetch(`${BASE}/projects/${projectId}/milestones/${milestoneId}`, { method: "DELETE" }).then((r) =>
      handleResponse<ProjectMilestones>(r)
    ),

  // disabled: switch one of the company's milestones off/on here; dueDate: "YYYY-MM-DD", "" clears it.
  updateProjectMilestone: (projectId: string, milestoneId: number, change: { disabled?: boolean; dueDate?: string }) =>
    fetch(`${BASE}/projects/${projectId}/milestones/${milestoneId}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(change),
    }).then((r) => handleResponse<ProjectMilestones>(r)),

  reorderProjectMilestones: (projectId: string, ids: number[]) =>
    fetch(`${BASE}/projects/${projectId}/milestones/order`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ids }),
    }).then((r) => handleResponse<ProjectMilestones>(r)),

  setProjectMilestonesEnabled: (projectId: string, enabled: boolean) =>
    fetch(`${BASE}/projects/${projectId}/milestones-enabled`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled }),
    }).then((r) => handleResponse<ProjectMilestones>(r)),

  getProjectMilestoneProgress: (projectId: string) =>
    fetch(`${BASE}/projects/${projectId}/milestone-progress`).then((r) => handleResponse<ProjectMilestoneProgress>(r)),

  getMilestones: () => fetch(`${BASE}/settings/milestones`).then((r) => handleResponse<MilestoneSettings>(r)),

  setMilestonesEnabled: (enabled: boolean) =>
    fetch(`${BASE}/settings/milestones`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled }),
    }).then((r) => handleResponse<MilestoneSettings>(r)),

  addMilestone: (texts: { languageId: number; name: string }[]) =>
    fetch(`${BASE}/settings/milestones`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ texts }),
    }).then((r) => handleResponse<MilestoneSettings>(r)),

  updateMilestone: (id: number, texts: { languageId: number; name: string }[]) =>
    fetch(`${BASE}/settings/milestones/${id}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ texts }),
    }).then((r) => handleResponse<MilestoneSettings>(r)),

  deleteMilestone: (id: number) =>
    fetch(`${BASE}/settings/milestones/${id}`, { method: "DELETE" }).then((r) => handleResponse<MilestoneSettings>(r)),

  reorderMilestones: (ids: number[]) =>
    fetch(`${BASE}/settings/milestones/order`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ids }),
    }).then((r) => handleResponse<MilestoneSettings>(r)),

  deleteProgress: (id: number) =>
    fetch(`${BASE}/progress/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  reviewProgress: (id: number, status: "accepted" | "remarks", comment: string) =>
    fetch(`${BASE}/progress/${id}/review`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ status, comment }),
    }).then((r) => handleResponse<void>(r)),

  getProgressPolicy: () =>
    fetch(`${BASE}/settings/progress-policy`).then((r) => handleResponse<{ deleteMinutes: number }>(r)),

  setProgressPolicy: (deleteMinutes: number) =>
    fetch(`${BASE}/settings/progress-policy`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ deleteMinutes }),
    }).then((r) => handleResponse<{ deleteMinutes: number }>(r)),

  getAssemblyAssignees: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/assignees`).then((r) => handleResponse<AssemblyAssignees>(r)),

  addAssemblyAssignee: (itemId: string, userId: string) =>
    fetch(`${BASE}/items/${itemId}/assignees`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ userId }),
    }).then((r) => handleResponse<void>(r)),

  setAssemblyAssigneeLead: (itemId: string, userId: string, isLead: boolean) =>
    fetch(`${BASE}/items/${itemId}/assignees/${userId}/lead`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ isLead }),
    }).then((r) => handleResponse<void>(r)),

  removeAssemblyAssignee: (itemId: string, userId: string) =>
    fetch(`${BASE}/items/${itemId}/assignees/${userId}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getClientName2: (clientId: number, name2Id: number) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}`).then((r) =>
      handleResponse<ClientName2Detail>(r)
    ),

  updateClientName2: (clientId: number, name2Id: number, body: { name2: string; location: string | null }) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  removeClientName2: (clientId: number, name2Id: number) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}`, {
      method: "DELETE",
    }).then((r) => handleResponse<void>(r)),

  addClientName2Contact: (clientId: number, name2Id: number, body: ContactWriteBody) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}/contacts`, json(body)).then((r) =>
      handleResponse<{ id: number }>(r)
    ),

  updateClientName2Contact: (clientId: number, name2Id: number, contactId: number, body: ContactWriteBody) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}/contacts/${contactId}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  removeClientName2Contact: (clientId: number, name2Id: number, contactId: number) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}/contacts/${contactId}`, {
      method: "DELETE",
    }).then((r) => handleResponse<void>(r)),

  getClientNodes: (clientId: number) =>
    fetch(`${BASE}/clients/${clientId}/nodes`).then((r) => handleResponse<ClientNode[]>(r)),

  createClientFolder: (clientId: number, parentId: string | null, name: string) =>
    fetch(`${BASE}/clients/${clientId}/nodes/folder`, json({ parentId, name })).then((r) =>
      handleResponse<ClientNode>(r)
    ),

  uploadClientFile: (clientId: number, parentId: string | null, file: File) => {
    const formData = new FormData()
    formData.append("file", file)
    if (parentId) formData.append("parentId", parentId)
    return fetch(`${BASE}/clients/${clientId}/nodes/file`, { method: "POST", body: formData }).then(
      (r) => handleResponse<ClientNode>(r)
    )
  },

  renameClientNode: (clientId: number, nodeId: string, name: string) =>
    fetch(`${BASE}/clients/${clientId}/nodes/${nodeId}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }).then((r) => handleResponse<void>(r)),

  removeClientNode: (clientId: number, nodeId: string) =>
    fetch(`${BASE}/clients/${clientId}/nodes/${nodeId}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),

  clientNodeDownloadUrl: (clientId: number, nodeId: string) => `${BASE}/clients/${clientId}/nodes/${nodeId}/file`,

  searchClientFiles: (clientId: number, query: string) =>
    fetch(`${BASE}/clients/${clientId}/nodes/search?query=${encodeURIComponent(query)}`).then((r) =>
      handleResponse<ClientFileSearchResult[]>(r)
    ),

  // Węzły WŁASNE jednej Nazwy 2 -- lustro powyższych, tylko ze ścieżką przez
  // /name2/{name2Id}/, niewidoczne gdzie indziej (w odróżnieniu od węzłów klienta, które
  // są odziedziczone -- tylko do odczytu -- przez każdą jego Nazwę 2).
  getClientName2Nodes: (clientId: number, name2Id: number) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}/nodes`).then((r) => handleResponse<ClientNode[]>(r)),

  createClientName2Folder: (clientId: number, name2Id: number, parentId: string | null, name: string) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}/nodes/folder`, json({ parentId, name })).then((r) =>
      handleResponse<ClientNode>(r)
    ),

  uploadClientName2File: (clientId: number, name2Id: number, parentId: string | null, file: File) => {
    const formData = new FormData()
    formData.append("file", file)
    if (parentId) formData.append("parentId", parentId)
    return fetch(`${BASE}/clients/${clientId}/name2/${name2Id}/nodes/file`, { method: "POST", body: formData }).then(
      (r) => handleResponse<ClientNode>(r)
    )
  },

  renameClientName2Node: (clientId: number, name2Id: number, nodeId: string, name: string) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}/nodes/${nodeId}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }).then((r) => handleResponse<void>(r)),

  removeClientName2Node: (clientId: number, name2Id: number, nodeId: string) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}/nodes/${nodeId}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),

  clientName2NodeDownloadUrl: (clientId: number, name2Id: number, nodeId: string) =>
    `${BASE}/clients/${clientId}/name2/${name2Id}/nodes/${nodeId}/file`,

  searchClientName2Files: (clientId: number, name2Id: number, query: string) =>
    fetch(`${BASE}/clients/${clientId}/name2/${name2Id}/nodes/search?query=${encodeURIComponent(query)}`).then(
      (r) => handleResponse<ClientFileSearchResult[]>(r)
    ),

  getSavedFilters: () =>
    fetch(`${BASE}/saved-filters`).then((r) => handleResponse<SavedFilter[]>(r)),

  saveFilter: (name: string, filters: Record<string, unknown>) =>
    fetch(`${BASE}/saved-filters`, json({ name, filters })).then((r) =>
      handleResponse<SavedFilter>(r)
    ),

  deleteSavedFilter: (id: string) =>
    fetch(`${BASE}/saved-filters/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getStorageInfo: () => fetch(`${BASE}/settings/storage`).then((r) => handleResponse<StorageInfo>(r)),

  checkStorageFolder: (path: string) =>
    fetch(`${BASE}/settings/storage/check?path=${encodeURIComponent(path)}`).then((r) => handleResponse<{ lostOnUpdate: boolean }>(r)),

  moveStorage: (newPath: string, migrateExisting: boolean) =>
    fetch(`${BASE}/settings/storage/move`, json({ newPath, migrateExisting })).then((r) =>
      handleResponse<{ path: string; migratedFiles: number }>(r)
    ),

  clearDatabase: (scope: {
    projects: boolean
    materials: boolean
    processes: boolean
    manufacturers: boolean
    clients: boolean
    company: boolean
  }) =>
    fetch(`${BASE}/settings/storage/clear-database`, json(scope)).then((r) =>
      handleResponse<{ deletedProjects: number; deletedFiles: number }>(r)
    ),

  backupUrl: () => `${BASE}/settings/backup`,

  getUploadRules: () =>
    fetch(`${BASE}/settings/upload-rules`).then((r) => handleResponse<UploadRulesInfo>(r)),

  setUploadRules: (rules: UploadRule[]) =>
    fetch(`${BASE}/settings/upload-rules`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ rules }),
    }).then((r) => handleResponse<{ rules: UploadRule[] }>(r)),

  getBackupSchedule: () =>
    fetch(`${BASE}/settings/backup-schedule`).then((r) => handleResponse<BackupSchedule>(r)),

  updateBackupSchedule: (schedule: Omit<BackupSchedule, "lastRunAt">) =>
    fetch(`${BASE}/settings/backup-schedule`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(schedule),
    }).then((r) => handleResponse<BackupSchedule>(r)),

  getItemNumberPrefixes: () =>
    fetch(`${BASE}/settings/item-number-prefixes`).then((r) =>
      handleResponse<{ rodzaj: string; prefix: string | null }[]>(r)
    ),

  setItemNumberPrefix: (rodzaj: string, prefix: string | null) =>
    fetch(`${BASE}/settings/item-number-prefixes/${encodeURIComponent(rodzaj)}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ prefix }),
    }).then((r) => handleResponse<{ rodzaj: string; prefix: string | null }>(r)),

  getCatalogPolicy: () =>
    fetch(`${BASE}/settings/catalog-policy`).then((r) => handleResponse<{ adminOnly: boolean }>(r)),

  setCatalogPolicy: (adminOnly: boolean) =>
    fetch(`${BASE}/settings/catalog-policy`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ adminOnly }),
    }).then((r) => handleResponse<{ adminOnly: boolean }>(r)),

  getReleasePolicy: () =>
    fetch(`${BASE}/settings/release-policy`).then((r) => handleResponse<{ adminOnly: boolean }>(r)),

  setReleasePolicy: (adminOnly: boolean) =>
    fetch(`${BASE}/settings/release-policy`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ adminOnly }),
    }).then((r) => handleResponse<{ adminOnly: boolean }>(r)),

  getItemNumberFormat: () =>
    fetch(`${BASE}/settings/item-number-format`).then((r) =>
      handleResponse<{ digits: number; withName: boolean; hex: boolean; revisionInFileName: boolean }>(r)
    ),

  // Wszystkie pola są opcjonalne i zapisywane niezależnie — w Ustawieniach to osobne sekcje,
  // więc zapis jednej nie może nadpisać drugiej.
  setItemNumberFormat: (format: { digits?: number; withName?: boolean; hex?: boolean; revisionInFileName?: boolean }) =>
    fetch(`${BASE}/settings/item-number-format`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(format),
    }).then((r) => handleResponse<{ digits: number; withName: boolean; hex: boolean; revisionInFileName: boolean }>(r)),

  getItemNumberSequence: () =>
    fetch(`${BASE}/settings/item-number-sequence`).then((r) =>
      handleResponse<{ nextNumber: number; maxAssignedNumber: number | null }>(r)
    ),

  resetItemNumberSequence: (nextNumber: number) =>
    fetch(`${BASE}/settings/item-number-sequence/reset`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ nextNumber }),
    }).then((r) => handleResponse<void>(r)),

  restoreBackup: (file: File, replaceFilesDespiteErrors: boolean) => {
    const formData = new FormData()
    formData.append("file", file)
    if (replaceFilesDespiteErrors) formData.append("replaceFilesDespiteErrors", "true")
    return fetch(`${BASE}/settings/restore`, { method: "POST", body: formData }).then((r) =>
      handleResponse<{ success: boolean; warnings: string; filesRestored: number; filesReplaced: boolean; filesMissing: number; filesKept: number; filesKeptIntact: number; filesDamaged: number; damagedFiles: string[] }>(r)
    )
  },

  getAttachments: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/attachments`).then((r) => handleResponse<Attachment[]>(r)),

  uploadAttachment: (itemId: string, formData: FormData) =>
    fetch(`${BASE}/items/${itemId}/attachments`, { method: "POST", body: formData }).then((r) =>
      handleResponse<{ id: string; fileName: string }>(r)
    ),

  deleteAttachment: (attachmentId: string) =>
    fetch(`${BASE}/attachments/${attachmentId}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),

  getDrawingLinks: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/drawing-links`).then((r) => handleResponse<DrawingLink[]>(r)),

  addShownItem: (drawingId: string, itemId: string) =>
    fetch(`${BASE}/items/${drawingId}/shown-items`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ itemId }),
    }).then((r) => handleResponse<void>(r)),

  removeShownItem: (drawingId: string, itemId: string) =>
    fetch(`${BASE}/items/${drawingId}/shown-items/${itemId}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  // `revision` is the one on the screen: a still newer one is not taken as checked.
  checkShownItem: (drawingId: string, itemId: string, revision: number) =>
    fetch(`${BASE}/items/${drawingId}/shown-items/${itemId}/checked`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ revision }),
    }).then((r) => handleResponse<void>(r)),

  getCandidates: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/candidates`).then((r) => handleResponse<{ canPick: boolean; candidates: Candidate[] }>(r)),

  candidateFileUrl: (fileId: string) => `${BASE}/candidate-files/${fileId}/file`,

  acceptCandidate: (candidateId: string, removeMissing: boolean) =>
    fetch(`${BASE}/candidates/${candidateId}/accept`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ removeMissing }),
    }).then((r) => handleResponse<{ revisionLabel: string | null }>(r)),

  deleteCandidate: (candidateId: string) =>
    fetch(`${BASE}/candidates/${candidateId}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getMyCandidates: () => fetch(`${BASE}/my-work/candidates`).then((r) => handleResponse<MyCandidates[]>(r)),

  getFileVersions: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/file-versions`).then((r) => handleResponse<FileVersion[]>(r)),

  fileVersionUrl: (versionId: string) => `${BASE}/file-versions/${versionId}/file`,

  restoreFileVersion: (versionId: string) =>
    fetch(`${BASE}/file-versions/${versionId}/restore`, { method: "POST" }).then((r) => handleResponse<{ id: string }>(r)),

  deleteFileVersion: (versionId: string) =>
    fetch(`${BASE}/file-versions/${versionId}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getFileVersionsSetting: () =>
    fetch(`${BASE}/settings/file-versions`).then((r) => handleResponse<FileVersionsSetting>(r)),

  setFileVersionsSetting: (setting: { enabled?: boolean; limit?: number }) =>
    fetch(`${BASE}/settings/file-versions`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(setting),
    }).then((r) => handleResponse<FileVersionsSetting>(r)),

  deleteAllFileVersions: () =>
    fetch(`${BASE}/settings/file-versions`, { method: "DELETE" }).then((r) => handleResponse<{ deleted: number }>(r)),

  // Weryfikacja klienta — zawsze W KONTEKŚCIE PROJEKTU (ta sama Część w innym projekcie ma
  // własne wpisy, bo akceptuje ją inny klient), stąd projectId w każdej ścieżce.
  getClientVerifications: (projectId: string, itemId: string) =>
    fetch(`${BASE}/projects/${projectId}/items/${itemId}/client-verifications`).then((r) =>
      handleResponse<ClientVerification[]>(r)
    ),

  // Ostatni wynik dla KAŻDEGO elementu projektu, który ma choć jeden wpis — jedno żądanie
  // zasila znaczniki w całym drzewku zamiast odpytywania raz na element.
  getProjectClientVerificationSummary: (projectId: string) =>
    fetch(`${BASE}/projects/${projectId}/client-verifications`).then((r) =>
      handleResponse<ClientVerificationSummary[]>(r)
    ),

  addClientVerification: (projectId: string, itemId: string, formData: FormData) =>
    fetch(`${BASE}/projects/${projectId}/items/${itemId}/client-verifications`, {
      method: "POST",
      body: formData,
    }).then((r) => handleResponse<{ id: string }>(r)),

  deleteClientVerification: (verificationId: string) =>
    fetch(`${BASE}/client-verifications/${verificationId}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),

  clientVerificationAttachmentUrl: (attachmentId: string) =>
    `${BASE}/client-verification-attachments/${attachmentId}/download`,

  // Problems reported on an item, whatever its status and project.
  getProblems: (itemId: string) =>
    fetch(`${BASE}/items/${itemId}/problems`).then((r) => handleResponse<ItemProblem[]>(r)),

  reportProblem: (itemId: string, formData: FormData) =>
    fetch(`${BASE}/items/${itemId}/problems`, { method: "POST", body: formData }).then((r) =>
      handleResponse<{ id: string }>(r)
    ),

  decideProblem: (problemId: string, status: ProblemStatus, comment?: string) =>
    fetch(`${BASE}/problems/${problemId}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ status, comment }),
    }).then((r) => handleResponse<void>(r)),

  getOpenProblemCounts: () =>
    fetch(`${BASE}/problems/open-counts`).then((r) => handleResponse<{ itemId: string; count: number }[]>(r)),

  getMyProblems: () => fetch(`${BASE}/my-work/problems`).then((r) => handleResponse<MyProblem[]>(r)),

  problemAttachmentUrl: (attachmentId: string) => `${BASE}/problem-attachments/${attachmentId}/download`,

  // Załączniki PROJEKTU (oferta / potwierdzenie zlecenia / pozostałe) — dokumenty całego
  // zlecenia, niezależne od załączników pojedynczych elementów.
  getProjectAttachments: (projectId: string) =>
    fetch(`${BASE}/projects/${projectId}/attachments`).then((r) =>
      handleResponse<ProjectAttachment[]>(r)
    ),

  uploadProjectAttachment: (projectId: string, formData: FormData) =>
    fetch(`${BASE}/projects/${projectId}/attachments`, { method: "POST", body: formData }).then((r) =>
      handleResponse<{ id: string; fileName: string }>(r)
    ),

  deleteProjectAttachment: (attachmentId: string) =>
    fetch(`${BASE}/project-attachments/${attachmentId}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),

  projectAttachmentDownloadUrl: (attachmentId: string) =>
    `${BASE}/project-attachments/${attachmentId}/download`,

  // `version` (Attachment.version) makes the URL change when the file does, so a preview whose
  // file the server rewrote under the same id -- the drawing stamp -- loads the new one.
  attachmentDownloadUrl: (attachmentId: string, version?: string | null) =>
    `${BASE}/attachments/${attachmentId}/file${version ? `?v=${encodeURIComponent(version)}` : ""}`,

  login: (username: string, password: string) =>
    fetch(`${BASE}/auth/login`, json({ username, password })).then((r) =>
      handleResponse<CurrentUser>(r)
    ),

  logout: () =>
    fetch(`${BASE}/auth/logout`, { method: "POST" }).then((r) => handleResponse<void>(r)),

  getMe: () => fetch(`${BASE}/auth/me`).then((r) => handleResponse<CurrentUser>(r)),

  changePassword: (currentPassword: string, newPassword: string) =>
    fetch(`${BASE}/auth/password`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ currentPassword, newPassword }),
    }).then((r) => handleResponse<void>(r)),

  getUsers: () => fetch(`${BASE}/users`).then((r) => handleResponse<ManagedUser[]>(r)),

  createUser: (body: {
    username: string
    password: string
    displayName: string
    firstName: string
    lastName: string
    email: string | null
    role: UserRole
  }) => fetch(`${BASE}/users`, json(body)).then((r) => handleResponse<{ id: string }>(r)),

  updateUser: (
    id: string,
    body: {
      displayName?: string
      firstName?: string
      lastName?: string
      email?: string
      role?: UserRole
      password?: string
      currentPassword?: string
    }
  ) =>
    fetch(`${BASE}/users/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }).then((r) => handleResponse<void>(r)),

  deleteUser: (id: string) =>
    fetch(`${BASE}/users/${id}`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getLogFiles: () => fetch(`${BASE}/settings/logs`).then((r) => handleResponse<LogFile[]>(r)),

  getLogContent: (date: string, lines?: number) =>
    fetch(`${BASE}/settings/logs/${date}${lines ? `?lines=${lines}` : ""}`).then((r) =>
      handleResponse<LogContent>(r)
    ),

  logDownloadUrl: (date: string) => `${BASE}/settings/logs/${date}/download`,

  getTransferProgress: () =>
    fetch(`${BASE}/progress`).then((r) => handleResponse<{ progress: TransferProgress | null }>(r)),

  cancelTransfer: () =>
    fetch(`${BASE}/progress/cancel`, { method: "POST" }).then((r) => handleResponse<{ matched: boolean }>(r)),

  dismissTransferProgress: () =>
    fetch(`${BASE}/progress`, { method: "DELETE" }).then((r) => handleResponse<void>(r)),

  getCadRequest: () =>
    fetch(`${BASE}/cad-requests`).then((r) => handleResponse<{ request: CadRequest | null }>(r)),

  takeCadRequest: (ticket: string, tab: string) =>
    fetch(`${BASE}/cad-requests/take`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ticket, tab }),
    }).then((r) => handleResponse<{ matched: boolean }>(r)),

  clearCadRequest: (ticket: string) =>
    fetch(`${BASE}/cad-requests?ticket=${encodeURIComponent(ticket)}`, { method: "DELETE" }).then((r) =>
      handleResponse<void>(r)
    ),
}
