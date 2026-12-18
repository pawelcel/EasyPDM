import { createContext, useContext } from "react"

// How many unresolved problems each item has, for the marks in the lists and the tree and for the
// warning before a release. One request for the whole app, read again after every report or
// decision and when the tab comes back into view: the workshop reports, the designer's
// tab has been open since the morning.
//
// version goes up with every refetch, so an open ProblemsPanel loads its list again when a problem
// is reported from the action bar.
export const ProblemCountsContext = createContext<{
  counts: Map<string, number>
  version: number
  refetch: () => void
}>({
  counts: new Map(),
  version: 0,
  refetch: () => {},
})

export function useProblemCounts() {
  return useContext(ProblemCountsContext)
}
