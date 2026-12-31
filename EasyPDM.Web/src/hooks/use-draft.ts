import { useEffect, useRef, useState } from "react"

import { isOutage } from "@/api/client"

// What was typed into fields whose save the server did not confirm. Outside the components, so that
// it is still there after another item was opened in the meantime.
const kept = new Map<string, { text: string; saved: string }>()
let owner: string | number | null = null

export const hasKeptDrafts = () => kept.size > 0
export const forgetDrafts = () => kept.clear()

// Called with whoever is logged in: after a session ran out it may be somebody else, who must not
// save the texts of the one before as their own.
export function keepDraftsOf(userId: string | number) {
  if (owner !== userId) forgetDrafts()
  owner = userId
}

// The server trims texts and may write a number differently.
const same = (a: string, b: string) =>
  a.trim() === b.trim() || (a.trim() !== "" && b.trim() !== "" && Number(a) === Number(b))

// The text kept for a field, or `dropped` when it can no longer stand there: the field has got another
// value since, or is locked.
function lookUp(saved: string | undefined, key: string | undefined, locked: boolean): { text?: string; dropped?: string } {
  const entry = key === undefined ? undefined : kept.get(key)
  if (!entry || saved === undefined || same(entry.text, saved)) return {}
  return entry.saved === saved && !locked ? { text: entry.text } : { dropped: entry.text }
}

/**
 * The text of a field that is saved when it is left. It follows `saved`, the value from the server
 * (undefined while that is loading). A save the server refused puts the saved value back; one that
 * got no answer keeps the text, because it may or may not have been saved: the page then reads the
 * value again (useReconnected), and if it is the typed one, all is well.
 *
 * `key` names the field in the whole app, e.g. "name:<item id>"; without it nothing is kept.
 * `locked`: the field cannot be edited now, so a kept text could neither be saved nor removed.
 */
export function useDraft(saved: string | undefined, key?: string, locked = false) {
  const [first] = useState(() => lookUp(saved, key, locked))
  const [text, setText] = useState(first.text ?? saved ?? "")
  const [unconfirmed, setUnconfirmed] = useState(first.text !== undefined)
  // For DraftNote: a text that had to give way is named, not lost without a word.
  const [dropped, setDropped] = useState(first.dropped)
  const shown = useRef({ saved, key, locked })

  useEffect(() => {
    const before = shown.current
    const found = lookUp(saved, key, locked)
    // Opened again, or read again, and the server has another value by now -- the typed one, or a
    // colleague's.
    if (saved !== undefined && key !== undefined && found.text === undefined) kept.delete(key)
    if (before.saved === saved && before.key === key && before.locked === locked) return
    shown.current = { saved, key, locked }
    if (saved === undefined) return
    // Locked in the middle of typing: the field is not left any more, so nothing would save it.
    const typing = locked && !before.locked && before.key === key && before.saved === saved && !same(text, saved)
    setText(found.text ?? saved)
    setUnconfirmed(found.text !== undefined)
    setDropped(found.dropped ?? (typing ? text : undefined))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [saved, key, locked])

  function set(next: string) {
    if (next === saved && key !== undefined) kept.delete(key)
    setText(next)
  }

  // Refused by the server, but left in the field to be corrected.
  function release() {
    if (key !== undefined) kept.delete(key)
    setUnconfirmed(false)
    setDropped(undefined)
  }

  function reset() {
    release()
    setText(saved ?? "")
  }

  // Stays in the field as not saved.
  function keep(typed = text) {
    if (typed === saved) return
    if (key !== undefined) kept.set(key, { text: typed, saved: saved ?? "" })
    setUnconfirmed(true)
    setDropped(undefined)
  }

  // After a failed save; true when the text was kept.
  function failed(err: unknown, typed = text): boolean {
    if (isOutage(err)) keep(typed)
    else reset()
    return isOutage(err)
  }

  return { text, set, reset, release, keep, failed, dropped, unconfirmed: unconfirmed && text !== saved }
}
