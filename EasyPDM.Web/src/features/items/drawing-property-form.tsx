import { useState } from "react"

import type { Item } from "@/api/types"
import { FormError } from "@/components/ui/form-error"
import { PropField } from "@/features/items/property-fields"
import { useLanguage } from "@/i18n/use-language"
import { saveProperties } from "@/lib/save-properties"

// The fields of a drawing that is an item of its own: the firm's number of the document, beside the one
// EasyPDM gives, and notes.
function DrawingPropertyForm({ item, disabled, onChanged }: { item: Item; disabled: boolean; onChanged: () => void | Promise<void> }) {
  const { t } = useLanguage()
  const [error, setError] = useState<string | null>(null)
  const text = (key: string) => {
    const stored = item.properties[key]
    return stored === undefined || stored === null ? "" : String(stored)
  }
  const save = (key: string, value: string) => saveProperties(item, { [key]: value }, onChanged, t)

  return (
    <div className="flex flex-col gap-2">
      <PropField itemId={item.id} label={t("drawing.documentNumber")} propKey="documentNumber" value={text("documentNumber")} onSave={save} disabled={disabled} onError={setError} />
      <PropField itemId={item.id} label={t("part.notes")} propKey="notes" value={text("notes")} onSave={save} disabled={disabled} onError={setError} />
      <FormError>{error}</FormError>
    </div>
  )
}

export { DrawingPropertyForm }
