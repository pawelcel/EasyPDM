import { useCallback, useEffect, useState, type ReactNode } from "react"

import { api } from "@/api/client"
import { ProblemCountsContext } from "@/features/items/use-problem-counts"

function ProblemCountsProvider({ children }: { children: ReactNode }) {
  const [counts, setCounts] = useState<Map<string, number>>(new Map())
  const [version, setVersion] = useState(0)

  const refetch = useCallback(() => {
    setVersion((v) => v + 1)
    // On an error the marks stay as they were; everything else works without them.
    api
      .getOpenProblemCounts()
      .then((rows) => setCounts(new Map(rows.map((row) => [row.itemId, row.count]))))
      .catch(() => {})
  }, [])

  useEffect(() => {
    refetch()
    const onVisible = () => document.visibilityState === "visible" && refetch()
    document.addEventListener("visibilitychange", onVisible)
    return () => document.removeEventListener("visibilitychange", onVisible)
  }, [refetch])

  return <ProblemCountsContext.Provider value={{ counts, version, refetch }}>{children}</ProblemCountsContext.Provider>
}

export { ProblemCountsProvider }
