import { ChevronDown, ChevronRight, RotateCcw, Trash2 } from "lucide-react"
import { useEffect, useState } from "react"

import { api } from "@/api/client"
import type { FileVersion } from "@/api/types"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import { useAuth } from "@/features/auth/use-auth"
import { useLanguage } from "@/i18n/use-language"
import { formatSize, formatUploadedAt } from "@/lib/file-meta"

// CAD and drawing files that a later upload of the same revision replaced. Nothing is shown when
// there are none, which is always so unless an administrator turned keeping them on.
function FileVersionsList({
  itemId,
  locked,
  refreshSignal,
  onRestored,
}: {
  itemId: string
  locked: boolean
  refreshSignal: unknown
  onRestored: () => Promise<void>
}) {
  const { t, language } = useLanguage()
  const { user } = useAuth()
  const [versions, setVersions] = useState<FileVersion[]>([])
  const [open, setOpen] = useState(false)
  const [asking, setAsking] = useState<{ what: "restore" | "delete"; version: FileVersion } | null>(null)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState("")

  useEffect(() => {
    let cancelled = false
    api
      .getFileVersions(itemId)
      .then((data) => !cancelled && setVersions(data))
      .catch(() => !cancelled && setVersions([]))
    return () => {
      cancelled = true
    }
  }, [itemId, refreshSignal])

  async function perform() {
    if (!asking) return
    setPending(true)
    setError("")
    try {
      if (asking.what === "restore") {
        await api.restoreFileVersion(asking.version.id)
        await onRestored()
      } else {
        await api.deleteFileVersion(asking.version.id)
        setVersions(await api.getFileVersions(itemId))
      }
      setAsking(null)
    } catch (err) {
      setError(err instanceof Error ? err.message : t("fileVersions.failed"))
    } finally {
      setPending(false)
    }
  }

  if (versions.length === 0) return null

  const named = asking && {
    name: asking.version.fileName,
    at: formatUploadedAt(asking.version.uploadedAt, language),
  }
  const question =
    asking?.what === "delete"
      ? "fileVersions.deleteDescription"
      : asking?.version.role
        ? "fileVersions.restoreDescription"
        : "fileVersions.restoreAttachmentDescription"
  const Chevron = open ? ChevronDown : ChevronRight

  return (
    <div className="mb-3 rounded-lg bg-muted/30 p-2 ring-1 ring-foreground/10">
      <button
        type="button"
        aria-expanded={open}
        onClick={() => setOpen(!open)}
        className="flex w-full cursor-pointer items-center gap-1 text-[12.5px] font-medium text-muted-foreground"
      >
        <Chevron className="size-3.5" /> {t("fileVersions.title", { count: versions.length })}
      </button>

      {open && (
        <ul className="mt-1 flex flex-col gap-1">
          {versions.map((version) => (
            <li key={version.id} className="flex items-center justify-between gap-2 text-[13px] max-md:flex-wrap">
              <a className="truncate text-primary hover:underline" href={api.fileVersionUrl(version.id)} download>
                {version.fileName}
              </a>
              <div className="flex shrink-0 items-center gap-1 max-md:shrink">
                <span
                  className="text-muted-foreground"
                  title={t("fileVersions.replaced", {
                    at: [formatUploadedAt(version.replacedAt, language), version.replacedBy].filter(Boolean).join(" · "),
                  })}
                >
                  {[formatUploadedAt(version.uploadedAt, language), formatSize(version.fileSize), version.uploadedBy]
                    .filter(Boolean)
                    .join(" · ")}
                </span>
                <Button
                  size="icon-xs"
                  variant="ghost"
                  disabled={locked || !version.currentRevision}
                  title={version.currentRevision ? t("fileVersions.restore") : t("fileVersions.otherRevision")}
                  aria-label={t("fileVersions.restore")}
                  onClick={() => {
                    setError("")
                    setAsking({ what: "restore", version })
                  }}
                >
                  <RotateCcw className="size-3 text-muted-foreground" />
                </Button>
                {user?.role === "admin" && (
                  <Button
                    size="icon-xs"
                    variant="ghost"
                    aria-label={t("common.deleteNamed", { name: version.fileName })}
                    onClick={() => {
                      setError("")
                      setAsking({ what: "delete", version })
                    }}
                  >
                    <Trash2 className="size-3 text-muted-foreground" />
                  </Button>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}

      {asking && named && (
        <ConfirmDialog
          open
          title={t(asking.what === "restore" ? "fileVersions.restoreTitle" : "fileVersions.deleteTitle")}
          description={t(question, named)}
          confirmLabel={asking.what === "restore" ? t("fileVersions.restore") : t("common.delete")}
          variant={asking.what === "restore" ? "default" : "destructive"}
          onConfirm={() => void perform()}
          onCancel={() => setAsking(null)}
          pending={pending}
          error={error}
        />
      )}
    </div>
  )
}

export { FileVersionsList }
