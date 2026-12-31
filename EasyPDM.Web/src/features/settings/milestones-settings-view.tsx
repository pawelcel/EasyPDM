import { useCallback, useEffect, useRef, useState } from "react"
import { DndContext, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core"
import { SortableContext, arrayMove, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable"
import { CSS } from "@dnd-kit/utilities"
import { Flag, FlagOff, GripVertical, Languages, Plus, Trash2 } from "lucide-react"

import { api } from "@/api/client"
import type { Milestone, MilestoneSettings, ProjectLanguage } from "@/api/types"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { SectionLabel } from "@/components/ui/section-label"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { useLanguage } from "@/i18n/use-language"
import { useReconnected } from "@/hooks/use-reconnected"
import { useDraft } from "@/hooks/use-draft"

type Texts = { languageId: number; name: string }[]

const textIn = (m: Milestone, languageId: number | undefined) => m.texts.find((x) => x.languageId === languageId)?.name ?? ""

// Settings -> Milestones (administrator): the stages every assembly's work goes through, in the
// order they are done -- My work reports progress per milestone and adds them up. Named in the
// default documentation language; the other documentation languages (Settings -> Language) are
// translations, and My work shows a project's milestones in that project's main language. Drag a
// row to reorder. Switched off, My work goes back to one percentage per assembly.
function MilestonesSettingsView() {
  const { t } = useLanguage()
  const [settings, setSettings] = useState<MilestoneSettings | null>(null)
  const [languages, setLanguages] = useState<ProjectLanguage[]>([])
  const [error, setError] = useState("")
  const [draft, setDraft] = useState("")
  // In state only after the next render, too late for a double click.
  const adding = useRef(false)
  const [deleting, setDeleting] = useState<Milestone | null>(null)
  const [translating, setTranslating] = useState<Milestone | null>(null)
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 4 } }))
  const defaultLanguage = languages.find((l) => l.isDefault)
  const others = languages.filter((l) => !l.isDefault)

  // Resolves to the error, or null when it was saved.
  const run = useCallback(async (action: () => Promise<MilestoneSettings>) => {
    setError("")
    try {
      setSettings(await action())
      return null
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
      return err
    }
  }, [])

  useEffect(() => {
    void run(() => api.getMilestones())
    api.getProjectLanguages().then(setLanguages).catch(() => setLanguages([]))
  }, [run])
  useReconnected(() => run(() => api.getMilestones()))

  if (!settings || !defaultLanguage) return error ? <FormError>{error}</FormError> : <Hint>{t("common.loading")}</Hint>

  function handleDragEnd(event: DragEndEvent) {
    if (!settings || !event.over || event.active.id === event.over.id) return
    const ids = settings.milestones.map((m) => m.id)
    const reordered = arrayMove(settings.milestones, ids.indexOf(Number(event.active.id)), ids.indexOf(Number(event.over.id)))
    // Shown in the new order at once; the server's answer confirms it (or puts it back on error).
    setSettings({ ...settings, milestones: reordered })
    void run(() => api.reorderMilestones(reordered.map((m) => m.id))).then((err) => {
      if (err) void run(() => api.getMilestones())
    })
  }

  function add() {
    if (!defaultLanguage || draft.trim() === "" || adding.current) return
    const name = draft.trim()
    adding.current = true
    void run(() => api.addMilestone([{ languageId: defaultLanguage.id, name }])).then((err) => {
      adding.current = false
      // Not what was typed in the meantime.
      if (!err) setDraft((typed) => (typed.trim() === name ? "" : typed))
    })
  }

  return (
    <div className="mx-auto max-w-2xl">
      <h2 className="mb-4 text-lg font-semibold tracking-tight">{t("milestones.title")}</h2>

      <div className="rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("milestones.title")}</SectionLabel>
        <Hint>{t("milestones.description")}</Hint>
        <div className="mt-2 flex gap-1.5">
          <Button size="sm" variant={settings.enabled ? "default" : "outline"} onClick={() => run(() => api.setMilestonesEnabled(true))}>
            <Flag className="size-3.5" /> {t("milestones.on")}
          </Button>
          <Button size="sm" variant={settings.enabled ? "outline" : "default"} onClick={() => run(() => api.setMilestonesEnabled(false))}>
            <FlagOff className="size-3.5" /> {t("milestones.off")}
          </Button>
        </div>
      </div>

      <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("milestones.listTitle")}</SectionLabel>
        <Hint>
          {settings.enabled ? t("milestones.listHint", { language: defaultLanguage.name }) : t("milestones.offHint")}
        </Hint>

        <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={handleDragEnd}>
          <SortableContext items={settings.milestones.map((m) => m.id)} strategy={verticalListSortingStrategy}>
            <div className="mt-3 flex flex-col gap-1.5">
              {settings.milestones.map((m, index) => (
                <MilestoneRow
                  key={m.id}
                  milestone={m}
                  index={index}
                  defaultLanguage={defaultLanguage}
                  translated={others.filter((l) => textIn(m, l.id)).length}
                  otherCount={others.length}
                  onRename={(name) =>
                    run(() =>
                      api.updateMilestone(m.id, [
                        ...m.texts.filter((x) => x.languageId !== defaultLanguage.id),
                        { languageId: defaultLanguage.id, name },
                      ])
                    )
                  }
                  onTranslate={() => setTranslating(m)}
                  onDelete={() => setDeleting(m)}
                />
              ))}
            </div>
          </SortableContext>
        </DndContext>

        {/* A new milestone goes last, named in the default language; translations follow. */}
        <div className="mt-3 flex items-center gap-2 border-t pt-3">
          <span className="w-10 shrink-0 pl-5 text-sm text-muted-foreground tabular-nums">{settings.milestones.length + 1}.</span>
          <Input
            value={draft}
            placeholder={t("milestones.newPlaceholder")}
            aria-label={t("milestones.newPlaceholder")}
            onChange={(e) => setDraft(e.target.value)}
            onKeyDown={(e) => e.key === "Enter" && add()}
          />
          <Button type="button" size="sm" disabled={draft.trim() === ""} onClick={add}>
            <Plus /> {t("milestones.add")}
          </Button>
        </div>
        <FormError>{error}</FormError>
      </div>

      {translating && (
        <TranslationsDialog
          milestone={translating}
          defaultLanguage={defaultLanguage}
          others={others}
          onClose={() => setTranslating(null)}
          onSave={async (texts) => {
            const err = await run(() => api.updateMilestone(translating.id, texts))
            if (!err) setTranslating(null)
          }}
        />
      )}

      <ConfirmDialog
        open={deleting !== null}
        title={t("milestones.deleteTitle")}
        description={deleting ? t("milestones.deleteDescription", { name: textIn(deleting, defaultLanguage.id) }) : ""}
        confirmLabel={t("milestones.delete")}
        variant="destructive"
        onCancel={() => setDeleting(null)}
        onConfirm={async () => {
          if (deleting) await run(() => api.deleteMilestone(deleting.id))
          setDeleting(null)
        }}
      />
    </div>
  )
}

