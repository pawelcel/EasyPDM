import { Fragment, useEffect, useState } from "react"

import { api } from "@/api/client"
import { useLanguage } from "@/i18n/use-language"

// Under an order number: the items that already have it from the same manufacturer. Only says so --
// the same bearing under two numbers may be on purpose.
function SameOrderNumber({
  number,
  manufacturer,
  itemId,
  onOpenItem,
}: {
  number: string
  manufacturer: string
  itemId?: string
  onOpenItem?: (id: string) => void
}) {
  const { t } = useLanguage()
  const [found, setFound] = useState<{ id: string; label: string }[]>([])

  useEffect(() => {
    let cancelled = false
    if (!number.trim()) {
      setFound([])
      return
    }
    api
      .getSameOrderNumber(number, manufacturer, itemId)
      .then((result) => !cancelled && setFound(result))
      .catch(() => !cancelled && setFound([]))
    return () => {
      cancelled = true
    }
  }, [number, manufacturer, itemId])

  if (found.length === 0) return null

  return (
    <div className="-mt-1 text-[12.5px] text-muted-foreground">
      {t("part.sameOrderNumber")}{" "}
      {found.map((item, i) => (
        <Fragment key={item.id}>
          {i > 0 && ", "}
          {onOpenItem ? (
            <button type="button" className="text-primary hover:underline" onClick={() => onOpenItem(item.id)}>
              {item.label}
            </button>
          ) : (
            item.label
          )}
        </Fragment>
      ))}
    </div>
  )
}

export { SameOrderNumber }
