import { useEffect, useState } from "react"

import { api } from "@/api/client"
import type { ItemProgress } from "@/api/types"
import { Hint } from "@/components/ui/hint"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { SectionLabel } from "@/components/ui/section-label"
import { MilestoneStrip } from "@/features/my-work/my-work-view"
import { useLanguage } from "@/i18n/use-language"
import { cn } from "@/lib/utils"

// An assembly's milestones and the progress entries written in My work, with the lead's reviews,
// shown read-only: they are written, reviewed and deleted only in My work. With nobody assigned
// yet it says so with milestones on, and is left out with them off. reloadKey changes when the
// people on the assembly do.
function AssemblyMilestonesCard({ itemId, reloadKey }: { itemId: string; reloadKey: number }) {
  const { t, language } = useLanguage()
  const [data, setData] = useState<ItemProgress | null>(null)

  useEffect(() => {
    api.getItemProgress(itemId).then(setData).catch(() => setData(null))
  }, [itemId, reloadKey])

  if (!data) return null
  const withMilestones = data.milestonesEnabled && data.milestones.length > 0
  // Without milestones the card is only "Progress", which nobody can report while nobody is
  // assigned: it stays out then instead of warning. With milestones it stays, with the warning.
  if (!withMilestones && !data.assigned) return null
  const names = new Map(data.milestones.map((m) => [m.id, m.name]))
  const states = new Map(data.progress.milestones.map((m) => [m.id, m]))
  const p = data.progress

  return (
    <div className={PANEL_CARD}>
      <SectionLabel>{withMilestones ? t("assemblyMilestones.title") : t("assemblyMilestones.titleOff")}</SectionLabel>

      {!data.assigned && (
        <div className="rounded-md bg-amber-500/10 px-3 py-2 text-sm text-amber-700 ring-1 ring-amber-500/30 dark:text-amber-300">
          {t("assemblyMilestones.nobodyAssigned")}
        </div>
      )}

      {(data.assigned || data.entries.length > 0) && (
        <>
          <div className="mt-1 flex items-center gap-3">
            <div className="h-1.5 flex-1 overflow-hidden rounded-full bg-muted">
              <div className={cn("h-full rounded-full", p.done ? "bg-emerald-500" : "bg-primary")} style={{ width: `${p.overallPercent}%` }} />
            </div>
            <span className="w-10 text-right text-sm tabular-nums">{p.overallPercent}%</span>
          </div>
          {withMilestones && (
            <MilestoneStrip milestones={data.milestones} states={states} currentId={p.currentMilestoneId} canSkip={false} onRestore={() => {}} />
          )}

          {data.entries.length === 0 ? (
            <div className="mt-3">
              <Hint>{t("assemblyMilestones.noEntries")}</Hint>
            </div>
          ) : (
            <ul className="mt-3 flex flex-col gap-1.5">
              {data.entries.map((e) => (
                <li
                  key={e.id}
                  className={cn(
                    "rounded-md bg-muted/40 px-2.5 py-1.5 text-sm",
                    e.reviewStatus === "remarks" && "ring-1 ring-amber-500/40",
                    e.reviewStatus === "accepted" && "ring-1 ring-emerald-500/30"
                  )}
                >
                  <div className="flex items-start gap-2">
                    <span className="w-12 shrink-0 font-medium tabular-nums">{e.percent}%</span>
                    <div className="min-w-0 flex-1">
                      {withMilestones && e.milestoneId !== null && names.has(e.milestoneId) && (
                        <div className="text-[12px] font-medium text-primary">{names.get(e.milestoneId)}</div>
                      )}
                      <div className="whitespace-pre-wrap">{e.note}</div>
                      <div className="text-[12px] text-muted-foreground">
                        {e.authorName} · {new Date(e.createdAt).toLocaleString(language)}
                      </div>
                      {e.reviewStatus && (
                        <div
                          className={cn(
                            "mt-1 text-[12.5px]",
                            e.reviewStatus === "accepted" ? "text-emerald-600 dark:text-emerald-400" : "text-amber-600 dark:text-amber-400"
                          )}
                        >
                          {e.reviewStatus === "accepted" ? t("myWork.accepted") : t("myWork.remarks")}
                          {e.reviewComment && `: ${e.reviewComment}`}
                          <span className="text-muted-foreground"> — {e.reviewerName}</span>
                        </div>
                      )}
                    </div>
                  </div>
                </li>
              ))}
            </ul>
          )}
          <div className="mt-2">
            <Hint>{t("assemblyMilestones.readOnly")}</Hint>
          </div>
        </>
      )}
    </div>
  )
}

export { AssemblyMilestonesCard }
