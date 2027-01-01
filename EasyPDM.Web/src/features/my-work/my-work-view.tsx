import { useCallback, useEffect, useState } from "react"
import {
  ArrowUpRight,
  Check,
  ChevronDown,
  ChevronRight,
  ChevronsDownUp,
  ChevronsUpDown,
  CircleCheck,
  MessageSquareWarning,
  Star,
  Trash2,
} from "lucide-react"

import { api } from "@/api/client"
import type { MyWork, MyWorkAssembly, ProgressEntry } from "@/api/types"
import { Button } from "@/components/ui/button"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { Textarea } from "@/components/ui/textarea"
import { MyCandidatesCard } from "@/features/my-work/my-candidates-card"
import { MyProblemsCard } from "@/features/my-work/my-problems-card"
import { useLanguage } from "@/i18n/use-language"
import { cn } from "@/lib/utils"

// "My work" (main menu): the projects I take part in, the assemblies assigned to me in each, and
// their progress reports one under another. A project I lead shows all its assemblies that have
// people on them, and I accept each report or send it back with remarks. My latest report can be
// deleted for a while after writing it (Settings -> Users) and only until it is reviewed.
//
// Each assembly folds down to its first line (name, revision, progress), and the project header
// folds or unfolds all of its assemblies at once, so a long list stays short. Which ones are
// folded is a per-browser convenience kept in localStorage; it may be unavailable (private
// mode), and then everything simply starts unfolded.
const COLLAPSED_KEY = "pdm_my_work_collapsed"

function loadCollapsed(): Set<string> {
  try {
    const raw = localStorage.getItem(COLLAPSED_KEY)
    const ids: unknown = raw ? JSON.parse(raw) : []
    return new Set(Array.isArray(ids) ? ids.filter((x): x is string => typeof x === "string") : [])
  } catch {
    return new Set()
  }
}

function saveCollapsed(ids: Set<string>) {
  try {
    localStorage.setItem(COLLAPSED_KEY, JSON.stringify([...ids]))
  } catch {
    // Not stored: the folding still works until the page is reloaded.
  }
}

function MyWorkView({
  onOpenProject,
  onOpenItem,
  onOpenDatabaseItem,
}: {
  // An item on its own, in "Whole database": a problem may be on one in a project I am not in.
  onOpenDatabaseItem: (itemId: string) => void
  onOpenProject: (projectId: string) => void
  onOpenItem: (projectId: string, itemId: string) => void
}) {
  const { t } = useLanguage()
  const [work, setWork] = useState<MyWork | null>(null)
  const [error, setError] = useState("")
  const [collapsed, setCollapsed] = useState<Set<string>>(loadCollapsed)

  const setFolded = useCallback((itemIds: string[], folded: boolean) => {
    setCollapsed((prev) => {
      const next = new Set(prev)
      for (const id of itemIds) {
        if (folded) next.add(id)
        else next.delete(id)
      }
      saveCollapsed(next)
      return next
    })
  }, [])

  const reload = useCallback(async () => {
    try {
      setWork(await api.getMyWork())
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    }
  }, [])

  useEffect(() => {
    void reload()
  }, [reload])

  if (!work) return error ? <FormError>{error}</FormError> : <Hint>{t("common.loading")}</Hint>

  return (
    <div className="mx-auto flex max-w-4xl flex-col gap-4">
      <h2 className="text-lg font-semibold tracking-tight">{t("myWork.title")}</h2>
      <MyProblemsCard onOpenItem={onOpenDatabaseItem} />
      <MyCandidatesCard onOpenItem={onOpenDatabaseItem} />
      {work.projects.length === 0 && <Hint>{t("myWork.noProjects")}</Hint>}
      {work.projects.map((p) => {
        const ids = p.assemblies.map((a) => a.itemId)
        const allFolded = ids.length > 0 && ids.every((id) => collapsed.has(id))
        const foldAllLabel = allFolded ? t("myWork.expandAll") : t("myWork.collapseAll")
        return (
          <div key={p.projectId} className={PANEL_CARD}>
            <div className="flex items-center gap-2">
              <div className="min-w-0 flex-1 truncate text-xl font-semibold tracking-tight">{p.projectName}</div>
              {p.isLead && (
                <span className="rounded-full bg-primary/15 px-2 py-0.5 text-[11.5px] font-medium text-primary">
                  {t("myWork.youLead")}
                </span>
              )}
              <Button
                type="button"
                size="icon-xs"
                onClick={() => onOpenProject(p.projectId)}
                aria-label={t("client.goToProjectAria")}
                title={t("client.goToProjectAria")}
              >
                <ArrowUpRight />
              </Button>
              {ids.length > 0 && (
                <Button
                  type="button"
                  size="icon-xs"
                  variant="outline"
                  onClick={() => setFolded(ids, !allFolded)}
                  aria-label={foldAllLabel}
                  title={foldAllLabel}
                >
                  {allFolded ? <ChevronsUpDown /> : <ChevronsDownUp />}
                </Button>
              )}
            </div>
            {p.assemblies.length === 0 ? (
              <Hint>{p.isLead ? t("myWork.noAssembliesLead") : t("myWork.noAssemblies")}</Hint>
            ) : (
              <div className="mt-2 flex flex-col gap-3">
                {p.assemblies.map((a) => (
                  <AssemblyProgress
                    key={a.itemId}
                    assembly={a}
                    onOpen={() => onOpenItem(p.projectId, a.itemId)}
                    isLead={p.isLead}
                    deleteMinutes={work.deleteMinutes}
                    milestones={p.milestones}
                    onChanged={reload}
                    folded={collapsed.has(a.itemId)}
                    onToggleFolded={() => setFolded([a.itemId], !collapsed.has(a.itemId))}
                  />
                ))}
              </div>
            )}
          </div>
        )
      })}
    </div>
  )
}

