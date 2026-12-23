import {
  Building2,
  ClipboardCheck,
  Database,
  Factory,
  FolderKanban,
  Home,
  Layers,
  Settings,
  Wrench,
  type LucideIcon,
} from "lucide-react"

import type { TranslationKey } from "@/i18n/translations"

interface SidebarOption {
  id: string
  labelKey: TranslationKey
  icon: LucideIcon
}

const NAV_OPTIONS: SidebarOption[] = [
  { id: "welcome", labelKey: "nav.welcome", icon: Home },
  { id: "myWork", labelKey: "nav.myWork", icon: ClipboardCheck },
  { id: "projects", labelKey: "nav.projects", icon: FolderKanban },
  { id: "database", labelKey: "nav.database", icon: Database },
  { id: "materials", labelKey: "nav.materials", icon: Layers },
  { id: "processes", labelKey: "nav.processes", icon: Wrench },
  { id: "manufacturers", labelKey: "nav.manufacturers", icon: Factory },
  { id: "clients", labelKey: "nav.clients", icon: Building2 },
  { id: "settings", labelKey: "nav.settings", icon: Settings },
]

export { NAV_OPTIONS }
