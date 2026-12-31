import { FormError } from "@/components/ui/form-error"
import { useLanguage } from "@/i18n/use-language"

// Under a field whose text the server did not confirm (useDraft).
function DraftNote({ draft }: { draft: { unconfirmed: boolean; dropped?: string } }) {
  const { t } = useLanguage()
  if (draft.unconfirmed) return <FormError className="text-[12.5px]">{t("common.saveUnconfirmed")}</FormError>
  if (draft.dropped === undefined) return null
  return (
    <FormError className="text-[12.5px] wrap-anywhere whitespace-pre-wrap">
      {t("common.draftDropped", { text: draft.dropped })}
    </FormError>
  )
}

export { DraftNote }
