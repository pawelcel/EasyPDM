import { useState } from "react"
import { ChevronLeft, ChevronRight } from "lucide-react"

import { NAV_OPTIONS } from "@/components/nav-options"
import { Button } from "@/components/ui/button"
import { cn } from "@/lib/utils"
import { useLanguage } from "@/i18n/use-language"

function AppSidebar({
  activeId,
  onSelect,
}: {
  activeId: string | null
  onSelect: (id: string) => void
}) {
  const { t } = useLanguage()
  const [expanded, setExpanded] = useState(false)

  return (
    <div
      className={cn(
        "flex shrink-0 flex-col border-r bg-card transition-[width] duration-150 max-md:hidden",
        expanded ? "w-52" : "w-11"
      )}
    >
      <div className="flex justify-end p-1.5">
        <Button
          size="icon-xs"
          variant="ghost"
          aria-label={t(expanded ? "nav.collapse" : "nav.expand")}
          onClick={() => setExpanded((e) => !e)}
        >
          {expanded ? <ChevronLeft className="size-3.5" /> : <ChevronRight className="size-3.5" />}
        </Button>
      </div>

      <div className="flex flex-col gap-0.5 px-1.5">
        {NAV_OPTIONS.map((opt) => (
          <button
            key={opt.id}
            type="button"
            onClick={() => onSelect(opt.id)}
            title={t(opt.labelKey)}
            className={cn(
              "flex items-center gap-2 rounded-md px-2 py-1.5 text-sm text-muted-foreground hover:bg-accent hover:text-foreground",
              activeId === opt.id && "bg-accent text-foreground"
            )}
          >
            <opt.icon className="size-4 shrink-0" />
            {expanded && <span className="truncate">{t(opt.labelKey)}</span>}
          </button>
        ))}
      </div>
    </div>
  )
}

export { AppSidebar }
