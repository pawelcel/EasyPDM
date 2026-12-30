import { useEffect, useState, type ReactElement } from "react"

import { api, SAVED_EVENT } from "@/api/client"
import type { CatalogHistoryEntry } from "@/api/types"
import { Dialog, DialogContent, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog"
import { Hint } from "@/components/ui/hint"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { SectionLabel } from "@/components/ui/section-label"
import type { TranslationKey } from "@/i18n/translations"
import { useLanguage } from "@/i18n/use-language"
import { cn } from "@/lib/utils"

const PARTS: Record<string, TranslationKey> = {
  contact: "catalogHistory.part.contact",
  name2: "catalogHistory.part.name2",
  folder: "catalogHistory.part.folder",
  file: "catalogHistory.part.file",
  product_type: "catalogHistory.part.productType",
  product_subtype: "catalogHistory.part.productSubtype",
  text: "catalogHistory.part.text",
  user: "catalogHistory.part.user",
  team: "catalogHistory.part.team",
  client_person: "catalogHistory.part.clientPerson",
  language: "catalogHistory.part.language",
  attachment: "catalogHistory.part.attachment",
  milestone: "catalogHistory.part.milestone",
}

const FIELDS: Record<string, TranslationKey> = {
  name: "catalogHistory.field.name",
  location: "catalogHistory.field.location",
  position: "catalogHistory.field.position",
  phone: "catalogHistory.field.phone",
  email: "catalogHistory.field.email",
  address: "catalogHistory.field.address",
  description: "catalogHistory.field.description",
  for_parts: "catalogHistory.field.forParts",
  for_assemblies: "catalogHistory.field.forAssemblies",
  group: "catalogHistory.field.group",
  subgroup: "catalogHistory.field.subgroup",
  client: "catalogHistory.field.client",
  client_name2: "catalogHistory.field.clientName2",
  start_date: "catalogHistory.field.startDate",
  end_date: "catalogHistory.field.endDate",
  lead_contact: "catalogHistory.field.leadContact",
  lead_user: "catalogHistory.field.leadUser",
  main_language: "catalogHistory.field.mainLanguage",
  multilingual: "catalogHistory.field.multilingual",
  milestones_enabled: "catalogHistory.field.milestonesEnabled",
  role: "catalogHistory.field.role",
  due_date: "catalogHistory.field.dueDate",
}

function useCatalogHistoryDescriber() {
  const { t, language } = useLanguage()

  function value(field: string, text: string | null): string {
    if (text === null) return "—"
    if (text === "true" || text === "false") return t(text === "true" ? "catalogHistory.yes" : "catalogHistory.no")
    if (field.endsWith("_date")) return new Date(`${text}T00:00`).toLocaleDateString(language)
    return text.length > 60 ? `${text.slice(0, 57)}…` : text
  }

  return function describe(e: CatalogHistoryEntry): string {
    if (e.change === "created") return t(e.field === "item" ? "catalogHistory.createdWithItem" : "catalogHistory.created")
    if (e.change === "deleted") return t("catalogHistory.deleted")
    const part = PARTS[e.part] ? t(PARTS[e.part]) : e.part
    const label = e.label ?? ""
    if (e.change === "added") return t("catalogHistory.partAdded", { part, label })
    if (e.change === "removed") return t("catalogHistory.partRemoved", { part, label })
    const field = e.field ?? ""
    if (field === "closed") return t(e.newValue === "true" ? "catalogHistory.closed" : "catalogHistory.reopened")
    if (field === "disabled")
      return t(e.newValue === "true" ? "catalogHistory.partOff" : "catalogHistory.partOn", { part, label })
    const fieldName = FIELDS[field] ? t(FIELDS[field]) : field
    // Of a contact's phone, e-mail and address the server keeps only that they changed.
    const change =
      e.oldValue === null && e.newValue === null
        ? t("catalogHistory.fieldChanged", { field: fieldName })
        : t("catalogHistory.fieldFromTo", { field: fieldName, from: value(field, e.oldValue), to: value(field, e.newValue) })
    return e.part === "" ? change.charAt(0).toLocaleUpperCase(language) + change.slice(1) : t("catalogHistory.partChanged", { part, label, change })
  }
}

// path as in api.getCatalogHistory; showNames for a whole catalog, where each line says which entry.
function CatalogHistoryList({ path, showNames = false, className }: { path: string; showNames?: boolean; className?: string }) {
  const { t, language } = useLanguage()
  const describe = useCatalogHistoryDescriber()
  const [entries, setEntries] = useState<CatalogHistoryEntry[] | null>(null)
  const [failed, setFailed] = useState(false)

  useEffect(() => {
    let latest = 0
    let timer: number | undefined
    function load() {
      const mine = ++latest
      api
        .getCatalogHistory(path)
        .then((result) => {
          if (mine !== latest) return
          setEntries(result)
          setFailed(false)
        })
        .catch(() => {
          if (mine === latest) setFailed(true)
        })
    }
    // One save often sends several requests.
    function later() {
      window.clearTimeout(timer)
      timer = window.setTimeout(load, 300)
    }
    load()
    window.addEventListener(SAVED_EVENT, later)
    return () => {
      latest = -1
      window.clearTimeout(timer)
      window.removeEventListener(SAVED_EVENT, later)
    }
  }, [path])

  if (failed) return <Hint>{t("catalogHistory.loadFailed")}</Hint>
  if (entries === null) return null
  if (entries.length === 0) return <Hint>{t("catalogHistory.empty")}</Hint>
  return (
    <ul className={cn("flex flex-col gap-1 overflow-y-auto pr-1", className)}>
      {entries.map((entry) => (
        <li key={entry.id} className="text-[12.5px] break-words">
          <span className="text-muted-foreground">{new Date(entry.at).toLocaleString(language)}</span>
          {" — "}
          {showNames && <span className="font-medium">{entry.entityName}: </span>}
          {describe(entry)}
          {entry.userName && <span className="text-muted-foreground"> ({entry.userName})</span>}
        </li>
      ))}
    </ul>
  )
}

function CatalogHistoryCard({ path }: { path: string }) {
  const { t } = useLanguage()
  return (
    <div className={PANEL_CARD}>
      <SectionLabel>{t("history.title")}</SectionLabel>
      <CatalogHistoryList path={path} className="max-h-60" />
    </div>
  )
}

function CatalogHistoryDialog({ trigger, title, path, showNames }: { trigger: ReactElement; title: string; path: string; showNames?: boolean }) {
  return (
    <Dialog>
      <DialogTrigger render={trigger} />
      <DialogContent className="sm:max-w-xl">
        <DialogHeader>
          <DialogTitle className="pr-6 break-words">{title}</DialogTitle>
        </DialogHeader>
        <CatalogHistoryList path={path} showNames={showNames} className="max-h-[60dvh]" />
      </DialogContent>
    </Dialog>
  )
}

export { CatalogHistoryCard, CatalogHistoryDialog, CatalogHistoryList }
