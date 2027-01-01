import { lazy, Suspense, useEffect, useRef, useState } from "react"
import { Image, Rotate3d } from "lucide-react"

import { api } from "@/api/client"
import { hasLifecycle, type Item } from "@/api/types"
import { Button } from "@/components/ui/button"
import { useLanguage } from "@/i18n/use-language"
import { previewKindOf } from "@/lib/file-preview"
import { useModelViewerEnabled } from "@/lib/model-viewer-setting"

import { PdfPreview } from "@/features/preview/pdf-preview"

// three.js and the viewer load only when someone asks to turn a model, not with the app.
const ModelViewer = lazy(() => import("@/features/preview/model-viewer"))

interface PreviewSource {
  fileName: string
  url: string
  fileSize?: number | null
}

interface PreviewSources {
  pdf: PreviewSource | null
  image: PreviewSource | null
  mesh: PreviewSource | null
}

// Złożenie/Część nie mają własnego pliku (mają go dopiero załączniki) — Plik ma dokładnie
// jeden. Dla załączników bierzemy TE oznaczone jawnie jako rolę "pdf"/"image" (slot PDF i
// zrzut modelu) — nie zgadujemy po rozszerzeniu, żeby było jednoznaczne, który plik zasila
// podgląd. Panel Załączników pilnuje, żeby na rolę przypadał najwyżej jeden załącznik (nowy
// zastępuje stary), więc szukanie pierwszego pasującego wystarczy.
//
// Model 3D pokazujemy jako GOTOWY OBRAZEK (rola "image", PNG zrobiony przez makro CAD przy
// wysyłce), a nie renderując STEP w przeglądarce. Podgląd i tak był nieruchomy — jedno
// renderer.render(), bez obracania — więc pobieranie bryły, teselacja przez OpenCascade w
// WebAssembly i liczenie krawędzi dla każdej bryły były płacone przy KAŻDYM otwarciu
// elementu, u każdego użytkownika, po to, żeby dostać nieruchomy obraz. Sam STEP wgrywa się
// bez zmian (rola "step") — jest do pobrania, po prostu nie służy już do wyświetlania.
//
// Obok zrzutu może leżeć lekka siatka GLB (rola "mesh"), też zrobiona przez dodatek CAD przy
// wysyłce: wtedy zrzut dostaje przycisk "Obracaj w 3D" z rozmiarem pliku, a model ładuje się
// dopiero na to kliknięcie -- nie przy każdym otwarciu elementu.
function usePreviewSources(item: Item, refreshSignal: number): PreviewSources {
  const [attachmentSources, setAttachmentSources] = useState<PreviewSources>({
    pdf: null,
    image: null,
    mesh: null,
  })
  // Do wykrycia PRAWDZIWEJ zmiany elementu (w odróżnieniu od samego odświeżenia
  // refreshSignal na TYM SAMYM elemencie) — zob. reset stanu niżej.
  const prevItemIdRef = useRef(item.id)

  useEffect(() => {
    // Zerujemy od razu przy zmianie elementu — inaczej box pokazywałby przez chwilę
    // podgląd POPRZEDNIEGO elementu, dopóki nowe api.getAttachments() nie wróci. Tylko
    // przy faktycznej zmianie item.id (nie przy zwykłym odświeżeniu po wgraniu/usunięciu
    // załącznika na TYM SAMYM elemencie — tam podgląd ma zostać widoczny do czasu
    // odświeżenia, bez zbędnego mignięcia).
    if (prevItemIdRef.current !== item.id) {
      setAttachmentSources({ pdf: null, image: null, mesh: null })
      prevItemIdRef.current = item.id
    }
    if (!hasLifecycle(item)) return
    let cancelled = false
    api.getAttachments(item.id).then((attachments) => {
      if (cancelled) return
      const pdfAttachment = attachments.find((a) => a.role === "pdf")
      const imageAttachment = attachments.find((a) => a.role === "image")
      const meshAttachment = attachments.find((a) => a.role === "mesh")
      setAttachmentSources({
        pdf: pdfAttachment
          ? { fileName: pdfAttachment.fileName, url: api.attachmentDownloadUrl(pdfAttachment.id, pdfAttachment.version) }
          : null,
        image: imageAttachment
          ? { fileName: imageAttachment.fileName, url: api.attachmentDownloadUrl(imageAttachment.id, imageAttachment.version) }
          : null,
        mesh: meshAttachment
          ? {
              fileName: meshAttachment.fileName,
              url: api.attachmentDownloadUrl(meshAttachment.id, meshAttachment.version),
              fileSize: meshAttachment.fileSize,
            }
          : null,
      })
    }).catch(() => {
      // Bez listy załączników podgląd zostaje przy obrazku z samego elementu (albo pustym polu).
    })
    return () => {
      cancelled = true
    }
    // refreshSignal celowo w zależnościach — rośnie po każdej akcji w AttachmentsPanel
    // (wgranie/usunięcie pliku PDF/STEP), żeby box odświeżył się bez ponownego
    // zaznaczania elementu (zob. historyRefreshSignal w item-detail-panel.tsx).
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [item.id, item.itemType, refreshSignal])

  if (item.itemType === "file" && item.filePath) {
    const kind = previewKindOf(item.fileName)
    const source = kind ? { fileName: item.fileName, url: api.fileDownloadUrl(item.id) } : null
    // Element typu Plik niesie JEDEN plik — podgląd ma więc tylko wtedy, gdy to PDF.
    // Wgrany ręcznie STEP nie ma zrzutu (robi go makro przy wysyłce z CAD-a), a renderowania
    // w przeglądarce już nie ma.
    return { pdf: kind === "pdf" ? source : null, image: null, mesh: null }
  }

  return attachmentSources
}

// Miniaturowy podgląd u góry panelu właściwości — domyślnie model (zrzut z CAD-a), z
// przełącznikiem na rysunek PDF (2D). Dla Części/Złożenia box jest widoczny ZAWSZE (nawet bez
// wgranego pliku) — brak pliku dla wybranego trybu pokazuje podpowiedź "wgraj w Załącznikach"
// zamiast całkiem znikać, żeby użytkownik od razu widział, gdzie i co dodać.
function ItemPreviewBox({ item, refreshSignal = 0 }: { item: Item; refreshSignal?: number }) {
  const { t } = useLanguage()
  const sources = usePreviewSources(item, refreshSignal)
  const { pdf, image } = sources
  // Switched off in Settings -> Appearance on a weak computer: the picture only, no 3D.
  const mesh = useModelViewerEnabled() ? sources.mesh : null
  // A drawing has no model, only its PDF.
  const onlyPdf = item.itemType === "drawing"
  const [picked, setMode] = useState<"2d" | "3d">("3d")
  const mode = onlyPdf ? "2d" : picked
  const [turning, setTurning] = useState(false)

  useEffect(() => {
    setMode("3d")
    setTurning(false)
  }, [item.id])

  const isAttachmentDriven = hasLifecycle(item)
  if (!isAttachmentDriven && !pdf && !image) return null

  const active = mode === "2d" ? pdf : image
  const missingHint = mode === "2d" ? t("preview.missingPdfHint") : t("preview.missingImageHint")
  const meshMb = ((mesh?.fileSize ?? 0) / 1048576).toFixed(1)
  const showViewer = mode === "3d" && turning && mesh !== null

  return (
    <div className="flex w-[32rem] max-w-full shrink-0 flex-col gap-1.5">
      <div className="relative h-[22rem] max-md:h-64 overflow-hidden rounded-xl bg-muted/30 ring-1 ring-foreground/10">
        {showViewer ? (
          <Suspense fallback={null}>
            <ModelViewer url={mesh.url} />
          </Suspense>
        ) : active ? (
          mode === "2d" ? (
            <PdfPreview url={active.url} />
          ) : (
            // object-contain, bo zrzut ma proporcje okna CAD-a, a box jest stały — przycięcie
            // ucięłoby część modelu, a rozciągnięcie zniekształciło go.
            <img src={active.url} alt={active.fileName} className="h-full w-full object-contain" />
          )
        ) : (
          <div className="flex h-full items-center justify-center px-6 text-center text-sm text-muted-foreground">
            {missingHint}
          </div>
        )}
        {mode === "3d" && mesh && (
          <Button
            size="sm"
            variant="secondary"
            className="absolute right-2 bottom-2"
            onClick={() => setTurning((v) => !v)}
          >
            {turning ? <Image /> : <Rotate3d />}
            {turning ? t("preview.backToPicture") : t("preview.rotate", { mb: meshMb })}
          </Button>
        )}
      </div>
      {isAttachmentDriven && !onlyPdf && (
        <div className="flex justify-center gap-1.5">
          <Button size="sm" variant={mode === "2d" ? "secondary" : "outline"} onClick={() => setMode("2d")}>
            2D
          </Button>
          <Button size="sm" variant={mode === "3d" ? "secondary" : "outline"} onClick={() => setMode("3d")}>
            3D
          </Button>
        </div>
      )}
    </div>
  )
}

export { ItemPreviewBox }
