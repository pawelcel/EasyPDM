import { useCallback, useEffect, useState } from "react"
import { Paperclip, TriangleAlert } from "lucide-react"

import { api } from "@/api/client"
import { PROBLEM_STATUS_KEYS, revisionLabel, type ItemProblem, type ProblemStatus } from "@/api/types"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Label } from "@/components/ui/label"
import { SectionLabel } from "@/components/ui/section-label"
import { Textarea } from "@/components/ui/textarea"
import { useProblemCounts } from "@/features/items/use-problem-counts"
import { ReportProblemDialog } from "@/features/items/report-problem-dialog"
import { useLanguage } from "@/i18n/use-language"

const STATUS_VARIANTS: Record<ProblemStatus, "destructive" | "secondary" | "default" | "outline"> = {
  open: "destructive",
  to_fix: "default",
  fixed: "secondary",
  rejected: "outline",
  withdrawn: "outline",
}

// Problems reported on a Part or Assembly: the unresolved ones first, the closed ones kept below
// as their history. What each person may do comes from the server (canDecide, canWithdraw).
function ProblemsPanel({ itemId, itemLabel }: { itemId: string; itemLabel: string }) {
  const { t, language } = useLanguage()
  const { refetch: refetchCounts } = useProblemCounts()
  const [problems, setProblems] = useState<ItemProblem[]>([])
  const [loadError, setLoadError] = useState("")
  const [reporting, setReporting] = useState(false)
  const [deciding, setDeciding] = useState<{ problem: ItemProblem; status: ProblemStatus } | null>(null)
  const [comment, setComment] = useState("")
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const reload = useCallback(async () => {
    try {
      setProblems(await api.getProblems(itemId))
      setLoadError("")
    } catch (err) {
      setLoadError(err instanceof Error ? err.message : String(err))
    }
  }, [itemId])

  useEffect(() => {
    void reload()
  }, [reload])

  async function changed() {
    refetchCounts()
    await reload()
  }

  function start(problem: ItemProblem, status: ProblemStatus) {
    setComment("")
    setError(null)
    setDeciding({ problem, status })
  }

  async function decide() {
    if (!deciding) return
    if (deciding.status === "rejected" && !comment.trim()) {
      setError(t("problem.reasonRequired"))
      return
    }
    setPending(true)
    setError(null)
    try {
      await api.decideProblem(deciding.problem.id, deciding.status, comment.trim() || undefined)
      setDeciding(null)
      await changed()
    } catch (err) {
      setError(err instanceof Error ? err.message : t("problem.decideFailed"))
    } finally {
      setPending(false)
    }
  }

  return (
    <>
      <div className="flex items-center justify-between gap-2">
        <SectionLabel>{t("problem.title")}</SectionLabel>
        <Button size="sm" variant="outline" onClick={() => setReporting(true)}>
          <TriangleAlert className="size-3.5" /> {t("problem.report")}
        </Button>
      </div>
      <FormError>{loadError}</FormError>
      {problems.length === 0 && !loadError ? (
        <Hint>{t("problem.empty")}</Hint>
      ) : (
        <ul className="mt-1 flex max-h-80 flex-col gap-2 overflow-y-auto p-px">
          {problems.map((p) => (
            <li key={p.id} className="rounded-lg bg-muted/30 p-2 ring-1 ring-foreground/10">
              <div className="flex flex-wrap items-start justify-between gap-x-2 gap-y-1">
                <Badge variant={STATUS_VARIANTS[p.status]}>{t(PROBLEM_STATUS_KEYS[p.status])}</Badge>
                <span className="text-[12px] text-muted-foreground">
                  {[
                    p.createdBy ?? "—",
                    new Date(p.createdAt).toLocaleString(language),
                    p.revisionNumber !== null && `${t("item.revisionShort")} ${revisionLabel(p.revisionNumber)}`,
                  ]
                    .filter(Boolean)
                    .join(" · ")}
                </span>
              </div>
              <p className="mt-1 text-sm break-words whitespace-pre-wrap">{p.description}</p>
              {p.attachments.length > 0 && (
                <div className="mt-1 flex flex-wrap gap-x-3 gap-y-1">
                  {p.attachments.map((a) => (
                    <a
                      key={a.id}
                      href={api.problemAttachmentUrl(a.id)}
                      className="inline-flex items-center gap-1 text-[12.5px] text-primary underline-offset-4 hover:underline"
                    >
                      <Paperclip className="size-3" /> {a.fileName}
                    </a>
                  ))}
                </div>
              )}
              {p.decidedAt && (
                <div className="mt-1.5 border-l-2 pl-2 text-[12.5px] text-muted-foreground">
                  {p.decisionComment && (
                    <p className="break-words whitespace-pre-wrap text-foreground">{p.decisionComment}</p>
                  )}
                  {p.status === "fixed" && p.fixedRevisionNumber !== null && (
                    <p>{t("problem.fixedIn", { revision: revisionLabel(p.fixedRevisionNumber) })}</p>
                  )}
                  <p>{[p.decidedBy ?? "—", new Date(p.decidedAt).toLocaleString(language)].join(" · ")}</p>
                </div>
              )}
              {(p.canDecide || p.canWithdraw) && (
                <div className="mt-2 flex flex-wrap gap-1.5">
                  {p.canDecide && p.status === "open" && (
                    <Button size="sm" onClick={() => start(p, "to_fix")}>
                      {t("problem.accept")}
                    </Button>
                  )}
                  {p.canDecide && (
                    <Button
                      size="sm"
                      variant={p.status === "to_fix" ? "default" : "outline"}
                      onClick={() => start(p, "fixed")}
                    >
                      {t("problem.markFixed")}
                    </Button>
                  )}
                  {p.canDecide && (
                    <Button size="sm" variant="outline" onClick={() => start(p, "rejected")}>
                      {t("problem.reject")}
                    </Button>
                  )}
                  {p.canWithdraw && (
                    <Button size="sm" variant="ghost" onClick={() => start(p, "withdrawn")}>
                      {t("problem.withdraw")}
                    </Button>
                  )}
                </div>
              )}
            </li>
          ))}
        </ul>
      )}

      <ReportProblemDialog
        itemId={itemId}
        itemLabel={itemLabel}
        open={reporting}
        onOpenChange={setReporting}
        onReported={changed}
      />

      {deciding && (
        <ConfirmDialog
          open
          title={t(PROBLEM_STATUS_KEYS[deciding.status])}
          description={
            <div className="flex flex-col gap-2">
              <p className="line-clamp-3 break-words">{deciding.problem.description}</p>
              {deciding.status !== "withdrawn" && (
                <>
                  <Label htmlFor="problem-comment">
                    {t(deciding.status === "rejected" ? "problem.reasonLabel" : "problem.commentLabel")}
                  </Label>
                  <Textarea
                    id="problem-comment"
                    value={comment}
                    maxLength={4000}
                    rows={3}
                    onChange={(e) => setComment(e.target.value)}
                  />
                </>
              )}
            </div>
          }
          confirmLabel={t("problem.save")}
          onConfirm={decide}
          onCancel={() => setDeciding(null)}
          pending={pending}
          error={error}
        />
      )}
    </>
  )
}

export { ProblemsPanel }
