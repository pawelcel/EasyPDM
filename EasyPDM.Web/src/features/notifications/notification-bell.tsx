import { Bell, Check, X } from "lucide-react"
import { useState } from "react"

import type { NotificationEntry } from "@/api/types"
import { Button } from "@/components/ui/button"
import { Hint } from "@/components/ui/hint"
import { useNotifications } from "@/features/notifications/use-notifications"
import type { LanguageContextValue } from "@/i18n/language-context"
import { useLanguage } from "@/i18n/use-language"
import { cn } from "@/lib/utils"

// Dzwonek powiadomień w prawym górnym rogu (App.tsx, obok nazwy użytkownika). Panel to
// WŁASNA, lekka implementacja — w projekcie nie ma gotowego Popover/DropdownMenu — z
// niewidzialnym "fixed inset-0" tłem zamykającym panel po kliknięciu obok (ten sam trik
// co centralne modale w dialog.tsx, tylko bez przyciemnienia tła).
function NotificationBell({
  onNavigateToItem,
  onNavigateToProject,
  onNavigateToSettings,
}: {
  onNavigateToItem?: (id: string) => void
  onNavigateToProject?: (id: string) => void
  onNavigateToSettings?: () => void
}) {
  const { t, language } = useLanguage()
  const { unreadCount, items, refetch, markRead, markAllRead, deleteNotification, deleteAllNotifications } =
    useNotifications()
  // "Delete all" asks once, in place: the first click turns the button into a red "Confirm",
  // which a second click carries out. A modal would open under this panel (z-70 over the
  // dialogs' z-50), and the list is gone for good once deleted.
  const [confirmingDeleteAll, setConfirmingDeleteAll] = useState(false)
  const [open, setOpen] = useState(false)

  function toggle() {
    if (!open) refetch()
    setConfirmingDeleteAll(false)
    setOpen((prev) => !prev)
  }

  function handleClick(entry: NotificationEntry) {
    if (!entry.readAt) markRead(entry.id)

    if (entry.itemId && onNavigateToItem) {
      onNavigateToItem(entry.itemId)
      setOpen(false)
    } else if (entry.projectId && onNavigateToProject) {
      onNavigateToProject(entry.projectId)
      setOpen(false)
    } else if (["low_disk_space", "backup_incomplete", "backup_failed"].includes(entry.type) && onNavigateToSettings) {
      onNavigateToSettings()
      setOpen(false)
    }
  }

  return (
    <div className="relative">
      <Button
        type="button"
        variant="ghost"
        size="icon-sm"
        onClick={toggle}
        aria-label={t("notifications.title")}
        title={t("notifications.title")}
      >
        <Bell />
        {unreadCount > 0 && (
          <span className="absolute top-0.5 right-0.5 flex h-3.5 min-w-3.5 items-center justify-center rounded-full bg-destructive px-0.5 text-[9px] leading-none font-medium text-destructive-foreground">
            {unreadCount > 99 ? "99+" : unreadCount}
          </span>
        )}
      </Button>

      {open && (
        <>
          {/* Wyżej niż panel postępu wysyłki (z-60), a ten celowo stoi nad modalami (z-50):
              raport z biegu ląduje tu W CHWILI, gdy lista plików jeszcze wisi na ekranie, więc
              przy niższej warstwie panel postępu przykrywałby dokładnie to powiadomienie,
              które właśnie zapowiedział (wyłapane zrzutem ekranu przy weryfikacji). */}
          <div
            className="fixed inset-0 z-[65]"
            onClick={() => {
              setConfirmingDeleteAll(false)
              setOpen(false)
            }}
          />
          <div className="absolute top-full right-0 z-[70] mt-2 w-96 max-md:fixed max-md:inset-x-2 max-md:top-12 max-md:w-auto rounded-xl bg-card p-2 shadow-lg ring-1 ring-foreground/10">
            <div className="flex flex-wrap items-center justify-between gap-x-2 px-1.5 pt-1 pb-2">
              <span className="text-[12.5px] font-medium">{t("notifications.title")}</span>
              <div className="flex items-center gap-1">
                <Button type="button" variant="link" size="xs" onClick={markAllRead} disabled={unreadCount === 0}>
                  {t("notifications.markAllRead")}
                </Button>
                {confirmingDeleteAll ? (
                  <Button
                    type="button"
                    variant="destructive"
                    size="xs"
                    onClick={() => {
                      setConfirmingDeleteAll(false)
                      void deleteAllNotifications()
                    }}
                  >
                    {t("notifications.deleteAllConfirm")}
                  </Button>
                ) : (
                  <Button
                    type="button"
                    variant="link"
                    size="xs"
                    onClick={() => setConfirmingDeleteAll(true)}
                    disabled={items.length === 0}
                  >
                    {t("notifications.deleteAll")}
                  </Button>
                )}
              </div>
            </div>

            {items.length === 0 ? (
              <div className="px-1.5 pb-1.5">
                <Hint>{t("notifications.empty")}</Hint>
              </div>
            ) : (
              <ul className="flex max-h-96 flex-col gap-0.5 overflow-y-auto">
                {items.map((entry) => (
                  <li
                    key={entry.id}
                    className={cn("flex items-start gap-1 rounded-lg px-1.5 py-1.5", !entry.readAt && "bg-primary/5")}
                  >
                    <button
                      type="button"
                      onClick={() => handleClick(entry)}
                      className="flex flex-1 items-start gap-2 rounded-lg text-left text-[12.5px] hover:bg-muted"
                    >
                      {!entry.readAt && <span className="mt-1.5 size-1.5 shrink-0 rounded-full bg-primary" />}
                      <span className={cn("flex-1", entry.readAt && "pl-3.5")}>
                        <span className="block">{describe(entry, t)}</span>
                        {entry.type === "cad_transfer_finished" && <TransferReport entry={entry} t={t} />}
                        <span className="text-muted-foreground">
                          {new Date(entry.createdAt).toLocaleString(language)}
                        </span>
                      </span>
                    </button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-xs"
                      onClick={() => deleteNotification(entry.id)}
                      aria-label={t("notifications.deleteAria")}
                      title={t("notifications.deleteAria")}
                    >
                      <X />
                    </Button>
                  </li>
                ))}
              </ul>
            )}
          </div>
        </>
      )}
    </div>
  )
}

