import { Box, Image } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Hint } from "@/components/ui/hint"
import { SectionLabel } from "@/components/ui/section-label"
import { useLanguage } from "@/i18n/use-language"
import { setMeasureUnit, useMeasureUnit } from "@/lib/measure-unit-setting"
import { setModelViewerEnabled, useModelViewerEnabled } from "@/lib/model-viewer-setting"
import { ThemeToggle } from "@/theme/theme-toggle"

function AppearanceSettingsView() {
  const { t } = useLanguage()
  const viewerEnabled = useModelViewerEnabled()
  const unit = useMeasureUnit()

  return (
    <div className="mx-auto max-w-2xl">
      <h2 className="mb-4 text-lg font-semibold tracking-tight">{t("appearance.title")}</h2>

      <div className="rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("appearance.title")}</SectionLabel>
        <Hint>{t("appearance.description")}</Hint>
        <div className="mt-2">
          <ThemeToggle />
        </div>
      </div>

      <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("appearance.modelViewer")}</SectionLabel>
        <Hint>{t("appearance.modelViewerDescription")}</Hint>
        <div className="mt-2 flex gap-1.5">
          <Button size="sm" variant={viewerEnabled ? "default" : "outline"} onClick={() => setModelViewerEnabled(true)}>
            <Box className="size-3.5" /> {t("appearance.modelViewerOn")}
          </Button>
          <Button size="sm" variant={viewerEnabled ? "outline" : "default"} onClick={() => setModelViewerEnabled(false)}>
            <Image className="size-3.5" /> {t("appearance.modelViewerOff")}
          </Button>
        </div>
      </div>

      <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("appearance.measureUnit")}</SectionLabel>
        <Hint>{t("appearance.measureUnitDescription")}</Hint>
        <div className="mt-2 flex gap-1.5">
          <Button size="sm" variant={unit === "mm" ? "default" : "outline"} onClick={() => setMeasureUnit("mm")}>
            {t("appearance.measureUnitMm")}
          </Button>
          <Button size="sm" variant={unit === "in" ? "default" : "outline"} onClick={() => setMeasureUnit("in")}>
            {t("appearance.measureUnitIn")}
          </Button>
        </div>
      </div>
    </div>
  )
}

export { AppearanceSettingsView }
