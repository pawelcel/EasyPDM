import { useEffect, useRef, useState } from "react"

import { isOutage } from "@/api/client"

// What was typed into fields whose save the server did not confirm. Outside the components, so that
// it is still there after another item was opened in the meantime.
const kept = new Map<string, { text: string; saved: string }>()

export const hasKeptDrafts = () => kept.size > 0
export const forgetDrafts = () => kept.clear()

/**
 * The text of a field that is saved when it is left. It follows `saved`, the value from the server
 * (undefined while that is loading). A save the server refused puts the saved value back; one that
 * got no answer keeps the text, because it may or may not have been saved: the page then reads the
 * value again (useReconnected), and if it is the typed one, all is well.
 *
 * `key` names the field in the whole app, e.g. "name:<item id>"; without it nothing is kept.
 */
export function useDraft(saved: string | undefined, key?: string) {
  const keptText = () => {
    const entry = key === undefined ? undefined : kept.get(key)
    return entry && entry.saved === saved && entry.text !== saved ? entry.text : undefined
  }
  const [text, setText] = useState(() => keptText() ?? saved ?? "")
  const [unconfirmed, setUnconfirmed] = useState(() => keptText() !== undefined)
  const shown = useRef({ saved, key })

  useEffect(() => {
    if (shown.current.saved === saved && shown.current.key === key) {
      // Opened again, and the server has another value by now -- the typed one, or a colleague's.
      if (saved !== undefined && key !== undefined && keptText() === undefined) kept.delete(key)
      return
    }
    shown.current = { saved, key }
    if (saved === undefined) return
    const text = keptText()
    if (text === undefined && key !== undefined) kept.delete(key)
    setText(text ?? saved)
    setUnconfirmed(text !== undefined)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [saved, key])

  function set(next: string) {
    if (next === saved && key !== undefined) kept.delete(key)
    setText(next)
  }

  function reset() {
    if (key !== undefined) kept.delete(key)
    setText(saved ?? "")
    setUnconfirmed(false)
  }

  // Stays in the field as not saved.
  function keep(typed = text) {
    if (typed === saved) return
    if (key !== undefined) kept.set(key, { text: typed, saved: saved ?? "" })
    setUnconfirmed(true)
  }

  // After a failed save; true when the text was kept.
  function failed(err: unknown, typed = text): boolean {
    if (isOutage(err)) keep(typed)
    else reset()
    return isOutage(err)
  }

  return { text, set, reset, keep, failed, unconfirmed: unconfirmed && text !== saved }
}