function describe(entry: NotificationEntry, t: LanguageContextValue["t"]): string {
  const data = entry.data as Record<string, string | number>
  switch (entry.type) {
    case "status_review":
      return t("notifications.statusReview", { itemLabel: data.itemLabel })
    case "status_released":
      return t("notifications.statusReleased", { itemLabel: data.itemLabel })
    case "status_regressed":
      return t("notifications.statusRegressed", { itemLabel: data.itemLabel })
    case "new_revision":
      return t("notifications.newRevision", { itemLabel: data.itemLabel })
    case "project_assigned":
      return t("notifications.projectAssigned", { projectName: data.projectName })
    case "progress_reviewed":
      return t(data.status === "accepted" ? "notifications.progressAccepted" : "notifications.progressRemarks", {
        itemLabel: data.itemLabel,
        projectName: data.projectName,
        reviewedBy: data.reviewedBy,
      })
    case "candidate_sent":
      return t("notifications.candidateSent", { itemLabel: data.itemLabel, sentBy: data.sentBy })
    case "candidate_decided":
      return t(data.status === "accepted" ? "notifications.candidateAccepted" : "notifications.candidateDeclined", {
        itemLabel: data.itemLabel,
        decidedBy: data.decidedBy,
      })
    case "problem_reported":
      return t("notifications.problemReported", { itemLabel: data.itemLabel, reportedBy: data.reportedBy })
    case "problem_decided":
      return t(
        data.status === "fixed"
          ? "notifications.problemFixed"
          : data.status === "rejected"
            ? "notifications.problemRejected"
            : "notifications.problemToFix",
        { itemLabel: data.itemLabel, decidedBy: data.decidedBy }
      )
    case "assembly_assigned":
      return t("notifications.assemblyAssigned", {
        itemLabel: data.itemLabel,
        projectName: data.projectName,
        assignedBy: data.assignedBy,
      })
    case "project_unassigned":
      return t("notifications.projectUnassigned", { projectName: data.projectName })
    case "project_deleted":
      return t("notifications.projectDeleted", { projectName: data.projectName })
    case "password_changed":
      return t("notifications.passwordChanged")
    case "low_disk_space":
      return t("notifications.lowDiskSpace", { freeGb: data.freeGb, totalGb: data.totalGb })
    case "backup_incomplete":
      if (Number(data.damaged) > 0)
        return t("notifications.backupDamaged", { count: data.count, damaged: data.damaged, fileName: data.fileName })
      return t("notifications.backupIncomplete", { count: data.count, fileName: data.fileName })
    case "backup_failed":
      return t("notifications.backupFailed", { error: data.error })
    case "sample_project":
      return t("notifications.sampleProject", { projectName: data.projectName })
    case "client_verification_needs_work":
      return t("notifications.clientVerificationNeedsWork", { itemLabel: data.itemLabel })
    case "client_verification_verified":
      return t("notifications.clientVerificationVerified", { itemLabel: data.itemLabel })
    case "cad_transfer_finished": {
      // "done" celowo NIE obejmuje pominiętych: pominięty komponent to taki, który już był w
      // PDM i nie trzeba go było wysyłać — policzenie go jako wysłanego zawyżałoby raport.
      // Przerwany bieg mówi, że go przerwano — inaczej "1 z 3" wyglądałoby jak awaria, a nie
      // jak decyzja użytkownika.
      const counts = { done: data.done, total: data.total }
      const cancelled = (entry.data as Record<string, unknown>).cancelled === true
      const line =
        data.kind === "download"
          ? t(cancelled ? "notifications.cadTransferDownloadCancelled" : "notifications.cadTransferDownload", counts)
          : t(cancelled ? "notifications.cadTransferUploadCancelled" : "notifications.cadTransferUpload", counts)
      const failed = Number(data.failed) > 0 ? t("notifications.cadTransferFailed", { failed: data.failed }) : ""
      const skipped = Number(data.skipped) > 0 ? t("notifications.cadTransferSkipped", { skipped: data.skipped }) : ""
      return line + failed + skipped
    }
  }
}

