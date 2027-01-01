import { FileClock } from "lucide-react"

import type { Item } from "@/api/types"
import { useLanguage } from "@/i18n/use-language"

// Beside a drawing that shows an item with a newer revision than the drawing was checked against.
function ToCheckMark({ item }: { item: Item }) {
  const { t } = useLanguage()
  if (!item.toCheck) return null
  const label = t("drawing.toCheckMark")
  return (
    <span title={label} className="inline-flex shrink-0">
      <FileClock className="size-3 text-amber-500" role="img" aria-label={label} />
    </span>
  )
}

export { ToCheckMark }
