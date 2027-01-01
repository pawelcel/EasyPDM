import { Check, Image, Rotate3d, Trash2 } from "lucide-react"
import { useEffect, useState } from "react"

import { api } from "@/api/client"
import type { Candidate, CandidateBom } from "@/api/types"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { SectionLabel } from "@/components/ui/section-label"
import { useLanguage } from "@/i18n/use-language"
import { formatSize, formatUploadedAt } from "@/lib/file-meta"

import { CandidatePreviewDialog, useCandidateViews } from "@/features/items/candidate-preview-dialog"

// Files of colleagues waiting beside the valid one until the project's lead picks one of them
// (CandidateEndpoints.cs). A card of its own in the item's panel, not there at all while there are none.
function CandidatesPanel({
  itemId,
  status,
  refreshSignal,
  onAccepted,
}: {
  itemId: string
  status: string | null
  refreshSignal: unknown
  onAccepted: () => Promise<void>
}) {
  const { t, language } = useLanguage()
  const [canPick, setCanPick] = useState(false)
  const [candidates, setCandidates] = useState<Candidate[]>([])
  const [asking, setAsking] = useState<{ what: "accept" | "delete"; candidate: Candidate } | null>(null)
  const [removeMissing, setRemoveMissing] = useState(true)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState("")
  const [viewing, setViewing] = useState<Candidate | null>(null)
  const viewsOf = useCandidateViews()

  useEffect(() => {
    let cancelled = false
    api
      .getCandidates(itemId)
      .then((data) => {
        if (cancelled) return
        setCanPick(data.canPick)
        setCandidates(data.candidates)
      })
      .catch(() => !cancelled && setCandidates([]))
    return () => {
      cancelled = true
    }
  }, [itemId, refreshSignal])

  function ask(what: "accept" | "delete", candidate: Candidate) {
    setError("")
    setRemoveMissing(true)
    setAsking({ what, candidate })
  }

  async function perform() {
    if (!asking) return
    setPending(true)
    setError("")
    try {
      if (asking.what === "accept") await api.acceptCandidate(asking.candidate.id, removeMissing)
      else await api.deleteCandidate(asking.candidate.id)
      const data = await api.getCandidates(itemId)
      setCandidates(data.candidates)
      setAsking(null)
      if (asking.what === "accept") await onAccepted()
    } catch (err) {
      setError(err instanceof Error ? err.message : t("fileVersions.failed"))
    } finally {
      setPending(false)
    }
  }

  function bomLines(bom: CandidateBom) {
    return [
      ...bom.added.map((l) => `+ ${l.item} × ${l.quantity}`),
      ...bom.changed.map((l) => `${l.item}: ${l.from} → ${l.to}`),
      ...bom.missing.map((l) => `− ${l.item} × ${l.quantity}`),
    ]
  }

  if (candidates.length === 0) return null
  const missing = asking?.candidate.bom?.missing ?? []

  return (
    <div className={PANEL_CARD}>
      <SectionLabel>{t("candidates.title", { count: candidates.length })}</SectionLabel>
      <ul className="mt-1 flex flex-col gap-2">
        {candidates.map((c) => (
          <li key={c.id} className="flex items-start justify-between gap-2 rounded-lg bg-muted/30 p-2 text-[13px] ring-1 ring-foreground/10 max-md:flex-wrap">
            <div className="min-w-0 flex-1 max-md:basis-full">
              <div className="flex flex-wrap items-center gap-2">
                <span className="font-medium">{c.createdBy ?? "—"}</span>
                <span className="text-muted-foreground">{formatUploadedAt(c.submittedAt, language)}</span>
                {c.basedOn !== "current" && (
                  <Badge variant="outline" title={t(c.basedOn === "older" ? "candidates.olderHint" : "candidates.unknownHint")}>
                    {t(c.basedOn === "older" ? "candidates.older" : "candidates.unknown")}
                  </Badge>
                )}
              </div>
              {c.comment && <p className="break-words whitespace-pre-wrap">{c.comment}</p>}
              <div className="flex flex-wrap gap-x-3">
                {c.files
                  .filter((f) => f.role !== "image" && f.role !== "mesh")
                  .map((f) => (
                    <a
                      key={f.id}
                      className="break-all text-primary hover:underline"
                      href={api.candidateFileUrl(f.id)}
                      title={formatSize(f.fileSize) ?? undefined}
                      download
                    >
                      {f.fileName}
                    </a>
                  ))}
              </div>
              {c.bom && bomLines(c.bom).length > 0 && (
                <div className="text-muted-foreground">
                  {t("candidates.bomChanges", { changes: bomLines(c.bom).join(", ") })}
                  {c.bom.unchanged > 0 && ` (${t("candidates.bomUnchanged", { count: c.bom.unchanged })})`}
                </div>
              )}
            </div>
            <div className="flex shrink-0 items-center gap-1">
              {(viewsOf(c).mesh || viewsOf(c).image) && (
                <Button size="xs" variant="outline" onClick={() => setViewing(c)}>
                  {viewsOf(c).mesh ? <Rotate3d className="size-3" /> : <Image className="size-3" />}
                  {t(viewsOf(c).mesh ? "candidates.preview3d" : "candidates.preview")}
                </Button>
              )}
              {canPick && (
                <Button size="xs" variant="outline" disabled={status === "sprawdzany" || status === "anulowana"}
                  title={status === "sprawdzany" ? t("candidates.inReview") : undefined} onClick={() => ask("accept", c)}>
                  <Check className="size-3" /> {t("candidates.accept")}
                </Button>
              )}
              {c.canDelete && (
                <Button size="icon-xs" variant="ghost" aria-label={t("candidates.delete")} title={t("candidates.delete")} onClick={() => ask("delete", c)}>
                  <Trash2 className="size-3 text-muted-foreground" />
                </Button>
              )}
            </div>
          </li>
        ))}
      </ul>

      {viewing && <CandidatePreviewDialog candidate={viewing} onClose={() => setViewing(null)} />}

      {asking && (
        <ConfirmDialog
          open
          title={t(asking.what === "accept" ? "candidates.acceptTitle" : "candidates.deleteTitle", { name: asking.candidate.createdBy ?? "—" })}
          description={
            asking.what === "delete" ? (
              t("candidates.deleteDescription")
            ) : (
              <span className="flex flex-col gap-2">
                <span>{t("candidates.acceptDescription")}</span>
                {status === "wydany" && <span>{t("candidates.newRevision")}</span>}
                {asking.candidate.basedOn === "older" && <span className="font-medium text-foreground">{t("candidates.olderHint")}</span>}
                {asking.candidate.basedOn === "unknown" && <span className="font-medium text-foreground">{t("candidates.unknownHint")}</span>}
                {missing.length > 0 && (
                  <label className="flex items-start gap-2">
                    <input type="checkbox" className="mt-0.5 size-3.5 shrink-0 accent-primary" checked={removeMissing} onChange={(e) => setRemoveMissing(e.target.checked)} />
                    <span>{t("candidates.removeMissing", { items: missing.map((l) => l.item).join(", ") })}</span>
                  </label>
                )}
              </span>
            )
          }
          confirmLabel={t(asking.what === "accept" ? "candidates.accept" : "common.delete")}
          variant={asking.what === "accept" ? "default" : "destructive"}
          onConfirm={() => void perform()}
          onCancel={() => setAsking(null)}
          pending={pending}
          error={error}
        />
      )}
    </div>
  )
}

export { CandidatesPanel }
