import { useEffect, useState } from "react"
import { ArrowDown, ArrowUp, Plus, Trash2 } from "lucide-react"

import { api } from "@/api/client"
import type { ProjectMilestone, ProjectMilestones } from "@/api/types"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { SectionLabel } from "@/components/ui/section-label"
import { useLanguage } from "@/i18n/use-language"
import { cn } from "@/lib/utils"

// The project's milestones: the company's (Settings -> Milestones), which this project can switch
// off, then milestones of its own; any of them with a due date. The project's assemblies report on
// this list in My work. The project's lead or an administrator changes it; everyone else reads it.
function ProjectMilestonesCard({ projectId, onChanged }: { projectId: string; onChanged: () => void }) {
  const { t, language } = useLanguage()
  const [data, setData] = useState<ProjectMilestones | null>(null)
  const [names, setNames] = useState<Record<number, string>>({})
  const [draft, setDraft] = useState("")
  const [error, setError] = useState("")

  function show(next: ProjectMilestones) {
    setData(next)
    setNames(Object.fromEntries(next.milestones.map((m) => [m.id, m.name])))
  }

  useEffect(() => {
    api.getProjectMilestones(projectId).then(show).catch(() => setData(null))
  }, [projectId])

  async function run(action: () => Promise<ProjectMilestones>) {
    setError("")
    try {
      show(await action())
      onChanged()
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    }
  }

  if (!data) return null
  const canEdit = data.canEdit
  const own = data.milestones.filter((m) => m.own)

  function move(m: ProjectMilestone, delta: number) {
    const ids = own.map((x) => x.id)
    const from = ids.indexOf(m.id)
    const to = from + delta
    if (to < 0 || to >= ids.length) return
    ;[ids[from], ids[to]] = [ids[to], ids[from]]
    void run(() => api.reorderProjectMilestones(projectId, ids))
  }

  function add() {
    const name = draft.trim()
    if (!name) return
    setDraft("")
    void run(() => api.addProjectMilestone(projectId, name))
  }

  const formatDate = (iso: string) => new Date(`${iso}T00:00:00`).toLocaleDateString(language)
  let position = 0

  return (
    <div className={PANEL_CARD}>
      <SectionLabel>{t("projectMilestones.title")}</SectionLabel>
      <Hint>{data.enabled ? t("projectMilestones.hint") : t("projectMilestones.off")}</Hint>

      <ul className="mt-3 flex flex-col gap-1.5">
        {data.milestones.map((m) => {
          if (!m.disabled) position += 1
          const ownIndex = own.findIndex((x) => x.id === m.id)
          return (
            <li key={m.id} className={cn("flex items-center gap-2", m.disabled && "text-muted-foreground")}>
              <span className="w-6 shrink-0 text-right text-sm tabular-nums">{m.disabled ? "–" : `${position}.`}</span>

              {m.own && canEdit ? (
                <Input
                  className="min-w-0 flex-1"
                  value={names[m.id] ?? ""}
                  aria-label={t("projectMilestones.name")}
                  onChange={(e) => setNames((n) => ({ ...n, [m.id]: e.target.value }))}
                  onBlur={() => {
                    const name = (names[m.id] ?? "").trim()
                    if (name && name !== m.name) void run(() => api.renameProjectMilestone(projectId, m.id, name))
                    else setNames((n) => ({ ...n, [m.id]: m.name }))
                  }}
                />
              ) : (
                <span className={cn("min-w-0 flex-1 truncate text-sm", m.disabled && "line-through")}>{m.name}</span>
              )}
              {m.own && <Badge variant="outline">{t("projectMilestones.own")}</Badge>}

              {canEdit ? (
                <Input
                  type="date"
                  className="w-36 shrink-0"
                  disabled={m.disabled}
                  value={m.dueDate ?? ""}
                  aria-label={t("projectMilestones.dueDate", { name: m.name })}
                  title={t("projectMilestones.dueDate", { name: m.name })}
                  onChange={(e) => void run(() => api.updateProjectMilestone(projectId, m.id, { dueDate: e.target.value }))}
                />
              ) : (
                m.dueDate && <span className="shrink-0 text-sm text-muted-foreground">{formatDate(m.dueDate)}</span>
              )}

              {canEdit &&
                (m.own ? (
                  <div className="flex shrink-0 items-center">
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-sm"
                      disabled={ownIndex === 0}
                      aria-label={t("projectMilestones.moveUp")}
                      onClick={() => move(m, -1)}
                    >
                      <ArrowUp />
                    </Button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-sm"
                      disabled={ownIndex === own.length - 1}
                      aria-label={t("projectMilestones.moveDown")}
                      onClick={() => move(m, 1)}
                    >
                      <ArrowDown />
                    </Button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-sm"
                      aria-label={t("projectMilestones.delete", { name: m.name })}
                      title={t("projectMilestones.delete", { name: m.name })}
                      onClick={() => run(() => api.deleteProjectMilestone(projectId, m.id))}
                    >
                      <Trash2 />
                    </Button>
                  </div>
                ) : (
                  <label className="flex w-[5.5rem] shrink-0 items-center gap-1.5 text-sm">
                    <input
                      type="checkbox"
                      checked={!m.disabled}
                      onChange={(e) => run(() => api.updateProjectMilestone(projectId, m.id, { disabled: !e.target.checked }))}
                    />
                    {t("projectMilestones.inProject")}
                  </label>
                ))}
            </li>
          )
        })}
      </ul>

      {canEdit ? (
        <div className="mt-3 flex items-center gap-2 border-t pt-3">
          <Input
            value={draft}
            placeholder={t("projectMilestones.newPlaceholder")}
            aria-label={t("projectMilestones.newPlaceholder")}
            onChange={(e) => setDraft(e.target.value)}
            onKeyDown={(e) => e.key === "Enter" && add()}
          />
          <Button type="button" size="sm" disabled={draft.trim() === ""} onClick={add}>
            <Plus /> {t("projectMilestones.add")}
          </Button>
        </div>
      ) : (
        <div className="mt-2">
          <Hint>{t("projectMilestones.readOnly")}</Hint>
        </div>
      )}
      <FormError>{error}</FormError>
    </div>
  )
}

export { ProjectMilestonesCard }
