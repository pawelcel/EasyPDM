import { Loader2, Trash2 } from "lucide-react"
import { useEffect, useRef, useState } from "react"

import { api } from "@/api/client"
import type { BackupFrequency, BackupSchedule, FileVersionsSetting, StorageInfo, UploadRule } from "@/api/types"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { SectionLabel } from "@/components/ui/section-label"
import type { TranslationKey } from "@/i18n/translations"
import { useLanguage } from "@/i18n/use-language"
import { formatSize } from "@/lib/file-meta"
import { useDraft } from "@/hooks/use-draft"
import { useReconnected } from "@/hooks/use-reconnected"

const FREQUENCY_OPTIONS: { value: BackupFrequency; labelKey: TranslationKey }[] = [
  { value: "daily", labelKey: "backup.frequency.daily" },
  { value: "weekly", labelKey: "backup.frequency.weekly" },
  { value: "monthly", labelKey: "backup.frequency.monthly" },
]

const DAY_OF_WEEK_OPTIONS: { value: number; labelKey: TranslationKey }[] = [
  { value: 1, labelKey: "backup.dayOfWeek.monday" },
  { value: 2, labelKey: "backup.dayOfWeek.tuesday" },
  { value: 3, labelKey: "backup.dayOfWeek.wednesday" },
  { value: 4, labelKey: "backup.dayOfWeek.thursday" },
  { value: 5, labelKey: "backup.dayOfWeek.friday" },
  { value: 6, labelKey: "backup.dayOfWeek.saturday" },
  { value: 0, labelKey: "backup.dayOfWeek.sunday" },
]

const CARD = "rounded-xl bg-card p-4 ring-1 ring-foreground/10"

function pad2(n: number): string {
  return n.toString().padStart(2, "0")
}

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  const units = ["KB", "MB", "GB", "TB"]
  let value = bytes
  let unitIndex = -1
  do {
    value /= 1024
    unitIndex++
  } while (value >= 1024 && unitIndex < units.length - 1)
  return `${value.toFixed(1)} ${units[unitIndex]}`
}

