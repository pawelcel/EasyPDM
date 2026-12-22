import { useEffect, useState } from "react"

import { api } from "@/api/client"
import { itemDisplayLabel, type Item, type ItemType } from "@/api/types"
import {
  Combobox,
  ComboboxContent,
  ComboboxEmpty,
  ComboboxInput,
  ComboboxItem,
  ComboboxList,
} from "@/components/ui/combobox"
import { useLanguage } from "@/i18n/use-language"

// The list shows this many; typing narrows it down.
const PICKER_LIMIT = 50

// Picks one item out of the whole database. The server does the searching (name, number,
// properties), so the browser never holds the whole database -- it used to, and with 100 000
// items that was tens of megabytes for every opened window.
export function ItemPicker({
  itemTypes,
  excludeId,
  value,
  onChange,
  itemLabel = itemDisplayLabel,
}: {
  itemTypes: ItemType[]
  excludeId?: string | null
  value: Item | null
  onChange: (item: Item | null) => void
  itemLabel?: (item: Item) => string
}) {
  const { t } = useLanguage()
  const [search, setSearch] = useState("")
  const [items, setItems] = useState<Item[]>([])
  const [truncated, setTruncated] = useState(false)
  const [loading, setLoading] = useState(true)
  const typesKey = itemTypes.join(",")

  useEffect(() => {
    let cancelled = false
    setLoading(true)
    // A short wait while typing; nothing to wait for when the window has just opened.
    const timer = window.setTimeout(
      () => {
        api
          .findItems({ search, itemTypes: typesKey.split(",") as ItemType[], limit: PICKER_LIMIT })
          .then((found) => {
            if (cancelled) return
            setItems(found)
            setTruncated(found.length === PICKER_LIMIT)
          })
          .catch(() => {
            if (!cancelled) setItems([])
          })
          .finally(() => {
            if (!cancelled) setLoading(false)
          })
      },
      search ? 200 : 0
    )
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
  }, [search, typesKey])

  return (
    <Combobox
      items={items.filter((i) => i.id !== excludeId)}
      // Already filtered by the server, also by things the label does not show.
      filter={null}
      value={value}
      onValueChange={(v) => onChange(v as Item | null)}
      isItemEqualToValue={(a: Item, b: Item) => a.id === b.id}
      itemToStringLabel={itemLabel}
      onInputValueChange={(text, details) => {
        // Only what the user types is a search; the label put there after a choice is not.
        setSearch(details.reason === "input-change" ? text.trim() : "")
      }}
    >
      <ComboboxInput placeholder={t("itemPicker.placeholder")} />
      <ComboboxContent>
        <ComboboxEmpty>{t(loading ? "itemPicker.searching" : "addNode.noMatchingItems")}</ComboboxEmpty>
        <ComboboxList>
          {(item: Item) => (
            <ComboboxItem key={item.id} value={item}>
              {itemLabel(item)}
            </ComboboxItem>
          )}
        </ComboboxList>
        {truncated && (
          <p className="border-t px-2 py-1.5 text-xs text-muted-foreground">
            {t("itemPicker.truncated", { limit: String(PICKER_LIMIT) })}
          </p>
        )}
      </ComboboxContent>
    </Combobox>
  )
}
