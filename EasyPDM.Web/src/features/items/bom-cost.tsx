import { useEffect, useState } from "react"

import { api } from "@/api/client"
import type { BomCost } from "@/api/types"
import { useLanguage } from "@/i18n/use-language"

function money(amount: number, currency: string, language: string): string {
  try {
    return new Intl.NumberFormat(language, { style: "currency", currency }).format(amount)
  } catch {
    return `${amount.toFixed(2)} ${currency}`
  }
}

// What the assembly costs, under its BOM: a total for each currency and for net and gross, and how
// many components have no price. Nothing at all while none of them has one: a firm that keeps no
// prices here is not told so under every assembly.
function BomCostLine({
  itemId,
  refreshSignal,
  onSelectChild,
}: {
  itemId: string
  refreshSignal: number
  onSelectChild?: (id: string, parentId: string | null | undefined) => void
}) {
  const { t, language } = useLanguage()
  const [cost, setCost] = useState<BomCost | null>(null)

  useEffect(() => {
    let cancelled = false
    api
      .getBomCost(itemId)
      .then((result) => !cancelled && setCost(result))
      .catch(() => !cancelled && setCost(null))
    return () => {
      cancelled = true
    }
  }, [itemId, refreshSignal])

  if (!cost || cost.totals.length === 0) return null

  return (
    <div className="mt-2 flex flex-wrap items-baseline gap-x-3 gap-y-1 text-sm">
      <span>
        {t("bomCost.label")}{" "}
        <span className="font-medium">
          {cost.totals
            .map((total) => {
              const type = total.priceType === "Netto" ? t("part.priceNetto") : total.priceType === "Brutto" ? t("part.priceBrutto") : ""
              return `${money(total.amount, total.currency, language)}${type && ` ${type.length > 3 ? type.toLowerCase() : type}`}`
            })
            .join(" + ")}
        </span>
      </span>
      {cost.missing.length > 0 && (
        <details className="text-[12.5px] text-muted-foreground">
          <summary className="cursor-pointer">{t("bomCost.missing", { count: cost.missing.length })}</summary>
          <ul className="mt-1 flex max-h-32 flex-col gap-0.5 overflow-y-auto">
            {cost.missing.map((m) => (
              <li key={m.id}>
                {onSelectChild ? (
                  <button type="button" className="text-left text-primary hover:underline" onClick={() => onSelectChild(m.id, undefined)}>
                    {m.label}
                  </button>
                ) : (
                  m.label
                )}
              </li>
            ))}
          </ul>
        </details>
      )}
    </div>
  )
}

export { BomCostLine }
