import { savesInProgress } from "@/api/client"
import { hasKeptDrafts } from "@/hooks/use-draft"

// Fields are saved when they are left, so reloading or closing the page in the middle of typing
// loses what was typed. The browser asks first when the focused field holds something else than it
// did on entering it, or when a save has not been answered yet: clicking the browser's own reload
// button takes the focus from the field, which starts the save the reload would then cut short. And
// when a field holds a text the server did not confirm (useDraft).
//
// Left out: search fields (data-search) and pick lists, whose text is not a value of anything.
const TEXT_TYPES = new Set(["text", "number", "date", "email", "tel", "url", "password"])

type Field = HTMLInputElement | HTMLTextAreaElement

function asField(target: EventTarget | null): Field | null {
  if (target instanceof HTMLTextAreaElement) return target
  if (!(target instanceof HTMLInputElement) || !TEXT_TYPES.has(target.type)) return null
  return target.dataset.search !== undefined || target.getAttribute("role") === "combobox" ? null : target
}

export function warnAboutUnsavedChanges(): () => void {
  let focused: { field: Field; value: string } | null = null

  const onFocusIn = (e: FocusEvent) => {
    const field = asField(e.target)
    focused = field && { field, value: field.value }
  }
  const onFocusOut = () => {
    focused = null
  }
  // Enter saves too, and some fields keep the focus after it. Read after the field handled it.
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.key === "Enter" && !e.isComposing && focused?.field instanceof HTMLInputElement) {
      focused.value = focused.field.value
    }
  }
  const onBeforeUnload = (e: BeforeUnloadEvent) => {
    const typing = focused !== null && focused.field.isConnected && focused.field.value !== focused.value
    if (typing || savesInProgress() > 0 || hasKeptDrafts()) e.preventDefault()
  }

  document.addEventListener("focusin", onFocusIn)
  document.addEventListener("focusout", onFocusOut)
  document.addEventListener("keydown", onKeyDown)
  window.addEventListener("beforeunload", onBeforeUnload)
  return () => {
    document.removeEventListener("focusin", onFocusIn)
    document.removeEventListener("focusout", onFocusOut)
    document.removeEventListener("keydown", onKeyDown)
    window.removeEventListener("beforeunload", onBeforeUnload)
  }
}
