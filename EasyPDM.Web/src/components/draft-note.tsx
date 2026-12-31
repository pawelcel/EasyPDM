import { FormError } from "@/components/ui/form-error"
import { useLanguage } from "@/i18n/use-language"

// Under a field whose text the server did not confirm (useDraft).
function DraftNote({ show }: { show: boolean }) {
  const { t } = useLanguage()
  return show ? <FormError className="text-[12.5px]">{t("common.saveUnconfirmed")}</FormError> : null
}

export { DraftNote }