// Ile pozycji raportu pokazuje dzwonek. Serwer przysyła ich do czterdziestu, ale dzwonek ma
// zostać podsumowaniem — pełną listę plik po pliku widać NA ŻYWO w panelu postępu.
const REPORT_ROWS = 8

// Najpierw to, co wymaga uwagi. Przy dwudziestu plikach i jednym nieudanym pokazanie ośmiu
// pierwszych z listy znaczyłoby, że jedyna ważna pozycja nie mieści się w kadrze.
const REPORT_ORDER: Record<string, number> = { failed: 0, pending: 1, active: 1, skipped: 2, done: 3 }

function TransferReport({ entry, t }: { entry: NotificationEntry; t: LanguageContextValue["t"] }) {
  const all = Array.isArray(entry.data.entries)
    ? (entry.data.entries as { label: string; status: string }[])
    : []
  if (all.length === 0) return null

  const sorted = [...all].sort((a, b) => (REPORT_ORDER[a.status] ?? 9) - (REPORT_ORDER[b.status] ?? 9))
  const shown = sorted.slice(0, REPORT_ROWS)
  const omitted = all.length - shown.length + Number(entry.data.omitted ?? 0)

  return (
    <span className="mt-1 block">
      {shown.map((row, index) => (
        <span key={`${row.label}-${index}`} className="flex items-center gap-1.5 text-muted-foreground">
          {row.status === "failed" ? (
            <X className="size-3 shrink-0 text-destructive" strokeWidth={3} />
          ) : row.status === "done" ? (
            <Check className="size-3 shrink-0 text-[#49c17d]" strokeWidth={3} />
          ) : (
            <Check className="size-3 shrink-0 opacity-40" strokeWidth={3} />
          )}
          <span className="truncate">{row.label}</span>
        </span>
      ))}
      {omitted > 0 && (
        <span className="block pl-4.5 text-muted-foreground">
          {t("notifications.cadTransferMore", { count: omitted })}
        </span>
      )}
    </span>
  )
}

export { NotificationBell }
