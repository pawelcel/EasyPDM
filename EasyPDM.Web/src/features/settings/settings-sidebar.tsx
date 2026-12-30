import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { cn } from "@/lib/utils"
import type { TranslationKey } from "@/i18n/translations"
import { useLanguage } from "@/i18n/use-language"

// Lista rozwija się dalej w prawo od głównego paska ikon, gdy aktywna jest zakładka
// "Ustawienia" — to miejsce na kolejne sekcje ustawień w przyszłości.
interface SettingsOption {
  id: string
  labelKey: TranslationKey
  adminOnly?: boolean
}

const SETTINGS_OPTIONS: SettingsOption[] = [
  { id: "users", labelKey: "settings.users", adminOnly: true },
  { id: "storage", labelKey: "settings.storage", adminOnly: true },
  { id: "recycleBin", labelKey: "settings.recycleBin", adminOnly: true },
  { id: "logs", labelKey: "settings.logs", adminOnly: true },
  { id: "naming", labelKey: "settings.naming", adminOnly: true },
  { id: "tags", labelKey: "settings.tags", adminOnly: true },
  { id: "bom", labelKey: "settings.bom", adminOnly: true },
  { id: "import", labelKey: "settings.import", adminOnly: true },
  { id: "milestones", labelKey: "settings.milestones", adminOnly: true },
  { id: "company", labelKey: "settings.company", adminOnly: true },
  { id: "notifications", labelKey: "settings.notifications" },
  { id: "appearance", labelKey: "settings.appearance" },
  { id: "language", labelKey: "settings.language" },
  { id: "author", labelKey: "settings.author" },
]

interface SettingsNavProps {
  activeId: string
  isAdmin: boolean
  myLabel: string
  onSelect: (id: string) => void
}

function useSettingsEntries(isAdmin: boolean, myLabel: string) {
  const { t } = useLanguage()
  const options = SETTINGS_OPTIONS.filter((opt) => !opt.adminOnly || isAdmin)
  // "Autor" ma być OSTATNIĄ pozycją na liście — "Moje projekty" (dynamiczna etykieta,
  // spoza SETTINGS_OPTIONS bo to nazwa zalogowanego użytkownika, nie stały klucz
  // tłumaczenia) wstawiamy tuż PRZED nim, zamiast zawsze na końcu.
  const authorIndex = options.findIndex((opt) => opt.id === "author")
  return [
    ...options.slice(0, authorIndex).map((opt) => ({ id: opt.id, label: t(opt.labelKey) })),
    { id: "myProjects", label: myLabel },
    ...options.slice(authorIndex).map((opt) => ({ id: opt.id, label: t(opt.labelKey) })),
  ]
}

// The same sections as one drop-down list: beside the settings a column has no room on a phone.
function SettingsSectionSelect({ activeId, isAdmin, myLabel, onSelect }: SettingsNavProps) {
  const { t } = useLanguage()
  const entries = [...useSettingsEntries(isAdmin, myLabel), { id: "support", label: t("settings.support") }]

  return (
    <Select value={activeId} onValueChange={(v) => v && onSelect(v)}>
      <SelectTrigger className="w-full md:hidden" aria-label={t("nav.settings")}>
        <SelectValue>{(v: string) => entries.find((e) => e.id === v)?.label ?? t("nav.settings")}</SelectValue>
      </SelectTrigger>
      <SelectContent>
        {entries.map((entry) => (
          <SelectItem key={entry.id} value={entry.id}>
            {entry.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )
}

function SettingsSidebar({ activeId, isAdmin, myLabel, onSelect }: SettingsNavProps) {
  const { t } = useLanguage()
  const entries = useSettingsEntries(isAdmin, myLabel)

  return (
    <div className="flex w-44 shrink-0 flex-col gap-0.5 border-r bg-card p-1.5 max-md:hidden">
      <div className="px-2 py-1.5 text-[11.5px] font-medium tracking-wide text-muted-foreground uppercase">
        {t("nav.settings")}
      </div>
      {entries.map((entry) => (
        <button
          key={entry.id}
          type="button"
          onClick={() => onSelect(entry.id)}
          className={cn(
            "truncate rounded-md px-2 py-1.5 text-left text-sm text-muted-foreground hover:bg-accent hover:text-foreground",
            activeId === entry.id && "bg-accent text-foreground"
          )}
        >
          {entry.label}
        </button>
      ))}

      {/* Odstęp mniej więcej wysokości jednej pozycji, żeby "Wesprzyj" wizualnie odróżniało
          się od zwykłych sekcji ustawień powyżej. */}
      <button
        type="button"
        onClick={() => onSelect("support")}
        className={cn(
          "mt-7 truncate rounded-md px-2 py-1.5 text-left text-sm text-muted-foreground hover:bg-accent hover:text-foreground",
          activeId === "support" && "bg-accent text-foreground"
        )}
      >
        {t("settings.support")}
      </button>
    </div>
  )
}

export { SettingsSectionSelect, SettingsSidebar }
