import { useEffect, useState } from "react"
import { ArrowUpRight } from "lucide-react"

import { api } from "@/api/client"
import type { MyCandidates } from "@/api/types"
import { Button } from "@/components/ui/button"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { useLanguage } from "@/i18n/use-language"

// Items with candidates waiting for my decision, as the lead of their project. Not shown while there
// are none. They are decided on the item itself, where its files are.
function MyCandidatesCard({ onOpenItem }: { onOpenItem: (itemId: string) => void }) {
  const { t, language } = useLanguage()
  const [rows, setRows] = useState<MyCandidates[]>([])

  useEffect(() => {
    let cancelled = false
    api
      .getMyCandidates()
      .then((data) => !cancelled && setRows(data))
      .catch(() => !cancelled && setRows([]))
    return () => {
      cancelled = true
    }
  }, [])

  if (rows.length === 0) return null

  return (
    <div className={PANEL_CARD}>
      <div className="text-xl font-semibold tracking-tight">{t("candidates.myWorkTitle", { count: rows.length })}</div>
      <ul className="mt-2 flex flex-col gap-2">
        {rows.map((row) => (
          <li key={row.itemId} className="flex items-start gap-2 rounded-lg bg-muted/30 p-2 ring-1 ring-foreground/10">
            <div className="min-w-0 flex-1">
              <div className="text-sm font-medium break-words">{row.itemLabel}</div>
              <p className="text-[12px] text-muted-foreground">
                {[row.projectName, t("candidates.title", { count: row.count }), new Date(row.lastAt).toLocaleDateString(language)]
                  .filter(Boolean)
                  .join(" · ")}
              </p>
            </div>
            <Button
              type="button"
              size="icon-xs"
              onClick={() => onOpenItem(row.itemId)}
              aria-label={t("item.goToItemAria")}
              title={t("item.goToItemAria")}
            >
              <ArrowUpRight />
            </Button>
          </li>
        ))}
      </ul>
    </div>
  )
}

export { MyCandidatesCard }
