import { useEffect, useRef, useState } from "react"
import { DndContext, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core"
import { SortableContext, arrayMove, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable"
import { CSS } from "@dnd-kit/utilities"
import { GripVertical, Plus, Trash2 } from "lucide-react"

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
import { useReconnected } from "@/hooks/use-reconnected"
import { useDraft } from "@/hooks/use-draft"

// The project's milestones: the company's (Settings -> Milestones), which this project can switch
// off, and milestones of its own, in one order the project drags like BOM rows (an own milestone
// can sit between two of the company's); any of them with a due date. The project's assemblies
// report on this list in My work. The project's lead or an administrator changes it.
function ProjectMilestonesCard({
  projectId,
  reloadKey,
  onChanged,
}: {
  projectId: string
  reloadKey: number
  onChanged: () => void
}) {
  const { t, language } = useLanguage()
  const [data, setData] = useState<ProjectMilestones | null>(null)
  const [draft, setDraft] = useState("")
  const [error, setError] = useState("")
  // In state only after the next render, too late for a double click.
  const adding = useRef(false)
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 4 } }))

  useEffect(() => {
    api.getProjectMilestones(projectId).then(setData).catch(() => setData(null))
  }, [projectId, reloadKey])
  useReconnected(() => api.getProjectMilestones(projectId).then(setData))

  // Resolves to the error, or null when it was saved.
  async function run(action: () => Promise<ProjectMilestones>) {
    setError("")
    try {
      setData(await action())
      onChanged()
      return null
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
      return err
    }
  }

  if (!data) return null
  const canEdit = data.canEdit

  function handleDragEnd(event: DragEndEvent) {
    if (!data || !event.over || event.active.id === event.over.id) return
    const ids = data.milestones.map((m) => m.id)
    const reordered = arrayMove(data.milestones, ids.indexOf(Number(event.active.id)), ids.indexOf(Number(event.over.id)))
    // Shown in the new order at once; the server's answer confirms it (or puts it back on error).
    setData({ ...data, milestones: reordered })
    void run(() => api.reorderProjectMilestones(projectId, reordered.map((m) => m.id))).then((err) => {
      if (err) void run(() => api.getProjectMilestones(projectId))
    })
  }

  function add() {
    const name = draft.trim()
    if (!name || adding.current) return
    adding.current = true
    void run(() => api.addProjectMilestone(projectId, name)).then((err) => {
      adding.current = false
      // Not what was typed in the meantime.
      if (!err) setDraft((typed) => (typed.trim() === name ? "" : typed))
    })
  }

  const formatDate = (iso: string) => new Date(`${iso}T00:00:00`).toLocaleDateString(language)
  // The number a milestone has in the project's sequence; switched-off ones have none.
  const numbers = new Map<number, number>()
  data.milestones.filter((m) => !m.disabled).forEach((m, i) => numbers.set(m.id, i + 1))

  return (
    <div className={PANEL_CARD}>
      <SectionLabel>{t("projectMilestones.title")}</SectionLabel>
      {/* On or off in this project; saved at once. They apply only when on in Settings too. */}
      <label className="mb-1 flex items-center gap-2 text-sm">
        <input
          type="checkbox"
          checked={data.projectEnabled}
          disabled={!canEdit}
          onChange={(e) => run(() => api.setProjectMilestonesEnabled(projectId, e.target.checked))}
        />
        {t("projectMilestones.switchOn")}
      </label>
      <Hint>
        {!data.companyEnabled
          ? t("projectMilestones.off")
          : !data.projectEnabled
            ? t("projectMilestones.offInProject")
            : t("projectMilestones.hint")}
      </Hint>

      <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={handleDragEnd}>
        <SortableContext items={data.milestones.map((m) => m.id)} strategy={verticalListSortingStrategy}>
          <ul className="mt-3 flex flex-col gap-1.5">
            {data.milestones.map((m) => (
              <MilestoneRow
                key={m.id}
                milestone={m}
                number={numbers.get(m.id)}
                canEdit={canEdit}
                formatDate={formatDate}
                onRename={(name) => run(() => api.renameProjectMilestone(projectId, m.id, name))}
                onDueDate={(dueDate) => run(() => api.updateProjectMilestone(projectId, m.id, { dueDate }))}
                onToggle={(disabled) => run(() => api.updateProjectMilestone(projectId, m.id, { disabled }))}
                onDelete={() => run(() => api.deleteProjectMilestone(projectId, m.id))}
              />
            ))}
          </ul>
        </SortableContext>
      </DndContext>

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

function MilestoneRow({
  milestone: m,
  number,
  canEdit,
  formatDate,
  onRename,
  onDueDate,
  onToggle,
  onDelete,
}: {
  milestone: ProjectMilestone
  number: number | undefined
  canEdit: boolean
  formatDate: (iso: string) => string
  onRename: (name: string) => Promise<unknown>
  onDueDate: (dueDate: string) => void
  onToggle: (disabled: boolean) => void
  onDelete: () => void
}) {
  const { t } = useLanguage()
  const name = useDraft(m.name, `project-milestone:${m.id}`, !canEdit)
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({ id: m.id, disabled: !canEdit })

  // Saved when the field is left, if it changed; an emptied field goes back.
  function save() {
    const trimmed = name.text.trim()
    if (trimmed === m.name) return
    if (trimmed === "") {
      name.reset()
      return
    }
    void onRename(trimmed).then((err) => err && name.failed(err))
  }

  return (
    <li
      ref={setNodeRef}
      style={{ transform: CSS.Transform.toString(transform), transition }}
      className={cn("flex items-center gap-2", m.disabled && "text-muted-foreground", isDragging && "relative z-10 opacity-60")}
    >
      {canEdit && (
        <span
          {...attributes}
          {...listeners}
          className="cursor-grab touch-none text-muted-foreground/50 hover:text-muted-foreground active:cursor-grabbing"
          aria-label={t("projectMilestones.dragAria")}
        >
          <GripVertical className="size-4" />
        </span>
      )}
      <span className="w-6 shrink-0 text-right text-sm tabular-nums">{number ? `${number}.` : "–"}</span>

      {m.own && canEdit ? (
        <Input
          className="min-w-0 flex-1"
          value={name.text}
          aria-invalid={name.unconfirmed || undefined}
          aria-label={t("projectMilestones.name")}
          onChange={(e) => name.set(e.target.value)}
          onBlur={save}
          onKeyDown={(e) => e.key === "Enter" && (e.target as HTMLInputElement).blur()}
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
          onChange={(e) => onDueDate(e.target.value)}
        />
      ) : (
        m.dueDate && <span className="shrink-0 text-sm text-muted-foreground">{formatDate(m.dueDate)}</span>
      )}

      {canEdit &&
        (m.own ? (
          <Button
            type="button"
            variant="ghost"
            size="icon-sm"
            className="w-[5.5rem] shrink-0 justify-end"
            aria-label={t("projectMilestones.delete", { name: m.name })}
            title={t("projectMilestones.delete", { name: m.name })}
            onClick={onDelete}
          >
            <Trash2 />
          </Button>
        ) : (
          <label className="flex w-[5.5rem] shrink-0 items-center gap-1.5 text-sm">
            <input type="checkbox" checked={!m.disabled} onChange={(e) => onToggle(!e.target.checked)} />
            {t("projectMilestones.inProject")}
          </label>
        ))}
    </li>
  )
}

export { ProjectMilestonesCard }
