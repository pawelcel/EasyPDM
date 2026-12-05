import { useEffect, useState } from "react"

import { api } from "@/api/client"

// How many days a deleted item waits in the recycle bin (Settings -> Recycle bin), for the text of
// the delete confirmation: 0 = the bin is off and deleting removes for good; null until known (or
// when it cannot be read -- only administrators may), which the dialogs treat as "for good", the
// warning that is never wrong.
export function useRecycleBinDays(enabled: boolean): number | null {
  const [days, setDays] = useState<number | null>(null)
  useEffect(() => {
    if (!enabled) return
    let cancelled = false
    api
      .getRecycleBin()
      .then((bin) => !cancelled && setDays(bin.days))
      .catch(() => !cancelled && setDays(null))
    return () => {
      cancelled = true
    }
  }, [enabled])
  return days
}
