import { api, ChangedMeanwhileError } from "@/api/client"
import type { useLanguage } from "@/i18n/use-language"

// What this page saved while it still showed something older, by item and property: `over` are the
// values it may be showing until it has read the item again. A second change made in that time is not
// one over somebody else's.
const own = new Map<string, { value: unknown; over: string[] }>()
// The last save of each item; the next one waits for it, so that it knows what was saved.
const last = new Map<string, Promise<void>>()

const asText = (value: unknown) => JSON.stringify(value ?? null)

// Saves properties of an item and has the page read it again -- also when someone else changed one of
// them first: nothing is saved then, and the page shows the value that is there now.
export async function saveProperties(
  item: { id: string; properties: Record<string, unknown> },
  fields: Record<string, unknown>,
  onChanged: () => void | Promise<void>,
  t: ReturnType<typeof useLanguage>["t"]
): Promise<void> {
  const keys = Object.keys(fields).map((key) => ({ key, id: `${item.id}:${key}` }))
  const mine = new Map<string, { value: unknown; over: string[] }>()

  async function send() {
    const shown = { ...item.properties }
    for (const { key, id } of keys) {
      const before = own.get(id)
      if (before?.over.includes(asText(shown[key]))) shown[key] = before.value
    }
    await api.updateProperties(item.id, fields, shown)
    for (const { key, id } of keys) {
      const before = own.get(id)
      const over = [...(before ? [...before.over, asText(before.value)] : []), asText(item.properties[key])]
      const entry = { value: fields[key], over }
      own.set(id, entry)
      mine.set(id, entry)
    }
  }

  const saving = (last.get(item.id) ?? Promise.resolve()).then(send)
  const done = saving.catch(() => {})
  last.set(item.id, done)
  void done.then(() => last.get(item.id) === done && last.delete(item.id))
  try {
    await saving
  } catch (err) {
    if (!(err instanceof ChangedMeanwhileError)) throw err
    for (const { id } of keys) own.delete(id)
    await onChanged()
    throw new Error(t("part.changedMeanwhile", { who: err.by ?? "—" }))
  }
  await onChanged()
  // The page shows it by now, unless another save came after this one.
  for (const [id, entry] of mine) if (own.get(id) === entry) own.delete(id)
}
