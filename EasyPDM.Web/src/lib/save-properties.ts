import { api, ChangedMeanwhileError } from "@/api/client"
import type { useLanguage } from "@/i18n/use-language"

// Saves properties of an item and has the page read it again -- also when someone else changed one of
// them first: nothing is saved then, and the page shows the value that is there now.
export async function saveProperties(
  item: { id: string; properties: Record<string, unknown> },
  fields: Record<string, unknown>,
  onChanged: () => void | Promise<void>,
  t: ReturnType<typeof useLanguage>["t"]
): Promise<void> {
  try {
    await api.updateProperties(item.id, fields, item.properties)
  } catch (err) {
    if (!(err instanceof ChangedMeanwhileError)) throw err
    await onChanged()
    throw new Error(t("part.changedMeanwhile", { who: err.by ?? "—" }))
  }
  await onChanged()
}