function MilestoneRow({
  milestone,
  index,
  defaultLanguage,
  translated,
  otherCount,
  onRename,
  onTranslate,
  onDelete,
}: {
  milestone: Milestone
  index: number
  defaultLanguage: ProjectLanguage
  translated: number
  otherCount: number
  onRename: (name: string) => Promise<unknown>
  onTranslate: () => void
  onDelete: () => void
}) {
  const { t } = useLanguage()
  const current = textIn(milestone, defaultLanguage.id)
  const name = useDraft(current, `milestone:${milestone.id}`)
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({ id: milestone.id })

  // Saved when the field is left, if it changed; an emptied field goes back, since the default
  // language's name is the milestone's name.
  function save() {
    const trimmed = name.text.trim()
    if (trimmed === current) return
    if (trimmed === "") {
      name.reset()
      return
    }
    void onRename(trimmed).then((err) => err && name.failed(err))
  }

  return (
    <div
      ref={setNodeRef}
      style={{ transform: CSS.Transform.toString(transform), transition }}
      className={`flex items-center gap-2 ${isDragging ? "relative z-10 opacity-60" : ""}`}
    >
      <span
        {...attributes}
        {...listeners}
        className="cursor-grab touch-none text-muted-foreground/50 hover:text-muted-foreground active:cursor-grabbing"
        aria-label={t("milestones.dragAria")}
      >
        <GripVertical className="size-4" />
      </span>
      <span className="w-5 shrink-0 text-sm font-medium tabular-nums">{index + 1}.</span>
      <Input
        value={name.text}
        aria-invalid={name.unconfirmed || undefined}
        aria-label={`${index + 1}. ${defaultLanguage.name}`}
        onChange={(e) => name.set(e.target.value)}
        onBlur={save}
        onKeyDown={(e) => e.key === "Enter" && (e.target as HTMLInputElement).blur()}
      />
      {otherCount > 0 && (
        <Button type="button" size="sm" variant="outline" className="shrink-0" title={t("milestones.translations")} onClick={onTranslate}>
          <Languages /> {translated}/{otherCount}
        </Button>
      )}
      <Button
        type="button"
        size="icon-sm"
        variant="ghost"
        aria-label={t("milestones.delete")}
        title={t("milestones.delete")}
        onClick={onDelete}
      >
        <Trash2 />
      </Button>
    </div>
  )
}

