import { useEffect, useState } from "react"

import { api } from "@/api/client"

// The BOM columns switched off under Settings -> BOM. Empty until known (or unreadable), so the
// BOM shows every column rather than hiding one by mistake.
export function useHiddenBomColumns(): Set<string> {
  const [hidden, setHidden] = useState<Set<string>>(new Set())
  useEffect(() => {
    let cancelled = false
    api
      .getBomSettings()
      .then((s) => !cancelled && setHidden(new Set(s.columns.filter((c) => !c.visible).map((c) => c.key))))
      .catch(() => {})
    return () => {
      cancelled = true
    }
  }, [])
  return hidden
}
