import { useEffect, useRef, useState } from "react"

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
// How long after a failed request the same question is asked again.
const RETRY_MS = 5000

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
  // The field's text is kept here, not in the combobox: that one rewrites it whenever the value
  // changes, and the first typed character clears the value (see below), so it would be lost.
  const [text, setText] = useState(value ? itemLabel(value) : "")
  const [search, setSearch] = useState("")
  const typedRef = useRef(false)
  const typesKey = itemTypes.join(",")
  const query = `${typesKey}\n${search}`
  // The answer together with the question it belongs to. Until the answer to the CURRENT question
  // is here the list is empty: the previous one, still shown while the user types a number, let a
  // quick click or Enter pick an item that has nothing to do with it.
  const [found, setFound] = useState<{ query: string; items: Item[]; failed?: boolean } | null>(null)
  const [attempt, setAttempt] = useState(0)
  const highlightedRef = useRef(false)
  const [open, setOpen] = useState(false)
  const loading = found?.query !== query
  const failed = !loading && !!found.failed
  const items = (loading ? [] : found.items).filter((i) => i.id !== excludeId)
  const truncated = !loading && found.items.length === PICKER_LIMIT

  useEffect(() => {
    let cancelled = false
    let retry: number | undefined
    // A short wait while typing; nothing to wait for when the window has just opened.
    const timer = window.setTimeout(
      () => {
        api
          .findItems({ search, itemTypes: typesKey.split(",") as ItemType[], limit: PICKER_LIMIT })
          .then((items) => {
            if (!cancelled) setFound({ query, items })
          })
          .catch(() => {
            if (cancelled) return
            // Not "no matching items": nobody knows that while the server does not answer.
            setFound({ query, items: [], failed: true })
            retry = window.setTimeout(() => setAttempt((n) => n + 1), RETRY_MS)
          })
      },
      search ? 200 : 0
    )
    return () => {
      cancelled = true
      window.clearTimeout(timer)
      window.clearTimeout(retry)
    }
  }, [query, search, typesKey, attempt])

  // A value set from outside (a suggestion, or a cleared form) shows in the field; a value
  // cleared by typing leaves the typed text alone.
  const valueLabel = value ? itemLabel(value) : ""
  useEffect(() => {
    if (valueLabel || !typedRef.current) setText(valueLabel)
  }, [valueLabel])

  return (
    <Combobox
      items={items}
      // Already filtered by the server, also by things the label does not show.
      filter={null}
      open={open}
      onOpenChange={setOpen}
      onItemHighlighted={(item) => {
        highlightedRef.current = item !== undefined
      }}
      value={value}
      onValueChange={(v) => onChange(v as Item | null)}
      isItemEqualToValue={(a: Item, b: Item) => a.id === b.id}
      itemToStringLabel={itemLabel}
      inputValue={text}
      onInputValueChange={(next, details) => {
        // Only what the user types is a search; the label put there after a choice is not.
        const typed = details.reason === "input-change"
        typedRef.current = typed
        setText(next)
        setSearch(typed ? next.trim() : "")
        // Typing starts a new choice: the item picked (or suggested) before must not be sent
        // while the field says something else.
        if (typed) onChange(null)
      }}
    >
      <ComboboxInput
        placeholder={t("itemPicker.placeholder")}
        onKeyDown={(e) => {
          // With nothing pointed at, Enter would close the list and wipe the typed number.
          if (e.key !== "Enter" || value || !text || highlightedRef.current) return
          e.preventDefault()
          e.preventBaseUIHandler()
          // The only match is what was meant; among several the user points at one.
          if (items.length !== 1) return
          typedRef.current = false
          setSearch("")
          setOpen(false)
          onChange(items[0])
        }}
      />
      <ComboboxContent>
        <ComboboxEmpty>
          {t(loading ? "itemPicker.searching" : failed ? "itemPicker.failed" : "addNode.noMatchingItems")}
        </ComboboxEmpty>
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
