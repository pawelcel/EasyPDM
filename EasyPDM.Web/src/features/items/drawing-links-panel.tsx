import { ArrowUpRight, Check, Plus, X } from "lucide-react"
import { useEffect, useState } from "react"

import { api } from "@/api/client"
import { itemDisplayLabel, type DrawingLink, type Item } from "@/api/types"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { SectionLabel } from "@/components/ui/section-label"
import { ItemPicker } from "@/features/items/item-picker"
import { useLanguage } from "@/i18n/use-language"

// What a drawing shows, or the drawings of a part or an assembly (DrawingEndpoints.cs). On a part
// the card is not there at all while it has no drawings of their own.
function DrawingLinksPanel({
  item,
  editable,
  ownerEditable,
  refreshSignal,
  onOpenItem,
  onChanged,
}: {
  item: Item
  // The drawing may be changed: in progress and not held by somebody else.
  editable: boolean
  // Checking works in every status.
  ownerEditable: boolean
  refreshSignal: unknown
  onOpenItem?: (id: string) => void
  onChanged: () => void | Promise<void>
}) {
  const { t } = useLanguage()
  const isDrawing = item.itemType === "drawing"
  const [links, setLinks] = useState<DrawingLink[]>([])
  const [picked, setPicked] = useState<Item | null>(null)
  // Empties the field after an item has been added.
  const [pickerKey, setPickerKey] = useState(0)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    api
      .getDrawingLinks(item.id)
      .then((data) => !cancelled && setLinks(data))
      .catch(() => !cancelled && setLinks([]))
    return () => {
      cancelled = true
    }
  }, [item.id, refreshSignal])

  async function perform(action: () => Promise<void>) {
    setPending(true)
    setError(null)
    try {
      await action()
      setLinks(await api.getDrawingLinks(item.id))
      await onChanged()
    } catch (err) {
      setError(err instanceof Error ? err.message : t("part.saveFieldFailed"))
    } finally {
      setPending(false)
    }
  }

  async function add() {
    if (!picked) return
    await perform(async () => {
      await api.addShownItem(item.id, picked.id)
      setPicked(null)
      setPickerKey((n) => n + 1)
    })
  }

  if (!isDrawing && links.length === 0) return null

  return (
    <div className={PANEL_CARD}>
      <SectionLabel>{t(isDrawing ? "drawing.shows" : "drawing.drawings")}</SectionLabel>
      {links.length === 0 ? (
        <Hint>{t("drawing.showsNothing")}</Hint>
      ) : (
        <ul className="flex flex-col gap-1.5">
          {links.map((link) => (
            <li key={link.id} className="flex flex-wrap items-center gap-2 text-[13px]">
              <span className="min-w-0 flex-1 truncate">
                {itemDisplayLabel(link)}
                {link.documentNumber && <span className="text-muted-foreground"> · {link.documentNumber}</span>}
                {link.revisionLabel && <span className="text-muted-foreground"> · rev. {link.revisionLabel}</span>}
              </span>
              {link.toCheck && (
                <Badge
                  variant="outline"
                  className="border-amber-500/50 text-amber-600 dark:text-amber-400"
                  title={t("drawing.toCheckHint", { checked: link.checkedRevisionLabel, current: link.shownRevisionLabel ?? "?" })}
                >
                  {t("drawing.toCheck")} {link.checkedRevisionLabel} → {link.shownRevisionLabel}
                </Badge>
              )}
              {isDrawing && link.toCheck && link.shownRevision !== null && (
                <Button
                  size="xs"
                  variant="outline"
                  disabled={pending || !ownerEditable}
                  onClick={() => void perform(() => api.checkShownItem(item.id, link.id, link.shownRevision!))}
                >
                  <Check className="size-3" /> {t("drawing.checked")}
                </Button>
              )}
              {onOpenItem && (
                <Button type="button" size="icon-xs" onClick={() => onOpenItem(link.id)} aria-label={t("item.goToItemAria")} title={t("item.goToItemAria")}>
                  <ArrowUpRight />
                </Button>
              )}
              {isDrawing && editable && (
                <Button
                  size="icon-xs"
                  variant="ghost"
                  disabled={pending}
                  aria-label={t("drawing.removeItem", { name: itemDisplayLabel(link) })}
                  title={t("drawing.removeItem", { name: itemDisplayLabel(link) })}
                  onClick={() => void perform(() => api.removeShownItem(item.id, link.id))}
                >
                  <X className="size-3" />
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
      {isDrawing && editable && (
        <div className="mt-2 flex items-center gap-2">
          <div className="min-w-0 flex-1">
            <ItemPicker key={pickerKey} itemTypes={["part", "assembly"]} value={picked} onChange={setPicked} />
          </div>
          <Button size="sm" variant="outline" disabled={!picked || pending} onClick={() => void add()}>
            <Plus className="size-3.5" /> {t("common.add")}
          </Button>
        </div>
      )}
      <FormError>{error}</FormError>
    </div>
  )
}

export { DrawingLinksPanel }
