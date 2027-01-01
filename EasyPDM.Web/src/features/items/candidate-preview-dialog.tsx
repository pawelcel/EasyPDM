import { lazy, Suspense, useState } from "react"
import { Image, Rotate3d } from "lucide-react"

import { api } from "@/api/client"
import type { Candidate } from "@/api/types"
import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { useLanguage } from "@/i18n/use-language"
import { useModelViewerEnabled } from "@/lib/model-viewer-setting"

// Loaded only when a model is opened, as in item-preview-box.tsx.
const ModelViewer = lazy(() => import("@/features/preview/model-viewer"))

// What a candidate can be looked at by: its 3D model (unless switched off in Settings ->
// Appearance), else the picture the add-in sent. Both null when it has neither.
function useCandidateViews() {
  const viewerEnabled = useModelViewerEnabled()
  return (candidate: Candidate) => ({
    mesh: (viewerEnabled && candidate.files.find((f) => f.role === "mesh")) || null,
    image: candidate.files.find((f) => f.role === "image") ?? null,
  })
}

// Opened by a click of its own, so the model starts at once rather than behind a second button.
function CandidatePreviewDialog({ candidate, onClose }: { candidate: Candidate; onClose: () => void }) {
  const { t } = useLanguage()
  const { mesh, image } = useCandidateViews()(candidate)
  const [picture, setPicture] = useState(false)
  const showPicture = image !== null && (picture || mesh === null)

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-4xl">
        <DialogHeader>
          <DialogTitle>{t("candidates.previewTitle", { name: candidate.createdBy ?? "—" })}</DialogTitle>
        </DialogHeader>
        <div className="relative h-[65vh] overflow-hidden max-md:h-80 rounded-xl bg-muted/30 ring-1 ring-foreground/10">
          {showPicture ? (
            <img src={api.candidateFileUrl(image.id)} alt={image.fileName} className="h-full w-full object-contain" />
          ) : (
            mesh && (
              <Suspense fallback={null}>
                <ModelViewer url={api.candidateFileUrl(mesh.id)} />
              </Suspense>
            )
          )}
          {mesh && image && (
            <Button size="sm" variant="secondary" className="absolute right-2 bottom-2" onClick={() => setPicture((v) => !v)}>
              {picture ? <Rotate3d /> : <Image />}
              {picture ? t("preview.rotate", { mb: ((mesh.fileSize ?? 0) / 1048576).toFixed(1) }) : t("preview.backToPicture")}
            </Button>
          )}
        </div>
      </DialogContent>
    </Dialog>
  )
}

export { CandidatePreviewDialog, useCandidateViews }
