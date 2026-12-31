import { useState } from "react"
import { Trash2 } from "lucide-react"

import { api } from "@/api/client"
import { Button } from "@/components/ui/button"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { Table, TableBody, TableCell, TableRow } from "@/components/ui/table"
import { useLanguage } from "@/i18n/use-language"
import { saveProperties } from "@/lib/save-properties"
import { useDraft } from "@/hooks/use-draft"
import { DraftNote } from "@/components/draft-note"

function PropertyEditor({
  itemId,
  properties,
  allProperties = properties,
  locked = false,
  lockedHint,
  onChanged,
}: {
  itemId: string
  properties: Record<string, unknown>
  // With those that have fields of their own and are not listed here.
  allProperties?: Record<string, unknown>
  locked?: boolean
  lockedHint?: string
  onChanged: () => void | Promise<void>
}) {
  const { t } = useLanguage()
  const [newKey, setNewKey] = useState("")
  const [newValue, setNewValue] = useState("")
  const [error, setError] = useState<string | null>(null)
  const entries = Object.entries(properties)

  // Resolves to the error, or null when it was saved.
  async function save(key: string, value: string): Promise<unknown> {
    try {
      setError(null)
      await saveProperties({ id: itemId, properties: allProperties }, { [key]: value }, onChanged, t)
      return null
    } catch (err) {
      setError(err instanceof Error ? err.message : t("part.saveFieldFailed"))
      return err
    }
  }

  async function removeKey(key: string) {
    await api.deleteProperty(itemId, key)
    onChanged()
  }

  async function addProperty() {
    const key = newKey.trim()
    if (!key) return
    if (await save(key, newValue.trim())) return
    setNewKey("")
    setNewValue("")
  }

  return (
    <div>
      {locked && <Hint>{lockedHint ?? t("item.propertiesLockedHint")}</Hint>}

      {entries.length > 0 ? (
        <Table>
          <TableBody>
            {entries.map(([key, value]) => (
              <PropertyRow
                key={key}
                itemId={itemId}
                propKey={key}
                value={String(value)}
                disabled={locked}
                onSave={(v) => save(key, v)}
                onDelete={() => removeKey(key)}
              />
            ))}
          </TableBody>
        </Table>
      ) : (
        <Hint>{t("item.noProperties")}</Hint>
      )}

      <div className="mt-2 flex gap-1.5">
        <Input
          value={newKey}
          onChange={(e) => setNewKey(e.target.value)}
          placeholder={t("item.propKeyPlaceholder")}
          disabled={locked}
          className="h-7 w-28 text-[13px]"
        />
        <Input
          value={newValue}
          onChange={(e) => setNewValue(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Enter") addProperty()
          }}
          placeholder={t("item.propValuePlaceholder")}
          disabled={locked}
          className="h-7 text-[13px]"
        />
        <Button size="sm" variant="secondary" onClick={addProperty} disabled={locked}>
          {t("common.add")}
        </Button>
      </div>
      <FormError>{error}</FormError>
    </div>
  )
}

function PropertyRow({
  itemId,
  propKey,
  value,
  disabled,
  onSave,
  onDelete,
}: {
  itemId: string
  propKey: string
  value: string
  disabled: boolean
  onSave: (value: string) => Promise<unknown>
  onDelete: () => void
}) {
  const { t } = useLanguage()
  const draft = useDraft(value, `prop:${itemId}:${propKey}`)

  return (
    <TableRow>
      <TableCell className="w-[35%] text-muted-foreground">{propKey}</TableCell>
      <TableCell>
        <Input
          value={draft.text}
          aria-invalid={draft.unconfirmed || undefined}
          disabled={disabled}
          onChange={(e) => draft.set(e.target.value)}
          onBlur={() => {
            if (draft.text !== value) void onSave(draft.text).then((err) => err && draft.failed(err))
          }}
          onKeyDown={(e) => {
            if (e.key === "Enter") (e.target as HTMLInputElement).blur()
          }}
          className="h-7 text-[13px]"
        />
        <DraftNote show={draft.unconfirmed} />
      </TableCell>
      <TableCell className="w-8">
        <Button
          size="icon-sm"
          variant="ghost"
          onClick={onDelete}
          disabled={disabled}
          aria-label={t("common.deleteNamed", { name: propKey })}
        >
          <Trash2 className="size-3.5 text-muted-foreground" />
        </Button>
      </TableCell>
    </TableRow>
  )
}

export { PropertyEditor }
