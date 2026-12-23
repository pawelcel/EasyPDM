import { ChevronLeft } from "lucide-react"

import { Button } from "@/components/ui/button"
import { useLanguage } from "@/i18n/use-language"

// From the details back to the list; only where the two are separate screens (see usePhoneDetails).
function PhoneBackButton({ onClick }: { onClick: () => void }) {
  const { t } = useLanguage()
  return (
    <Button size="sm" variant="ghost" className="self-start md:hidden" onClick={onClick}>
      <ChevronLeft className="size-4" />
      {t("common.backToList")}
    </Button>
  )
}

export { PhoneBackButton }
