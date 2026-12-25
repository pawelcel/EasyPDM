import { useState } from "react"
import { KeyRound, Menu } from "lucide-react"

import { NAV_OPTIONS } from "@/components/nav-options"
import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogTitle, DialogTrigger } from "@/components/ui/dialog"
import { LanguageSelect } from "@/i18n/language-select"
import { useLanguage } from "@/i18n/use-language"
import { cn } from "@/lib/utils"

// On a phone this takes the place of the icon rail and of the right side of the header.
function PhoneMenu({
  activeId,
  userLabel,
  onSelect,
  onChangePassword,
  onLogout,
}: {
  activeId: string | null
  userLabel: string
  onSelect: (id: string) => void
  onChangePassword: () => void
  onLogout: () => void
}) {
  const { t } = useLanguage()
  const [open, setOpen] = useState(false)

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger
        render={<Button size="icon" variant="ghost" className="md:hidden" aria-label={t("nav.menu")} />}
      >
        <Menu className="size-5" />
      </DialogTrigger>
      <DialogContent className="top-2 left-2 w-72 translate-x-0 translate-y-0">
        <DialogTitle className="pr-8 text-sm">{userLabel}</DialogTitle>
        <nav className="flex flex-col gap-0.5">
          {NAV_OPTIONS.map((opt) => (
            <button
              key={opt.id}
              type="button"
              onClick={() => {
                setOpen(false)
                onSelect(opt.id)
              }}
              className={cn(
                "flex items-center gap-3 rounded-md px-2 py-2.5 text-left text-sm text-muted-foreground hover:bg-accent hover:text-foreground",
                activeId === opt.id && "bg-accent text-foreground"
              )}
            >
              <opt.icon className="size-4 shrink-0" />
              {t(opt.labelKey)}
            </button>
          ))}
        </nav>
        <div className="flex items-center justify-between gap-2 border-t pt-3">
          <LanguageSelect className="w-28" />
          <Button
            size="icon-sm"
            variant="ghost"
            className="ml-auto"
            aria-label={t("security.changePassword")}
            onClick={() => {
              setOpen(false)
              onChangePassword()
            }}
          >
            <KeyRound className="size-4" />
          </Button>
          <Button size="sm" variant="outline" onClick={onLogout}>
            {t("app.logout")}
          </Button>
        </div>
      </DialogContent>
    </Dialog>
  )
}

export { PhoneMenu }
