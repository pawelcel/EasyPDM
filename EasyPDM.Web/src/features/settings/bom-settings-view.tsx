import { useEffect, useState } from "react"

import { api } from "@/api/client"
import type { BomSettings } from "@/api/types"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { SectionLabel } from "@/components/ui/section-label"
import type { TranslationKey } from "@/i18n/translations"
import { useLanguage } from "@/i18n/use-language"

// The label of each optional BOM column, as the BOM table heads it.
const COLUMN_LABELS: Record<string, TranslationKey> = {
  material: "common.material",
  processes: "part.processes",
  norm: "part.norm",
  manufacturer: "common.manufacturer",
  productType: "part.productType",
  productSubtype: "part.productSubtype",
  orderNumber: "item.colOrderNumber1",
  orderNumber2: "item.colOrderNumber2",
  price: "bomSettings.price",
  status: "bomSettings.status",
}

// Settings -> BOM (administrator): which optional columns the BOM shows, in the item panel and in
// both CSV exports (and so in the documentation ZIP). Position, name, revision and quantity are
// always there. Saved on each click.
function BomSettingsView() {
  const { t } = useLanguage()
  const [settings, setSettings] = useState<BomSettings | null>(null)
  const [error, setError] = useState("")

  useEffect(() => {
    api.getBomSettings().then(setSettings).catch((err) => setError(err instanceof Error ? err.message : String(err)))
  }, [])

  if (!settings) return error ? <FormError>{error}</FormError> : <Hint>{t("common.loading")}</Hint>

  async function toggle(key: string, visible: boolean) {
    if (!settings) return
    const hidden = settings.columns.filter((c) => (c.key === key ? !visible : !c.visible)).map((c) => c.key)
    setError("")
    try {
      setSettings(await api.setBomHiddenColumns(hidden))
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    }
  }

  return (
    <div className="mx-auto max-w-2xl">
      <h2 className="mb-4 text-lg font-semibold tracking-tight">{t("bomSettings.title")}</h2>
      <div className="rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("bomSettings.columns")}</SectionLabel>
        <Hint>{t("bomSettings.hint")}</Hint>
        <div className="mt-3 flex flex-col gap-2">
          {settings.columns.map((c) => (
            <label key={c.key} className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={c.visible} onChange={(e) => toggle(c.key, e.target.checked)} />
              {COLUMN_LABELS[c.key] ? t(COLUMN_LABELS[c.key]) : c.key}
            </label>
          ))}
        </div>
        <div className="mt-3">
          <Hint>{t("bomSettings.priceHint")}</Hint>
        </div>
        <FormError>{error}</FormError>
      </div>
    </div>
  )
}

export { BomSettingsView }
