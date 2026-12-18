import { createContext, useContext } from "react"

// How many unresolved problems each item has, for the marks in the lists and the tree and for the
// warning before a release. One request for the whole app, read again after every report or
// decision and when the tab comes back into view: the workshop reports, the designer's
// tab has been open since the morning.
export const ProblemCountsContext = createContext<{ counts: Map<string, number>; refetch: () => void }>({
  counts: new Map(),
  refetch: () => {},
})

export function useProblemCounts() {
  return useContext(ProblemCountsContext)
}