function AssemblyProgress({
  assembly,
  isLead,
  deleteMinutes,
  milestones,
  onChanged,
  onOpen,
  folded,
  onToggleFolded,
}: {
  assembly: MyWorkAssembly
  // In order, named in the project's main language; empty with milestones off.
  milestones: { id: number; name: string }[]
  onOpen: () => void
  folded: boolean
  onToggleFolded: () => void
  isLead: boolean
  deleteMinutes: number
  onChanged: () => Promise<void>
}) {
  const { t } = useLanguage()
  const [note, setNote] = useState("")
  const [percent, setPercent] = useState("")
  const [error, setError] = useState("")
  // The server works the progress out (MyWorkEndpoints.cs): with milestones, the mean over those
  // that apply and done when each is at 100 % and accepted; without, the latest report.
  const { overallPercent: latest, done, currentMilestoneId } = assembly.progress
  const states = new Map(assembly.progress.milestones.map((m) => [m.id, m]))
  const withMilestones = milestones.length > 0
  const applicable = milestones.filter((m) => !states.get(m.id)?.skipped)
  // A report goes to the current milestone unless another is picked; once all are reported at
  // 100 %, to the last that applies (a correction).
  const [picked, setPicked] = useState<number | null>(null)
  const reportMilestone =
    (picked !== null && applicable.some((m) => m.id === picked) ? picked : null) ??
    currentMilestoneId ??
    applicable[applicable.length - 1]?.id ??
    null
  const nameOf = (id: number | null) => milestones.find((x) => x.id === id)?.name ?? ""

  async function run(action: () => Promise<unknown>) {
    setError("")
    try {
      await action()
      await onChanged()
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    }
  }

  return (
    <div className="rounded-lg border p-3">
      {/* First line: the assembly itself -- number, name and revision -- which people refer to it
          by, and which opens it in its project; the progress bar on the right. Who works on it
          goes on the line below. */}
      <div className="flex items-center gap-2">
        <Button
          type="button"
          size="icon-xs"
          variant="ghost"
          onClick={onToggleFolded}
          aria-expanded={!folded}
          aria-label={folded ? t("myWork.expand") : t("myWork.collapse")}
          title={folded ? t("myWork.expand") : t("myWork.collapse")}
        >
          {folded ? <ChevronRight /> : <ChevronDown />}
        </Button>
        <button
          type="button"
          onClick={onOpen}
          className="group flex min-w-0 items-baseline gap-2 rounded-md text-left hover:text-primary"
          title={t("myWork.openAssembly")}
        >
          {/* The record name as everywhere else (tree, BOM, file names) and the revision, in one
              piece and one style: "4(Drive frame) rev. A". */}
          <span className="truncate text-lg font-semibold group-hover:underline">
            {assembly.label}
            {assembly.revisionLabel && ` ${t("item.revisionShort")} ${assembly.revisionLabel}`}
          </span>
          {done && (
            <CircleCheck className="size-5 shrink-0 self-center text-emerald-500" aria-label={t("myWork.done")}>
              <title>{t("myWork.done")}</title>
            </CircleCheck>
          )}
          <ArrowUpRight className="size-4 shrink-0 self-center text-muted-foreground group-hover:text-primary" />
        </button>
        <div className="ml-auto flex shrink-0 items-center gap-2 text-[12.5px] text-muted-foreground">
          <div className="h-1.5 w-28 overflow-hidden rounded-full bg-muted">
            <div className="h-full rounded-full bg-primary" style={{ width: `${latest}%` }} />
          </div>
          {latest}%{withMilestones && ` ${t("myWork.overall")}`}
        </div>
      </div>
      {/* Folded, only the line above stays: who works on it, the reports, the review buttons and
          the form for a new report all go. */}
      {!folded && (
        <>
          <div className="mt-1 flex flex-wrap gap-x-3 gap-y-0.5 text-[12.5px] text-muted-foreground">
            {assembly.assignees.map((u) => (
              <span key={u.userId} className="inline-flex items-center gap-1">
                {u.isLead && <Star className="size-3 fill-amber-400 text-amber-400" />}
                {u.name}
              </span>
            ))}
          </div>

          {withMilestones && (
            <MilestoneStrip
              milestones={milestones}
              states={states}
              currentId={currentMilestoneId}
              canSkip={assembly.canSkip}
              onRestore={(id) => run(() => api.skipMilestone(assembly.itemId, id, false))}
            />
          )}

          {assembly.entries.length === 0 ? (
            <Hint>{t("myWork.noEntries")}</Hint>
          ) : (
            <ul className="mt-2 flex flex-col gap-1.5">
              {assembly.entries.map((e) => (
                <EntryRow key={e.id} entry={e} isLead={isLead} onRun={run} milestone={withMilestones ? nameOf(e.milestoneId) : ""} />
              ))}
            </ul>
          )}

          {withMilestones && (assembly.canReport || assembly.canSkip) && (
            <div className="mt-2 flex flex-wrap items-center gap-2 text-sm">
              {currentMilestoneId === null ? (
                <span className="text-muted-foreground">{t("myWork.allMilestonesDone")}</span>
              ) : (
                <span className="font-medium">{t("myWork.milestoneCurrent", { name: nameOf(currentMilestoneId) })}</span>
              )}
              {assembly.canSkip && currentMilestoneId !== null && (
                <Button
                  type="button"
                  size="xs"
                  variant="outline"
                  title={t("myWork.notApplicableHint")}
                  onClick={() => run(() => api.skipMilestone(assembly.itemId, currentMilestoneId, true))}
                >
                  {t("myWork.notApplicable")}
                </Button>
              )}
            </div>
          )}

          {assembly.canReport && (
            <div className="mt-2 flex flex-col gap-1.5">
              <div className="flex items-start gap-2">
                {withMilestones && reportMilestone !== null && (
                  <Select value={String(reportMilestone)} onValueChange={(v) => setPicked(Number(v))}>
                    <SelectTrigger className="w-44" aria-label={t("myWork.milestoneFor")}>
                      <SelectValue>{(v: string) => nameOf(Number(v))}</SelectValue>
                    </SelectTrigger>
                    <SelectContent>
                      {applicable.map((m) => (
                        <SelectItem key={m.id} value={String(m.id)}>
                          {milestones.indexOf(m) + 1}. {m.name}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                )}
                <Textarea
                  className="min-h-9 flex-1"
                  rows={1}
                  value={note}
                  placeholder={t("myWork.notePlaceholder")}
                  onChange={(e) => setNote(e.target.value)}
                />
                <div className="flex items-center gap-1">
                  <Input
                    className="w-20"
                    type="number"
                    min={0}
                    max={100}
                    value={percent}
                    placeholder="%"
                    aria-label={t("myWork.percent")}
                    onChange={(e) => setPercent(e.target.value)}
                  />
                  <span className="text-sm text-muted-foreground">%</span>
                </div>
                <Button
                  type="button"
                  size="sm"
                  disabled={note.trim() === "" || percent === ""}
                  onClick={() =>
                    run(async () => {
                      await api.addProgress(assembly.itemId, note, Number(percent), withMilestones ? reportMilestone : null)
                      setNote("")
                      setPercent("")
                    })
                  }
                >
                  {t("myWork.addEntry")}
                </Button>
              </div>
              <Hint>{t("myWork.deleteHint", { minutes: deleteMinutes })}</Hint>
            </div>
          )}
          <FormError>{error}</FormError>
        </>
      )}
    </div>
  )
}

// The milestones in order as steps: each with its own progress, the current one marked, a finished
// and accepted one ticked, one that does not apply here struck through -- clicking it brings it
// back, for whoever may decide that.
function MilestoneStrip({
  milestones,
  states,
  currentId,
  canSkip,
  onRestore,
}: {
  milestones: { id: number; name: string }[]
  states: Map<number, { percent: number; accepted: boolean; skipped: boolean }>
  currentId: number | null
  canSkip: boolean
  onRestore: (id: number) => void
}) {
  const { t } = useLanguage()
  return (
    <ol className="mt-2 flex flex-wrap gap-1.5">
      {milestones.map((m, index) => {
        const state = states.get(m.id) ?? { percent: 0, accepted: false, skipped: false }
        const name = m.name
        const label = `${index + 1}. ${name}`
        if (state.skipped)
          return (
            <li key={m.id}>
              <button
                type="button"
                disabled={!canSkip}
                onClick={() => onRestore(m.id)}
                title={t("myWork.skippedMilestone", { name })}
                aria-label={t("myWork.restoreMilestone", { name })}
                className="rounded-full border border-dashed px-2.5 py-0.5 text-[12.5px] text-muted-foreground line-through enabled:hover:text-foreground"
              >
                {label}
              </button>
            </li>
          )
        return (
          <li
            key={m.id}
            className={cn(
              "inline-flex items-center gap-1.5 rounded-full border px-2.5 py-0.5 text-[12.5px]",
              m.id === currentId && "border-primary bg-primary/10 font-medium text-primary",
              state.percent === 100 && state.accepted && "border-emerald-500/40 text-emerald-600 dark:text-emerald-400"
            )}
          >
            {state.percent === 100 && state.accepted && <Check className="size-3.5" />}
            {label}
            <span className="tabular-nums text-muted-foreground">{state.percent}%</span>
          </li>
        )
      })}
    </ol>
  )
}

function EntryRow({
  entry,
  isLead,
  onRun,
  milestone,
}: {
  entry: ProgressEntry
  isLead: boolean
  // The name of the milestone the entry is about, or "" without milestones.
  milestone: string
  onRun: (action: () => Promise<unknown>) => Promise<void>
}) {
  const { t, language } = useLanguage()
  const [commenting, setCommenting] = useState(false)
  const [comment, setComment] = useState("")
  const when = new Date(entry.createdAt).toLocaleString(language)

  return (
    <li
      className={cn(
        "rounded-md bg-muted/40 px-2.5 py-1.5 text-sm",
        entry.reviewStatus === "remarks" && "ring-1 ring-amber-500/40",
        entry.reviewStatus === "accepted" && "ring-1 ring-emerald-500/30"
      )}
    >
      <div className="flex items-start gap-2">
        <span className="w-12 shrink-0 font-medium tabular-nums">{entry.percent}%</span>
        <div className="min-w-0 flex-1">
          {milestone && <div className="text-[12px] font-medium text-primary">{milestone}</div>}
          <div className="whitespace-pre-wrap">{entry.note}</div>
          <div className="text-[12px] text-muted-foreground">
            {entry.authorName} · {when}
          </div>
          {entry.reviewStatus && (
            <div
              className={cn(
                "mt-1 text-[12.5px]",
                entry.reviewStatus === "accepted" ? "text-emerald-600 dark:text-emerald-400" : "text-amber-600 dark:text-amber-400"
              )}
            >
              {entry.reviewStatus === "accepted" ? t("myWork.accepted") : t("myWork.remarks")}
              {entry.reviewComment && `: ${entry.reviewComment}`}
              <span className="text-muted-foreground"> — {entry.reviewerName}</span>
            </div>
          )}
        </div>
        <div className="flex shrink-0 items-center gap-1">
          {isLead && (
            <>
              <Button
                type="button"
                size="xs"
                variant="outline"
                onClick={() => onRun(() => api.reviewProgress(entry.id, "accepted", ""))}
              >
                <Check /> {t("myWork.accept")}
              </Button>
              <Button type="button" size="xs" variant="outline" onClick={() => setCommenting((v) => !v)}>
                <MessageSquareWarning /> {t("myWork.addRemarks")}
              </Button>
            </>
          )}
          {entry.canDelete && (
            <Button
              type="button"
              size="icon-xs"
              variant="ghost"
              aria-label={t("myWork.deleteEntry")}
              title={t("myWork.deleteEntry")}
              onClick={() => onRun(() => api.deleteProgress(entry.id))}
            >
              <Trash2 />
            </Button>
          )}
        </div>
      </div>
      {commenting && (
        <div className="mt-1.5 flex items-start gap-2">
          <Textarea
            className="min-h-9 flex-1"
            rows={2}
            value={comment}
            placeholder={t("myWork.remarksPlaceholder")}
            onChange={(e) => setComment(e.target.value)}
          />
          <Button
            type="button"
            size="sm"
            disabled={comment.trim() === ""}
            onClick={() =>
              onRun(async () => {
                await api.reviewProgress(entry.id, "remarks", comment)
                setCommenting(false)
                setComment("")
              })
            }
          >
            {t("myWork.sendRemarks")}
          </Button>
        </div>
      )}
    </li>
  )
}

export { MilestoneStrip, MyWorkView }
