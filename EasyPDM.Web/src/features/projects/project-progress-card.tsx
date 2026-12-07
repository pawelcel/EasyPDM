import { useEffect, useState } from "react"
import { Check, ChevronDown, ChevronRight } from "lucide-react"

import { api } from "@/api/client"
import type { ProjectAssemblyProgress, ProjectMilestoneProgress, ProjectMilestoneSummary } from "@/api/types"
import { Hint } from "@/components/ui/hint"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { SectionLabel } from "@/components/ui/section-label"
import { useLanguage } from "@/i18n/use-language"
import { cn } from "@/lib/utils"

function Bar({ percent, done }: { percent: number; done?: boolean }) {
  return (
    <div className="h-1.5 w-full overflow-hidden rounded-full bg-muted">
      <div className={cn("h-full rounded-full", done ? "bg-emerald-500" : "bg-primary")} style={{ width: `${percent}%` }} />
    </div>
  )
}

// The project's progress, from what its assemblies report in My work: per milestone across the
// project (mean over the assemblies it applies to, how many have it done and accepted, and late
// when its due date has passed before all have), then every assembly with its overall progress
// and milestones, a sub-assembly below the assembly it is used in. reloadKey changes when the
// project's milestones do.
function ProjectProgressCard({
  projectId,
  reloadKey,
  onSelectItem,
}: {
  projectId: string
  reloadKey: number
  onSelectItem?: (itemId: string) => void
}) {
  const { t, language } = useLanguage()
  const [data, setData] = useState<ProjectMilestoneProgress | null>(null)
  const [open, setOpen] = useState<Set<string>>(new Set())

  useEffect(() => {
    api.getProjectMilestoneProgress(projectId).then(setData).catch(() => setData(null))
  }, [projectId, reloadKey])

  // Without milestones (off in this project or in Settings) there is nothing to sum up here.
  if (!data || !data.enabled) return null
  const formatDate = (iso: string) => new Date(`${iso}T00:00:00`).toLocaleDateString(language)
  const names = new Map(data.milestones.map((m) => [m.id, m.name]))

  function toggle(key: string) {
    setOpen((prev) => {
      const next = new Set(prev)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      return next
    })
  }

  function milestoneRow(m: ProjectMilestoneSummary) {
    return (
      <li key={m.id} className="grid grid-cols-[minmax(0,1fr)_6rem_auto] items-center gap-x-3 gap-y-0.5">
        <span className="truncate text-sm">{m.name}</span>
        <Bar percent={m.averagePercent} done={m.applicableCount > 0 && m.doneCount === m.applicableCount} />
        <span className="text-right text-xs text-muted-foreground tabular-nums">
          {m.averagePercent}% · {t("projectProgress.done", { done: m.doneCount, count: m.applicableCount })}
        </span>
        {m.dueDate && (
          <span className={cn("col-span-3 text-xs", m.late ? "font-medium text-destructive" : "text-muted-foreground")}>
            {m.late ? t("projectProgress.late", { date: formatDate(m.dueDate) }) : t("projectProgress.due", { date: formatDate(m.dueDate) })}
          </span>
        )}
      </li>
    )
  }

  function assemblyRow(a: ProjectAssemblyProgress, depth: number, path: string) {
    const key = `${path}/${a.itemId}`
    const expanded = open.has(key)
    const p = a.progress
    return (
      <li key={a.itemId}>
        <div className="flex items-center gap-2 py-1" style={{ paddingLeft: depth * 18 }}>
          {a.children.length > 0 ? (
            <button
              type="button"
              className="shrink-0 text-muted-foreground hover:text-foreground"
              aria-label={expanded ? t("projectProgress.collapse") : t("projectProgress.expand")}
              aria-expanded={expanded}
              onClick={() => toggle(key)}
            >
              {expanded ? <ChevronDown className="size-4" /> : <ChevronRight className="size-4" />}
            </button>
          ) : (
            <span className="w-4 shrink-0" />
          )}
          <button
            type="button"
            className="min-w-0 flex-1 truncate text-left text-sm hover:underline"
            onClick={() => onSelectItem?.(a.itemId)}
          >
            {a.label}
          </button>
          {p.done && <Check className="size-4 shrink-0 text-emerald-600 dark:text-emerald-400" aria-label={t("projectProgress.doneAll")} />}
          <div className="w-24 shrink-0">
            <Bar percent={p.overallPercent} done={p.done} />
          </div>
          <span className="w-10 shrink-0 text-right text-xs text-muted-foreground tabular-nums">{p.overallPercent}%</span>
        </div>
        {p.milestones.length > 0 && (
          <ol className="flex flex-wrap gap-1 pb-1" style={{ paddingLeft: depth * 18 + 24 }}>
            {p.milestones.map((s) => (
              <li
                key={s.id}
                title={names.get(s.id)}
                className={cn(
                  "rounded-full border px-2 py-px text-[11.5px] tabular-nums",
                  s.skipped && "border-dashed text-muted-foreground line-through",
                  !s.skipped && s.id === p.currentMilestoneId && "border-primary bg-primary/10 text-primary",
                  !s.skipped && s.percent === 100 && s.accepted && "border-emerald-500/40 text-emerald-600 dark:text-emerald-400"
                )}
              >
                {names.get(s.id)} {s.skipped ? t("projectProgress.skipped") : `${s.percent}%`}
              </li>
            ))}
          </ol>
        )}
        {expanded && (
          <ul>
            {a.children.map((c) => assemblyRow(c, depth + 1, key))}
          </ul>
        )}
      </li>
    )
  }

  return (
    <div className={PANEL_CARD}>
      <SectionLabel>{t("projectProgress.title")}</SectionLabel>
      {data.milestones.length > 0 && (
        <>
          <Hint>{t("projectProgress.milestonesHint")}</Hint>
          <ul className="mt-2 mb-4 flex flex-col gap-2">
            {data.milestones.map((m) => milestoneRow(m))}
          </ul>
        </>
      )}
      {data.assemblies.length === 0 ? (
        <Hint>{t("projectProgress.noAssemblies")}</Hint>
      ) : (
        <ul className="divide-y">
          {data.assemblies.map((a) => assemblyRow(a, 0, ""))}
        </ul>
      )}
    </div>
  )
}

export { ProjectProgressCard }
