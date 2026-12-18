import { useEffect, useState } from "react"
import { TriangleAlert } from "lucide-react"

import { itemDisplayLabel, type Item } from "@/api/types"
import { Button } from "@/components/ui/button"
import { ReportProblemDialog } from "@/features/items/report-problem-dialog"
import { useProblemCounts } from "@/features/items/use-problem-counts"
import { useLanguage } from "@/i18n/use-language"

// "Report a problem" in the action bar over the list and over the project tree, where it is in
// sight as soon as an item is selected. The reports themselves are in the item's panel
// (ProblemsPanel), which loads them again through the shared counts.
function ReportProblemButton({
  item,
  openNow = false,
  onOpened,
}: {
  item: Item
  openNow?: boolean
  onOpened?: () => void
}) {
  const { t } = useLanguage()
  const { refetch } = useProblemCounts()
  const [open, setOpen] = useState(false)

  useEffect(() => {
    if (!openNow) return
    setOpen(true)
    onOpened?.()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [openNow])

  if (item.itemType !== "part" && item.itemType !== "assembly") return null

  return (
    <>
      <Button size="sm" variant="outline" onClick={() => setOpen(true)}>
        <TriangleAlert className="size-3.5" /> {t("problem.report")}
      </Button>
      <ReportProblemDialog
        itemId={item.id}
        itemLabel={itemDisplayLabel(item)}
        open={open}
        onOpenChange={setOpen}
        onReported={refetch}
      />
    </>
  )
}

export { ReportProblemButton }
