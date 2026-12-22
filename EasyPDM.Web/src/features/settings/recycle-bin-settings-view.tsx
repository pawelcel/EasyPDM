import { useCallback, useEffect, useState } from "react"
import { ArchiveRestore, Trash2 } from "lucide-react"

import { api } from "@/api/client"
import type { RecycleBin, RecycleBinEntry } from "@/api/types"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { SectionLabel } from "@/components/ui/section-label"
import { useLanguage } from "@/i18n/use-language"

// Settings -> Recycle bin (administrator). Deleting an item puts it -- and a folder's contents --
// here as one entry, to be restored exactly or deleted for good; after the set number of days the
// server deletes it by itself. 0 days switches the bin off: deleting removes at once.
function RecycleBinSettingsView() {
  const { t, language } = useLanguage()
  const [bin, setBin] = useState<RecycleBin | null>(null)
  const [daysDraft, setDaysDraft] = useState("")
  const [error, setError] = useState("")
  const [notice, setNotice] = useState("")
  const [busyId, setBusyId] = useState<string | null>(null)
  const [deleting, setDeleting] = useState<RecycleBinEntry | null>(null)
  const [emptying, setEmptying] = useState(false)
  const [pending, setPending] = useState(false)

  const load = useCallback(async () => {
    try {
      const next = await api.getRecycleBin()
      setBin(next)
      setDaysDraft(String(next.days))
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    }
  }, [])

  useEffect(() => {
    void load()
  }, [load])

  if (!bin) return error ? <FormError>{error}</FormError> : <Hint>{t("common.loading")}</Hint>

  const parsedDays = Number(daysDraft)
  const daysValid = daysDraft.trim() !== "" && Number.isInteger(parsedDays) && parsedDays >= 0 && parsedDays <= 3650

  async function saveDays() {
    if (!daysValid) return
    setError("")
    try {
      await api.setRecycleBinDays(parsedDays)
      await load()
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    }
  }

  async function restore(entry: RecycleBinEntry) {
    setError("")
    setNotice("")
    setBusyId(entry.id)
    try {
      const { linksLeftOut, releasedLinksLeftOut } = await api.restoreRecycleBinEntry(entry.id)
      setNotice(
        [
          linksLeftOut > 0 && t("recycleBin.linksLeftOut", { name: entry.label, count: linksLeftOut }),
          releasedLinksLeftOut > 0 && t("recycleBin.releasedLinksLeftOut", { name: entry.label, count: releasedLinksLeftOut }),
        ]
          .filter(Boolean)
          .join(" ")
      )
      await load()
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    } finally {
      setBusyId(null)
    }
  }

  async function confirm(action: () => Promise<unknown>, close: () => void) {
    setPending(true)
    setError("")
    try {
      await action()
      close()
      await load()
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    } finally {
      setPending(false)
    }
  }

  const when = (iso: string) => new Date(iso).toLocaleString(language)

  return (
    <div className="mx-auto max-w-3xl">
      <h2 className="mb-4 text-lg font-semibold tracking-tight">{t("recycleBin.title")}</h2>

      <div className="rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("recycleBin.daysTitle")}</SectionLabel>
        <Hint>{t("recycleBin.daysHint")}</Hint>
        <div className="mt-2 flex items-end gap-2">
          <div className="flex flex-col gap-1">
            <Label htmlFor="recycle-bin-days">{t("recycleBin.daysLabel")}</Label>
            <Input
              id="recycle-bin-days"
              className="w-28"
              inputMode="numeric"
              value={daysDraft}
              onChange={(e) => setDaysDraft(e.target.value)}
              onKeyDown={(e) => e.key === "Enter" && saveDays()}
            />
          </div>
          <Button size="sm" disabled={!daysValid || parsedDays === bin.days} onClick={saveDays}>
            {t("common.save")}
          </Button>
        </div>
        {bin.days === 0 && (
          <div className="mt-2">
            <Hint>{t("recycleBin.offHint")}</Hint>
          </div>
        )}
      </div>

      <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <div className="flex items-center justify-between gap-2">
          <SectionLabel>{t("recycleBin.listTitle", { count: bin.entries.length })}</SectionLabel>
          <Button size="sm" variant="outline" disabled={bin.entries.length === 0} onClick={() => setEmptying(true)}>
            <Trash2 className="size-3.5" /> {t("recycleBin.empty")}
          </Button>
        </div>
        {bin.entries.length === 0 ? (
          <div className="mt-2">
            <Hint>{t("recycleBin.emptyHint")}</Hint>
          </div>
        ) : (
          <div className="mt-3 flex flex-col divide-y">
            {bin.entries.map((entry) => (
              <div key={entry.id} className="flex items-center gap-3 py-2">
                <div className="min-w-0 flex-1">
                  <div className="truncate text-sm font-medium">
                    {entry.label}
                    <span className="ml-2 font-normal text-muted-foreground">{t(`itemType.${entry.itemType}` as never)}</span>
                  </div>
                  <div className="text-xs text-muted-foreground">
                    {[
                      entry.projectName,
                      entry.itemCount > 1 ? t("recycleBin.withContents", { count: entry.itemCount - 1 }) : null,
                    ]
                      .filter(Boolean)
                      .join(" · ")}
                  </div>
                  <div className="text-xs text-muted-foreground">
                    {[
                      t("recycleBin.deletedBy", { who: entry.deletedBy ?? "—", when: when(entry.deletedAt) }),
                      entry.expiresAt ? t("recycleBin.expires", { when: when(entry.expiresAt) }) : null,
                    ]
                      .filter(Boolean)
                      .join(" · ")}
                  </div>
                </div>
                <Button size="sm" variant="outline" disabled={busyId !== null} onClick={() => restore(entry)}>
                  <ArchiveRestore className="size-3.5" /> {t("recycleBin.restore")}
                </Button>
                <Button
                  size="sm"
                  variant="ghost"
                  aria-label={t("recycleBin.deleteForGood")}
                  title={t("recycleBin.deleteForGood")}
                  disabled={busyId !== null}
                  onClick={() => setDeleting(entry)}
                >
                  <Trash2 className="size-3.5" />
                </Button>
              </div>
            ))}
          </div>
        )}
        <FormError>{error}</FormError>
        {notice && <p role="status" className="text-sm">{notice}</p>}
      </div>

      {deleting && (
        <ConfirmDialog
          open
          variant="destructive"
          title={t("recycleBin.deleteForGood")}
          description={t("recycleBin.deleteForGoodConfirm", { name: deleting.label, count: deleting.itemCount })}
          confirmLabel={t("recycleBin.deleteForGood")}
          pending={pending}
          error={error}
          onConfirm={() => confirm(() => api.deleteRecycleBinEntry(deleting.id), () => setDeleting(null))}
          onCancel={() => setDeleting(null)}
        />
      )}
      {emptying && (
        <ConfirmDialog
          open
          variant="destructive"
          title={t("recycleBin.empty")}
          description={t("recycleBin.emptyConfirm", { count: bin.entries.length })}
          confirmLabel={t("recycleBin.empty")}
          pending={pending}
          error={error}
          onConfirm={() => confirm(() => api.emptyRecycleBin(), () => setEmptying(false))}
          onCancel={() => setEmptying(false)}
        />
      )}
    </div>
  )
}

export { RecycleBinSettingsView }
