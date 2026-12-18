import { TriangleAlert } from "lucide-react"

import { useProblemCounts } from "@/features/items/use-problem-counts"
import { useLanguage } from "@/i18n/use-language"

// The small mark beside an item with unresolved problems.
function ProblemMark({ itemId }: { itemId: string }) {
  const { t } = useLanguage()
  const count = useProblemCounts().counts.get(itemId) ?? 0
  if (count === 0) return null
  const label = t("problem.markAria", { count })
  return (
    <span title={label} className="inline-flex shrink-0">
      <TriangleAlert className="size-3 text-amber-500" role="img" aria-label={label} />
    </span>
  )
}

export { ProblemMark }
