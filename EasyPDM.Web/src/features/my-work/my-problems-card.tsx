import { useEffect, useState } from "react"
import { ArrowUpRight } from "lucide-react"

import { api } from "@/api/client"
import { PROBLEM_STATUS_KEYS, revisionLabel, type MyProblem } from "@/api/types"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { FormError } from "@/components/ui/form-error"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { useLanguage } from "@/i18n/use-language"

// Unresolved problems waiting for me: on items I hold, and on my own that nobody holds. Not shown
// while there are none. They are decided on the item itself, where its files are.
function MyProblemsCard({ onOpenItem }: { onOpenItem: (itemId: string) => void }) {
  const { t, language } = useLanguage()
  const [problems, setProblems] = useState<MyProblem[]>([])
  const [error, setError] = useState("")

  useEffect(() => {
    let cancelled = false
    api
      .getMyProblems()
      .then((rows) => !cancelled && setProblems(rows))
      .catch((err) => !cancelled && setError(err instanceof Error ? err.message : String(err)))
    return () => {
      cancelled = true
    }
  }, [])

  if (error) return <FormError>{error}</FormError>
  if (problems.length === 0) return null

  return (
    <div className={PANEL_CARD}>
      <div className="text-xl font-semibold tracking-tight">{t("problem.myWorkTitle", { count: problems.length })}</div>
      <ul className="mt-2 flex flex-col gap-2">
        {problems.map((p) => (
          <li key={p.id} className="flex items-start gap-2 rounded-lg bg-muted/30 p-2 ring-1 ring-foreground/10">
            <div className="min-w-0 flex-1">
              <div className="flex flex-wrap items-center gap-2">
                <span className="text-sm font-medium break-words">{p.itemLabel}</span>
                <Badge variant={p.status === "open" ? "destructive" : "default"}>{t(PROBLEM_STATUS_KEYS[p.status])}</Badge>
              </div>
              <p className="line-clamp-3 text-sm break-words whitespace-pre-wrap">{p.description}</p>
              <p className="text-[12px] text-muted-foreground">
                {[
                  p.createdBy ?? "—",
                  new Date(p.createdAt).toLocaleDateString(language),
                  p.revisionNumber !== null && `${t("item.revisionShort")} ${revisionLabel(p.revisionNumber)}`,
                ]
                  .filter(Boolean)
                  .join(" · ")}
              </p>
            </div>
            <Button
              type="button"
              size="icon-xs"
              onClick={() => onOpenItem(p.itemId)}
              aria-label={t("item.goToItemAria")}
              title={t("item.goToItemAria")}
            >
              <ArrowUpRight />
            </Button>
          </li>
        ))}
      </ul>
    </div>
  )
}

export { MyProblemsCard }