function StorageSettingsView() {
  const { t } = useLanguage()
  const [info, setInfo] = useState<StorageInfo | null>(null)
  const [newPath, setNewPath] = useState("")
  const [error, setError] = useState("")
  const [confirmOpen, setConfirmOpen] = useState(false)
  const [lostOnUpdate, setLostOnUpdate] = useState(false)
  const [moving, setMoving] = useState(false)
  const [result, setResult] = useState("")
  const [loadError, setLoadError] = useState(false)

  async function refetch() {
    const data = await api.getStorageInfo()
    setInfo(data)
    setNewPath(data.path)
  }

  useEffect(() => {
    refetch().catch(() => setLoadError(true))
  }, [])

  async function requestMove() {
    const trimmed = newPath.trim()
    setError("")
    setResult("")
    if (!trimmed) {
      setError(t("storage.pathEmpty"))
      return
    }
    if (info && trimmed === info.path) {
      setError(t("storage.pathUnchanged"))
      return
    }
    // Asked for the warning only: without an answer the move can still be made.
    setLostOnUpdate(await api.checkStorageFolder(trimmed).then((r) => r.lostOnUpdate, () => false))
    setConfirmOpen(true)
  }

  async function performMove(migrateExisting: boolean) {
    setMoving(true)
    setError("")
    try {
      const res = await api.moveStorage(newPath.trim(), migrateExisting)
      setConfirmOpen(false)
      setResult(
        migrateExisting
          ? t("storage.movedWithFiles", { count: res.migratedFiles })
          : t("storage.movedNoFiles")
      )
      await refetch()
    } catch (err) {
      setConfirmOpen(false)
      setError(err instanceof Error ? err.message : t("storage.moveFailed"))
    } finally {
      setMoving(false)
    }
  }

  if (loadError) {
    return (
      <div className="mx-auto max-w-2xl">
        <h2 className="mb-4 text-lg font-semibold tracking-tight">{t("settings.storage")}</h2>
        <Hint>{t("database.loadError")}</Hint>
      </div>
    )
  }

  if (!info) return null

  return (
    <div className="mx-auto max-w-2xl">
      <h2 className="mb-4 text-lg font-semibold tracking-tight">{t("settings.storage")}</h2>

      {/* Każda funkcja we własnej karcie, jak w Użytkownikach: lokalizacja, typy plików, kopia
          zapasowa z odtwarzaniem, kopie automatyczne i strefa niebezpieczna to osobne sprawy. */}
      <div className={CARD}>
        <SectionLabel>{t("storage.currentLocation")}</SectionLabel>
        <p className="text-sm">{info.path}</p>
        <p className="text-[12.5px] text-muted-foreground">
          {info.fileCount} {info.fileCount === 1 ? t("storage.fileSingular") : t("storage.filePlural")} ·{" "}
          {formatBytes(info.totalSizeBytes)}
        </p>
        {!info.available && <FormError>{t("storage.unavailable")}</FormError>}
        {info.lostOnUpdate && <FormError>{t("storage.lostOnUpdate")}</FormError>}

        <SectionLabel>{t("storage.newLocation")}</SectionLabel>
        <div className="flex flex-col gap-2">
          <Label htmlFor="storage-new-path">{t("storage.pathLabel")}</Label>
          <Input
            id="storage-new-path"
            value={newPath}
            onChange={(e) => setNewPath(e.target.value)}
            placeholder={t("storage.pathPlaceholder")}
          />
          <div>
            <Button onClick={requestMove} disabled={moving}>
              {t("storage.changeLocationButton")}
            </Button>
          </div>
          <FormError>{error}</FormError>
          {result && <Hint>{result}</Hint>}
        </div>
      </div>

      <div className={`mt-4 ${CARD}`}>
        <UploadRulesSection />
      </div>

      <div className={`mt-4 ${CARD}`}>
        <FileVersionsSection />
      </div>

      <div className={`mt-4 ${CARD}`}>
        <SectionLabel>{t("storage.backupLabel")}</SectionLabel>
        <Hint>{t("storage.backupHint")}</Hint>
        <div className="mt-2">
          <a href={api.backupUrl()} download>
            <Button variant="outline">{t("storage.downloadBackupButton")}</Button>
          </a>
        </div>

        <RestoreSection />
      </div>

      <div className={`mt-4 ${CARD}`}>
        <AutoBackupSection />
      </div>

      {/* Czerwona obwódka: to, co tu, kasuje dane bezpowrotnie. */}
      <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-destructive/40">
        <DangerZoneSection />
      </div>

      <Dialog open={confirmOpen} onOpenChange={(next) => !moving && setConfirmOpen(next)}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{t("storage.moveDialogTitle")}</DialogTitle>
            <DialogDescription>
              {t("storage.moveDialogDescription", { from: info.path, to: newPath.trim() })}
            </DialogDescription>
          </DialogHeader>
          {lostOnUpdate && <FormError>{t("storage.lostOnUpdate")}</FormError>}
          <DialogFooter>
            <Button variant="outline" onClick={() => setConfirmOpen(false)} disabled={moving}>
              {t("common.cancel")}
            </Button>
            <Button variant="outline" onClick={() => performMove(false)} disabled={moving}>
              {t("storage.moveDialogSkip")}
            </Button>
            <Button onClick={() => performMove(true)} disabled={moving}>
              {t("storage.moveDialogConfirm")}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  )
}