// The milestone's name in one other documentation language at a time, picked from a list (with a
// dozen languages separate fields would make a wall of inputs), as the processes' translations
// window does. Every language looked at stays in the draft and Save sends them all.
function TranslationsDialog({
  milestone,
  defaultLanguage,
  others,
  onClose,
  onSave,
}: {
  milestone: Milestone
  defaultLanguage: ProjectLanguage
  others: ProjectLanguage[]
  onClose: () => void
  onSave: (texts: Texts) => Promise<void>
}) {
  const { t } = useLanguage()
  const [draft, setDraft] = useState<Record<number, string>>(() =>
    Object.fromEntries(milestone.texts.map((x) => [x.languageId, x.name]))
  )
  const [selectedId, setSelectedId] = useState<number>(() => (others.find((l) => !textIn(milestone, l.id)) ?? others[0]).id)
  const selected = others.find((l) => l.id === selectedId) ?? others[0]

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{t("milestones.translationsTitle", { name: textIn(milestone, defaultLanguage.id) })}</DialogTitle>
        </DialogHeader>
        <div className="flex flex-col gap-3">
          <div className="flex flex-col gap-1">
            <Label>{defaultLanguage.name}</Label>
            <Input
              value={draft[defaultLanguage.id] ?? ""}
              onChange={(e) => setDraft({ ...draft, [defaultLanguage.id]: e.target.value })}
            />
          </div>
          <div className="flex flex-col gap-1">
            <Select value={String(selected.id)} onValueChange={(v) => setSelectedId(Number(v))}>
              <SelectTrigger className="w-56" aria-label={t("milestones.translationLanguage")}>
                <SelectValue>{(v: string) => others.find((l) => l.id === Number(v))?.name}</SelectValue>
              </SelectTrigger>
              <SelectContent>
                {others.map((l) => (
                  <SelectItem key={l.id} value={String(l.id)}>
                    {l.name} {draft[l.id]?.trim() ? "✓" : ""}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <Input
              value={draft[selected.id] ?? ""}
              placeholder={t("milestones.missingTranslation")}
              aria-label={selected.name}
              onChange={(e) => setDraft({ ...draft, [selected.id]: e.target.value })}
            />
          </div>
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={onClose}>
            {t("common.cancel")}
          </Button>
          <Button
            disabled={!draft[defaultLanguage.id]?.trim()}
            onClick={() =>
              void onSave(
                Object.entries(draft)
                  .map(([id, name]) => ({ languageId: Number(id), name: name.trim() }))
                  .filter((x) => x.name !== "")
              )
            }
          >
            {t("common.save")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

export { MilestonesSettingsView }
