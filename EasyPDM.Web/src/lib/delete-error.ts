import { UsedInApprovedError } from "@/api/client"
import type { useLanguage } from "@/i18n/use-language"

const NAMED = 10

// Why an item could not be deleted, in the language of the app.
export function deleteErrorMessage(err: unknown, fallback: string, t: ReturnType<typeof useLanguage>["t"]): string {
  if (err instanceof UsedInApprovedError) {
    const more = err.assemblies.length - NAMED
    const names = err.assemblies.slice(0, NAMED).join(", ") + (more > 0 ? ` (+${more})` : "")
    return t("item.deleteUsedInApproved", { assemblies: names })
  }
  return err instanceof Error ? err.message : fallback
}