// Whether CAD files and ordinary attachments replaced by a new upload are kept (FileVersions.cs). Off by default.
function FileVersionsSection() {
  const { t } = useLanguage()
  const [setting, setSetting] = useState<FileVersionsSetting | null>(null)
  const limitText = useDraft(setting ? (setting.limit > 0 ? String(setting.limit) : "") : undefined, "file-versions-limit", setting?.enabled === false)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState("")
  const [confirmOpen, setConfirmOpen] = useState(false)

  useEffect(() => {
    api
      .getFileVersionsSetting()
      .then(setSetting)
      .catch(() => setError(t("database.loadError")))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  // Resolves to the error, or null when it was saved.
  async function run(action: () => Promise<unknown>) {
    setSaving(true)
    setError("")
    try {
      await action()
      setSetting(await api.getFileVersionsSetting())
      setConfirmOpen(false)
      return null
    } catch (err) {
      setError(err instanceof Error ? err.message : t("keepVersions.saveFailed"))
      return err
    } finally {
      setSaving(false)
    }
  }

  useReconnected(() => api.getFileVersionsSetting().then(setSetting))

  if (setting === null) return error ? <FormError>{error}</FormError> : null

  function saveLimit() {
    const limit = Math.min(1000, Number(limitText.text || "0"))
    if (limit === setting!.limit) limitText.reset()
    else void run(() => api.setFileVersionsSetting({ limit })).then((err) => (err ? limitText.failed(err) : limitText.set(limit > 0 ? String(limit) : "")))
  }

  return (
    <>
      <SectionLabel>{t("keepVersions.label")}</SectionLabel>
      <Hint>{t("keepVersions.hint")}</Hint>
      <label className="mt-2 flex cursor-pointer items-center gap-2 text-sm">
        <input
          type="checkbox"
          checked={setting.enabled}
          disabled={saving}
          onChange={(e) => {
            const enabled = e.target.checked
            void run(() => api.setFileVersionsSetting({ enabled }))
          }}
          className="size-3.5 shrink-0 accent-primary"
        />
        {t("keepVersions.enable")}
      </label>
      <div className="mt-2 flex flex-wrap items-center gap-3">
        <Label htmlFor="file-versions-limit">{t("keepVersions.limit")}</Label>
        <Input
          id="file-versions-limit"
          inputMode="numeric"
          value={limitText.text}
          aria-invalid={limitText.unconfirmed || undefined}
          placeholder={t("keepVersions.all")}
          disabled={saving || !setting.enabled}
          className="w-32"
          onChange={(e) => limitText.set(e.target.value.replace(/[^0-9]/g, "").slice(0, 4))}
          onBlur={saveLimit}
        />
      </div>
      <Hint>{t("keepVersions.limitHint")}</Hint>
      {setting.count > 0 && (
        <div className="mt-2 flex flex-wrap items-center gap-3 text-[13px] text-muted-foreground">
          {t("keepVersions.usage", { count: setting.count, size: formatSize(setting.size) })}
          <Button size="sm" variant="outline" disabled={saving} onClick={() => setConfirmOpen(true)}>
            <Trash2 className="size-3.5" /> {t("keepVersions.deleteAll")}
          </Button>
        </div>
      )}
      {!confirmOpen && <FormError>{error}</FormError>}
      <ConfirmDialog
        open={confirmOpen}
        title={t("keepVersions.deleteAll")}
        description={t("keepVersions.deleteAllDescription", { count: setting.count })}
        confirmLabel={t("common.delete")}
        variant="destructive"
        onConfirm={() => void run(() => api.deleteAllFileVersions())}
        onCancel={() => setConfirmOpen(false)}
        pending={saving}
        error={error}
      />
    </>
  )
}

// Dozwolone typy przesyłanych plików z limitem dla każdego (zob. UploadPolicy po stronie API).
// Pusta lista = każdy typ. Limit to liczba MB albo puste pole (bez limitu).
interface RuleRow {
  key: number
  extension: string
  maxSizeMb: string
}

function UploadRulesSection() {
  const { t } = useLanguage()
  const [rows, setRows] = useState<RuleRow[] | null>(null)
  const [cadExtensions, setCadExtensions] = useState<string[]>([])
  const [saving, setSaving] = useState(false)
  const [saved, setSaved] = useState(false)
  const [error, setError] = useState("")
  const nextKey = useRef(0)

  function toRows(rules: UploadRule[]): RuleRow[] {
    return rules.map((r) => ({ key: nextKey.current++, extension: r.extension, maxSizeMb: r.maxSizeMb?.toString() ?? "" }))
  }

  useEffect(() => {
    api
      .getUploadRules()
      .then((info) => {
        setRows(toRows(info.rules))
        setCadExtensions(info.cadMacroExtensions)
      })
      .catch(() => setError(t("database.loadError")))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  if (rows === null) return error ? <FormError>{error}</FormError> : null

  const normalized = (ext: string) => {
    const e = ext.trim().toLowerCase()
    return e && !e.startsWith(".") ? "." + e : e
  }
  const listed = new Set(rows.map((r) => normalized(r.extension)))
  const missingCad = rows.length > 0 ? cadExtensions.filter((e) => !listed.has(e)) : []

  function update(key: number, patch: Partial<RuleRow>) {
    setSaved(false)
    setRows((rs) => rs!.map((r) => (r.key === key ? { ...r, ...patch } : r)))
  }

  function addRow(extension = "") {
    setSaved(false)
    setRows((rs) => [...rs!, { key: nextKey.current++, extension, maxSizeMb: "" }])
  }

  function addCadTypes() {
    setSaved(false)
    setRows((rs) => [
      ...rs!,
      ...cadExtensions.filter((e) => !listed.has(e)).map((e) => ({ key: nextKey.current++, extension: e, maxSizeMb: "" })),
    ])
  }

  async function save() {
    setSaving(true)
    setError("")
    setSaved(false)
    try {
      const rules = rows!
        .filter((r) => r.extension.trim() !== "")
        .map((r) => ({ extension: r.extension, maxSizeMb: r.maxSizeMb.trim() === "" ? null : Number(r.maxSizeMb) }))
      const result = await api.setUploadRules(rules)
      setRows(toRows(result.rules))
      setSaved(true)
    } catch (err) {
      setError(err instanceof Error ? err.message : t("uploadRules.saveFailed"))
    } finally {
      setSaving(false)
    }
  }

  return (
    <>
      <SectionLabel>{t("uploadRules.label")}</SectionLabel>
      <Hint>{t("uploadRules.hint")}</Hint>
      {rows.length > 0 && (
        <div className="mt-2 flex flex-col gap-1.5">
          <div className="grid grid-cols-[8rem_8rem_auto] gap-2 text-[11.5px] font-medium tracking-wide text-muted-foreground uppercase">
            <span>{t("uploadRules.ext")}</span>
            <span>{t("uploadRules.limit")}</span>
            <span />
          </div>
          {rows.map((r) => (
            <div key={r.key} className="grid grid-cols-[8rem_8rem_auto] items-center gap-2">
              <Input
                aria-label={t("uploadRules.ext")}
                value={r.extension}
                placeholder=".step"
                onChange={(e) => update(r.key, { extension: e.target.value })}
              />
              <Input
                aria-label={t("uploadRules.limit")}
                type="number"
                min={1}
                value={r.maxSizeMb}
                placeholder={t("uploadRules.nolimit")}
                onChange={(e) => update(r.key, { maxSizeMb: e.target.value })}
              />
              <div>
                <Button
                  size="icon-xs"
                  variant="ghost"
                  aria-label={t("uploadRules.remove")}
                  onClick={() => {
                    setSaved(false)
                    setRows((rs) => rs!.filter((x) => x.key !== r.key))
                  }}
                >
                  <Trash2 className="size-3.5 text-muted-foreground" />
                </Button>
              </div>
            </div>
          ))}
        </div>
      )}
      {missingCad.length > 0 && <Hint>{t("uploadRules.cadMissing", { list: missingCad.join(", ") })}</Hint>}
      <div className="mt-2 flex flex-wrap items-center gap-2">
        <Button variant="outline" onClick={() => addRow()}>
          {t("uploadRules.add")}
        </Button>
        <Button variant="outline" className="max-md:h-auto max-md:max-w-full max-md:py-1.5 max-md:whitespace-normal" onClick={addCadTypes} disabled={cadExtensions.every((e) => listed.has(e))}>
          {t("uploadRules.addCad")}
        </Button>
        <Button onClick={save} disabled={saving}>
          {t("common.save")}
        </Button>
        {saved && <Hint>{t("uploadRules.saved")}</Hint>}
      </div>
      <FormError>{error}</FormError>
    </>
  )
}

function RestoreSection() {
  const { t } = useLanguage()
  const fileInputRef = useRef<HTMLInputElement>(null)
  const [file, setFile] = useState<File | null>(null)
  const [confirmOpen, setConfirmOpen] = useState(false)
  const [restoring, setRestoring] = useState(false)
  const [error, setError] = useState("")
  const [result, setResult] = useState<{
    success: boolean
    warnings: string
    filesRestored: number
    filesReplaced: boolean
    filesMissing: number
    filesKept: number
    filesKeptIntact: number
    filesDamaged: number
    damagedFiles: string[]
  } | null>(null)
  // Przy błędach pg_restore serwer domyślnie NIE podmienia plików (baza i pliki z różnych chwil).
  const [replaceDespiteErrors, setReplaceDespiteErrors] = useState(false)

  async function performRestore() {
    if (!file) return
    setRestoring(true)
    setError("")
    try {
      const res = await api.restoreBackup(file, replaceDespiteErrors)
      setConfirmOpen(false)
      setResult(res)
    } catch (err) {
      setConfirmOpen(false)
      setError(err instanceof Error ? err.message : t("storage.restoreFailed"))
    } finally {
      setRestoring(false)
    }
  }

  return (
    <>
      <SectionLabel>{t("storage.restoreLabel")}</SectionLabel>
      {result ? (
        <div className="flex flex-col gap-2">
          <Hint>
            {result.success
              ? t("storage.restoreSuccess")
              : result.filesReplaced
                ? t("storage.restoreWarnings")
                : t("storage.restoreFilesKept")}{" "}
            {result.filesReplaced && t("storage.restoreDetail", { count: result.filesRestored })}
          </Hint>
          {result.filesKept > 0 && <Hint>{t("storage.restoreKept", { count: result.filesKept })}</Hint>}
          {result.filesKeptIntact > 0 && <Hint>{t("storage.restoreKeptIntact", { count: result.filesKeptIntact })}</Hint>}
          {result.filesDamaged > 0 && (
            <FormError>
              {t("storage.restoreDamaged", {
                count: result.filesDamaged,
                files: result.damagedFiles.join(", ") + (result.filesDamaged > result.damagedFiles.length ? "…" : ""),
              })}
            </FormError>
          )}
          {result.filesMissing > 0 && <FormError>{t("storage.restoreMissing", { count: result.filesMissing })}</FormError>}
          {result.warnings && (
            <pre className="max-h-32 overflow-auto rounded-md bg-muted p-2 text-[11px] whitespace-pre-wrap text-muted-foreground">
              {result.warnings}
            </pre>
          )}
          <div>
            <Button onClick={() => window.location.reload()}>{t("storage.reloadPageButton")}</Button>
          </div>
        </div>
      ) : (
        <div className="flex flex-col gap-2">
          <Hint>{t("storage.restoreHint")}</Hint>
          <input
            ref={fileInputRef}
            type="file"
            accept=".zip"
            className="hidden"
            onChange={(e) => setFile(e.target.files?.[0] ?? null)}
          />
          <div className="flex items-center gap-2">
            <Button variant="outline" onClick={() => fileInputRef.current?.click()} disabled={restoring}>
              {t("storage.chooseZipButton")}
            </Button>
            {file && <span className="text-[12.5px] text-muted-foreground">{file.name}</span>}
          </div>
          <label className="flex cursor-pointer items-center gap-2 text-sm">
            <input
              type="checkbox"
              checked={replaceDespiteErrors}
              onChange={(e) => setReplaceDespiteErrors(e.target.checked)}
              className="size-3.5 shrink-0 accent-primary"
            />
            {t("storage.restoreReplaceDespiteErrors")}
          </label>
          <div>
            <Button
              variant="destructive"
              onClick={() => setConfirmOpen(true)}
              disabled={!file || restoring}
            >
              {t("storage.restoreButton")}
            </Button>
          </div>
          <FormError>{error}</FormError>
        </div>
      )}

      <ConfirmDialog
        open={confirmOpen}
        title={t("storage.restoreConfirmTitle")}
        description={t("storage.restoreConfirmDescription", { name: file?.name ?? "" })}
        confirmLabel={t("storage.restoreConfirmButton")}
        variant="destructive"
        onConfirm={performRestore}
        onCancel={() => setConfirmOpen(false)}
      />
    </>
  )
}

function AutoBackupSection() {
  const { t, language } = useLanguage()
  const [schedule, setSchedule] = useState<BackupSchedule | null>(null)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState("")
  const [saved, setSaved] = useState(false)
  const [loadError, setLoadError] = useState(false)

  useEffect(() => {
    api.getBackupSchedule().then(setSchedule).catch(() => setLoadError(true))
  }, [])

  async function save(next: BackupSchedule) {
    // Zmiana pokazuje się w formularzu OD RAZU (optymistycznie), ale jeśli zapis się nie
    // powiedzie, wracamy do poprzedniego stanu — inaczej pole pokazywałoby wartość, której
    // serwer nigdy nie zaakceptował, i mogłaby "przy okazji" zapisać się dopiero przy
    // kolejnej, niepowiązanej zmianie.
    const previous = schedule
    setSchedule(next)
    setSaving(true)
    setError("")
    setSaved(false)
    try {
      const result = await api.updateBackupSchedule(next)
      setSchedule(result)
      setSaved(true)
    } catch (err) {
      setSchedule(previous)
      setError(err instanceof Error ? err.message : t("backup.saveFailed"))
    } finally {
      setSaving(false)
    }
  }

  if (loadError) return <Hint>{t("database.loadError")}</Hint>

  if (!schedule) return null

  const time = `${pad2(schedule.hour)}:${pad2(schedule.minute)}`

  function updateTime(value: string) {
    const [h, m] = value.split(":").map(Number)
    if (Number.isNaN(h) || Number.isNaN(m)) return
    save({ ...schedule!, hour: h, minute: m })
  }

  return (
    <>
      <SectionLabel>{t("backup.autoLabel")}</SectionLabel>
      <div className="flex flex-col gap-3">
        <label className="flex cursor-pointer items-center gap-2 text-sm">
          <input
            type="checkbox"
            checked={schedule.enabled}
            onChange={(e) => save({ ...schedule, enabled: e.target.checked })}
            disabled={saving}
            className="size-3.5 shrink-0 accent-primary"
          />
          {t("backup.enableToggle")}
        </label>

        <div className="flex flex-wrap items-end gap-3">
          <div className="flex flex-col gap-1">
            <Label>{t("backup.frequencyLabel")}</Label>
            <Select
              value={schedule.frequency}
              onValueChange={(v) => {
                const frequency = v as BackupFrequency
                save({
                  ...schedule,
                  frequency,
                  dayOfWeek: frequency === "weekly" ? (schedule.dayOfWeek ?? 1) : schedule.dayOfWeek,
                  dayOfMonth: frequency === "monthly" ? (schedule.dayOfMonth ?? 1) : schedule.dayOfMonth,
                })
              }}
            >
              <SelectTrigger disabled={saving} className="min-w-36">
                <SelectValue>
                  {(v: string) =>
                    t(FREQUENCY_OPTIONS.find((o) => o.value === v)!.labelKey)
                  }
                </SelectValue>
              </SelectTrigger>
              <SelectContent>
                {FREQUENCY_OPTIONS.map((o) => (
                  <SelectItem key={o.value} value={o.value}>
                    {t(o.labelKey)}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>

          {schedule.frequency === "weekly" && (
            <div className="flex flex-col gap-1">
              <Label>{t("backup.dayOfWeekLabel")}</Label>
              <Select
                value={String(schedule.dayOfWeek ?? 1)}
                onValueChange={(v) => save({ ...schedule, dayOfWeek: Number(v) })}
              >
                <SelectTrigger disabled={saving} className="min-w-32">
                  <SelectValue>
                    {(v: string) =>
                      t(DAY_OF_WEEK_OPTIONS.find((o) => o.value === Number(v))!.labelKey)
                    }
                  </SelectValue>
                </SelectTrigger>
                <SelectContent>
                  {DAY_OF_WEEK_OPTIONS.map((o) => (
                    <SelectItem key={o.value} value={String(o.value)}>
                      {t(o.labelKey)}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
          )}

          {schedule.frequency === "monthly" && (
            <div className="flex flex-col gap-1">
              <Label htmlFor="backup-day-of-month">{t("backup.dayOfMonthLabel")}</Label>
              <Input
                id="backup-day-of-month"
                type="number"
                min={1}
                max={31}
                value={schedule.dayOfMonth ?? 1}
                disabled={saving}
                className="w-20"
                onChange={(e) => {
                  const day = Number(e.target.value)
                  if (day >= 1 && day <= 31) save({ ...schedule, dayOfMonth: day })
                }}
              />
            </div>
          )}

          <div className="flex flex-col gap-1">
            <Label htmlFor="backup-time">{t("backup.timeLabel")}</Label>
            <Input
              id="backup-time"
              type="time"
              value={time}
              disabled={saving}
              className="w-28"
              onChange={(e) => updateTime(e.target.value)}
            />
          </div>

          <div className="flex flex-col gap-1">
            <Label htmlFor="backup-retention">{t("backup.retentionLabel")}</Label>
            <Input
              id="backup-retention"
              type="number"
              min={1}
              max={365}
              value={schedule.retentionCount}
              disabled={saving}
              className="w-20"
              onChange={(e) => {
                const count = Number(e.target.value)
                if (count >= 1 && count <= 365) save({ ...schedule, retentionCount: count })
              }}
            />
          </div>
        </div>

        <Hint>
          {schedule.lastRunAt
            ? t("backup.lastRun", { when: new Date(schedule.lastRunAt).toLocaleString(language) })
            : t("backup.neverRun")}
        </Hint>
        <FormError>{error}</FormError>
        {saved && !error && <Hint>{t("backup.saved")}</Hint>}
      </div>
    </>
  )
}

function DangerZoneSection() {
  const { t } = useLanguage()
  const [confirmOpen, setConfirmOpen] = useState(false)
  const [typedPhrase, setTypedPhrase] = useState("")
  const [clearing, setClearing] = useState(false)
  const [error, setError] = useState("")
  const [done, setDone] = useState(false)
  // Domyślnie wszystko zaznaczone (odtwarza dawne zachowanie "wyczyść wszystko"), ale
  // administrator może odznaczyć wybrane kategorie — np. zostawić katalog Materiałów,
  // czyszcząc tylko Projekty/Elementy.
  const [scopeProjects, setScopeProjects] = useState(true)
  const [scopeMaterials, setScopeMaterials] = useState(true)
  const [scopeProcesses, setScopeProcesses] = useState(true)
  const [scopeManufacturers, setScopeManufacturers] = useState(true)
  const [scopeClients, setScopeClients] = useState(true)
  const [scopeCompany, setScopeCompany] = useState(true)

  const phrase = t("storage.clearDatabasePhrase")
  const noneSelected =
    !scopeProjects && !scopeMaterials && !scopeProcesses && !scopeManufacturers && !scopeClients && !scopeCompany

  function openConfirm() {
    setTypedPhrase("")
    setError("")
    setDone(false)
    setScopeProjects(true)
    setScopeMaterials(true)
    setScopeProcesses(true)
    setScopeManufacturers(true)
    setScopeClients(true)
    setConfirmOpen(true)
  }

  async function performClear() {
    setClearing(true)
    setError("")
    try {
      await api.clearDatabase({
        projects: scopeProjects,
        materials: scopeMaterials,
        processes: scopeProcesses,
        manufacturers: scopeManufacturers,
        clients: scopeClients,
        company: scopeCompany,
      })
      setDone(true)
    } catch (err) {
      setError(err instanceof Error ? err.message : t("storage.clearDatabaseFailed"))
    } finally {
      setClearing(false)
    }
  }

  return (
    <>
      <SectionLabel>{t("storage.dangerZoneLabel")}</SectionLabel>
      <div className="flex flex-col gap-2">
        <Hint>{t("storage.clearDatabaseHint")}</Hint>
        <div>
          <Button variant="destructive" onClick={openConfirm}>
            {t("storage.clearDatabaseButton")}
          </Button>
        </div>
      </div>

      {/* Trzy fazy w JEDNYM oknie (potwierdzenie -> w trakcie -> zakończono), zamiast
          zamykać dialog i pokazywać wynik osobno w tle strony -- okno "w trakcie" i
          "zakończono" celowo NIE da się zamknąć inaczej niż przyciskiem OK (który od razu
          przeładowuje stronę), żeby po czyszczeniu nigdzie nie zostały żadne nieaktualne
          dane wciąż trzymane w pamięci przeglądarki (zaznaczenia, zbuforowane listy itp.). */}
      <Dialog open={confirmOpen} onOpenChange={(next) => !clearing && !done && setConfirmOpen(next)}>
        <DialogContent showCloseButton={!clearing && !done}>
          {done ? (
            <>
              <DialogHeader>
                <DialogTitle>{t("storage.clearDatabaseDoneTitle")}</DialogTitle>
                <DialogDescription>{t("storage.clearDatabaseDoneDescription")}</DialogDescription>
              </DialogHeader>
              <DialogFooter>
                <Button onClick={() => window.location.reload()}>{t("common.ok")}</Button>
              </DialogFooter>
            </>
          ) : clearing ? (
            <>
              <DialogHeader>
                <DialogTitle>{t("storage.clearDatabaseInProgressTitle")}</DialogTitle>
                <DialogDescription>{t("storage.clearDatabaseInProgressDescription")}</DialogDescription>
              </DialogHeader>
              <div className="flex items-center justify-center py-4">
                <Loader2 className="size-6 animate-spin text-muted-foreground" />
              </div>
            </>
          ) : (
            <>
              <DialogHeader>
                <DialogTitle>{t("storage.clearDatabaseConfirmTitle")}</DialogTitle>
                <DialogDescription>
                  {t("storage.clearDatabaseConfirmDescription", { phrase })}
                </DialogDescription>
              </DialogHeader>
              <div className="flex flex-col gap-3">
                <div className="flex flex-col gap-1.5">
                  <Label>{t("storage.clearScopeLabel")}</Label>
                  <label className="flex cursor-pointer items-center gap-2 text-sm">
                    <input
                      type="checkbox"
                      checked={scopeProjects}
                      onChange={(e) => setScopeProjects(e.target.checked)}
                      className="size-3.5 shrink-0 accent-primary"
                    />
                    {t("storage.clearScopeProjects")}
                  </label>
                  <label className="flex cursor-pointer items-center gap-2 text-sm">
                    <input
                      type="checkbox"
                      checked={scopeMaterials}
                      onChange={(e) => setScopeMaterials(e.target.checked)}
                      className="size-3.5 shrink-0 accent-primary"
                    />
                    {t("storage.clearScopeMaterials")}
                  </label>
                  <label className="flex cursor-pointer items-center gap-2 text-sm">
                    <input
                      type="checkbox"
                      checked={scopeProcesses}
                      onChange={(e) => setScopeProcesses(e.target.checked)}
                      className="size-3.5 shrink-0 accent-primary"
                    />
                    {t("storage.clearScopeProcesses")}
                  </label>
                  <label className="flex cursor-pointer items-center gap-2 text-sm">
                    <input
                      type="checkbox"
                      checked={scopeManufacturers}
                      onChange={(e) => setScopeManufacturers(e.target.checked)}
                      className="size-3.5 shrink-0 accent-primary"
                    />
                    {t("storage.clearScopeManufacturers")}
                  </label>
                  <label className="flex cursor-pointer items-center gap-2 text-sm">
                    <input
                      type="checkbox"
                      checked={scopeClients}
                      onChange={(e) => setScopeClients(e.target.checked)}
                      className="size-3.5 shrink-0 accent-primary"
                    />
                    {t("storage.clearScopeClients")}
                  </label>
                  <label className="flex cursor-pointer items-center gap-2 text-sm">
                    <input
                      type="checkbox"
                      checked={scopeCompany}
                      onChange={(e) => setScopeCompany(e.target.checked)}
                      className="size-3.5 shrink-0 accent-primary"
                    />
                    {t("storage.clearScopeCompany")}
                  </label>
                  {noneSelected && <Hint>{t("storage.clearScopeNoneSelected")}</Hint>}
                </div>

                <div className="flex flex-col gap-2">
                  <Label htmlFor="clear-database-phrase">
                    {t("storage.clearDatabasePhraseLabel", { phrase })}
                  </Label>
                  <Input
                    id="clear-database-phrase"
                    value={typedPhrase}
                    onChange={(e) => setTypedPhrase(e.target.value)}
                    autoComplete="off"
                  />
                </div>
                <FormError>{error}</FormError>
              </div>
              <DialogFooter>
                <Button variant="outline" onClick={() => setConfirmOpen(false)}>
                  {t("common.cancel")}
                </Button>
                <Button
                  variant="destructive"
                  onClick={performClear}
                  disabled={typedPhrase !== phrase || noneSelected}
                >
                  {t("storage.clearDatabaseConfirmButton")}
                </Button>
              </DialogFooter>
            </>
          )}
        </DialogContent>
      </Dialog>
    </>
  )
}

export { StorageSettingsView }
