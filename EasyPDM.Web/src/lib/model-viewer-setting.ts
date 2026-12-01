import { useSyncExternalStore } from "react"

// Whether this browser offers the 3D view of a model (Settings -> Appearance). It is the one
// part of the item panel that needs WebGL and some memory, so on a weak computer it can be
// switched off; the picture of the model stays. Kept per browser, like the theme, because it
// is the machine that is weak, not the account. Storage may be unavailable (private mode):
// then the 3D view is simply on.
const KEY = "pdm_model_viewer"
const listeners = new Set<() => void>()

function read(): boolean {
  try {
    return localStorage.getItem(KEY) !== "off"
  } catch {
    return true
  }
}

function setModelViewerEnabled(enabled: boolean) {
  try {
    if (enabled) localStorage.removeItem(KEY)
    else localStorage.setItem(KEY, "off")
  } catch {
    // Not stored: the choice holds until the page is reloaded.
  }
  current = enabled
  listeners.forEach((l) => l())
}

let current = read()

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

function useModelViewerEnabled(): boolean {
  return useSyncExternalStore(subscribe, () => current)
}

export { setModelViewerEnabled, useModelViewerEnabled }
