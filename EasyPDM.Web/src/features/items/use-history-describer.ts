import { STATUS_LABEL_KEYS, type HistoryEntry, type ItemStatus } from "@/api/types"
import { describePropertyRemoved, describePropertySet } from "@/features/items/history-values"
import { useProjectLanguages } from "@/features/project-languages/use-project-languages"
import { useLanguage } from "@/i18n/use-language"

// The one sentence for a history entry, shared by the list and the graph.
export function useHistoryDescriber() {
  const { t } = useLanguage()
  const { languages } = useProjectLanguages()
  const codeOf = (languageId: number) => languages.find((l) => l.id === languageId)?.code ?? `#${languageId}`

  function statusLabel(status: ItemStatus | null): string {
    return status ? t(STATUS_LABEL_KEYS[status]) : "—"
  }

  // Nazwa elementu bywa długa: linia ma zostać czytelna.
  function value(text: string | null): string {
    if (text === null || text === "") return "—"
    return text.length > 60 ? `${text.slice(0, 57)}…` : text
  }

  function describe(entry: HistoryEntry): string {
    switch (entry.type) {
      case "created":
        return t("history.created")
      case "status":
        return t("history.statusChange", {
          from: statusLabel(entry.fromStatus),
          to: statusLabel(entry.toStatus),
        })
      case "revision": {
        const label = entry.revisionLabel ?? "?"
        return entry.comment
          ? t("history.revisionWithComment", { label, comment: entry.comment })
          : t("history.revision", { label })
      }
      case "attachment_added":
        return t("history.attachmentAdded", { fileName: entry.fileName ?? "" })
      case "attachment_removed":
        return t("history.attachmentRemoved", { fileName: entry.fileName ?? "" })
      case "attachment_restored":
        return t("history.attachmentRestored", { fileName: entry.fileName ?? "" })
      case "owner_locked":
        return t("history.ownerLocked")
      case "owner_released":
        return t("history.ownerReleased")
      case "name_changed":
        return t("history.nameChanged", { from: value(entry.oldValue), to: value(entry.newValue) })
      case "property_set":
        return describePropertySet(entry.key, entry.oldValue, entry.newValue, t, codeOf)
      case "property_removed":
        return describePropertyRemoved(entry.key, entry.oldValue, t, codeOf)
      case "tag_added":
        return t("history.tagAdded", { tag: entry.newValue ?? "" })
      case "tag_removed":
        return t("history.tagRemoved", { tag: entry.oldValue ?? "" })
      case "bom_added":
        return t("history.bomAdded", { item: value(entry.key), quantity: entry.newValue ?? "" })
      case "bom_quantity":
        return t("history.bomQuantity", { item: value(entry.key), from: entry.oldValue ?? "", to: entry.newValue ?? "" })
      case "bom_removed":
        return t("history.bomRemoved", { item: value(entry.key), quantity: entry.oldValue ?? "" })
      case "folder_added":
        return t("history.folderAdded", { folder: value(entry.newValue) })
      case "folder_removed":
        return t("history.folderRemoved", { folder: value(entry.oldValue) })
      case "candidate_accepted":
        return t("history.candidateAccepted", { name: value(entry.newValue) })
      case "drawing_linked":
        return t("history.drawingLinked", { item: value(entry.key) })
      case "drawing_unlinked":
        return t("history.drawingUnlinked", { item: value(entry.key) })
      case "drawing_checked":
        return t("history.drawingChecked", { item: value(entry.key), revision: entry.newValue ?? "" })
      case "project":
        return t("history.projectChanged", { from: value(entry.oldValue), to: value(entry.newValue) })
    }
  }

  return describe
}
