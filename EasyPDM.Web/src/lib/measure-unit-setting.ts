import { useSyncExternalStore } from "react"

// The unit the 3D view shows its measurements in (Settings -> Appearance). Only how a result is
// written: the model is always read as described in model-viewer.tsx. Kept per browser, like the
// switch of the 3D view itself; without storage it is millimetres.
type MeasureUnit = "mm" | "in"

const KEY = "pdm_measure_unit"
const listeners = new Set<() => void>()

function read(): MeasureUnit {
  try {
    return localStorage.getItem(KEY) === "in" ? "in" : "mm"
  } catch {
    return "mm"
  }
}

let current = read()

function setMeasureUnit(unit: MeasureUnit) {
  try {
    if (unit === "mm") localStorage.removeItem(KEY)
    else localStorage.setItem(KEY, unit)
  } catch {
    // Not stored: the choice holds until the page is reloaded.
  }
  current = unit
  listeners.forEach((l) => l())
}

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

function useMeasureUnit(): MeasureUnit {
  return useSyncExternalStore(subscribe, () => current)
}

// A length given in millimetres, written in the chosen unit. The space does not break.
function formatLength(millimetres: number, unit: MeasureUnit, language: string): string {
  const value = unit === "in" ? millimetres / 25.4 : millimetres
  const digits = unit === "in" ? 3 : value < 1000 ? 2 : 1
  return `${new Intl.NumberFormat(language, { maximumFractionDigits: digits }).format(value)}\u00a0${unit}`
}

export { formatLength, setMeasureUnit, useMeasureUnit }
