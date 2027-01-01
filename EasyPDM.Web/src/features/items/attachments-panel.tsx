import { useEffect, useRef, useState } from "react"
import { Eye, Trash2, Upload } from "lucide-react"

import { api } from "@/api/client"
import type { Attachment } from "@/api/types"
import { Button } from "@/components/ui/button"
import { Hint } from "@/components/ui/hint"
import { FileVersionsList } from "@/features/items/file-versions-list"
import { PreviewDialog } from "@/features/preview/preview-dialog"
import { useLanguage } from "@/i18n/use-language"
import { formatSize, formatUploadedAt } from "@/lib/file-meta"
import { previewKindOf } from "@/lib/file-preview"
import { useReconnected } from "@/hooks/use-reconnected"

// "date · size · who" -- the who was only in the item's History before, so a CAD file showed
// when it arrived but not who sent it.
function uploadMeta(attachment: Attachment, language: string): string {
  return [formatUploadedAt(attachment.uploadedAt, language), formatSize(attachment.fileSize), attachment.uploadedBy ?? ""]
    .filter(Boolean)
    .join(" · ")
}

// The CAD files of all revisions stand in one list. Their names usually say which is which; without
// the revision in the name (Settings -> Numbering) this does.
function cadRevision(attachment: Attachment, short: string): string {
  const label = attachment.revisionLabel
  return label && !attachment.fileName.includes(`.${label}.`) ? `${short} ${label} · ` : ""
}

// Miejsce "PDF"/"STEP" — jeden załącznik na rolę, widoczny osobno OD załączników
// ogólnych, żeby było od razu jasne, KTÓRY plik zasila stały podgląd 2D/3D w nagłówku
// panelu (ItemPreviewBox), zamiast szukać go wśród zwykłych załączników.
function RoleSlot({
  role,
  attachment,
  onUpload,
  onDelete,
  onPreview,
  disabled,
}: {
  role: "pdf" | "step"
  attachment: Attachment | undefined
  onUpload: (file: File) => void
  onDelete: () => void
  onPreview: () => void
  disabled: boolean
}) {
  const { t, language } = useLanguage()
  const inputRef = useRef<HTMLInputElement>(null)
  // "3D" zamiast "STEP" — slot przyjmuje STEP/IGES/STL, nie tylko dosłownie format STEP.
  // Krótka etykieta na przycisku, pełna lista formatów obok w nagłówku (za mało miejsca
  // na przycisku, żeby zmieściła się cała).
  const label = role === "pdf" ? "PDF" : "3D"
  const headerLabel = role === "pdf" ? "PDF" : "3D (STEP/IGES/STL)"

  return (
    <div className="min-w-0 flex-1 rounded-lg bg-muted/30 p-2 ring-1 ring-foreground/10">
      <div className="mb-1 flex flex-wrap items-center justify-between gap-x-2 gap-y-1">
        <span className="text-[12.5px] font-medium text-muted-foreground uppercase">{headerLabel}</span>
        <input
          ref={inputRef}
          type="file"
          accept={role === "pdf" ? ".pdf" : ".step,.stp,.iges,.igs,.stl"}
          className="hidden"
          onChange={(e) => {
            const file = e.target.files?.[0]
            e.target.value = ""
            if (file) onUpload(file)
          }}
          disabled={disabled}
        />
        <Button
          size="sm"
          variant="outline"
          disabled={disabled}
          onClick={() => inputRef.current?.click()}
        >
          <Upload className="size-3.5" /> {label}
        </Button>
      </div>

      {attachment ? (
        <div className="flex items-center justify-between max-md:flex-wrap gap-1 text-[13px]">
          <a
            className="truncate text-primary hover:underline"
            href={api.attachmentDownloadUrl(attachment.id)}
            download
          >
            {attachment.fileName}
          </a>
          <div className="flex shrink-0 items-center gap-1 max-md:shrink">
            {/* Data i rozmiar jak przy plikach CAD: nowy STEP/PDF zastępuje poprzedni pod
                tą samą nazwą, więc bez daty nie widać, czy wysyłka go faktycznie nadpisała. */}
            <span className="text-muted-foreground">
              {uploadMeta(attachment, language)}
            </span>
            <Button size="icon-xs" variant="ghost" onClick={onPreview} aria-label={t("common.preview")}>
              <Eye className="size-3 text-muted-foreground" />
            </Button>
            <Button
              size="icon-xs"
              variant="ghost"
              onClick={onDelete}
              disabled={disabled}
              aria-label={t("common.deleteNamed", { name: attachment.fileName })}
            >
              <Trash2 className="size-3 text-muted-foreground" />
            </Button>
          </div>
        </div>
      ) : (
        <Hint>{t("item.noFile")}</Hint>
      )}
    </div>
  )
}

// Załączniki (pliki "z zewnątrz", np. CAD) — osobny mechanizm od struktury drzewa:
// zarządzany wyłącznie tutaj, nie da się ich dodać/usunąć przez lewą stronę.
function AttachmentsPanel({
  itemId,
  locked = false,
  lockedHint,
  ofDrawing = false,
  onChanged,
}: {
  itemId: string
  locked?: boolean
  // A drawing that is an item of its own has no model: only the drawing file and its PDF.
  ofDrawing?: boolean
  lockedHint?: string
  onChanged?: () => void | Promise<void>
}) {
  const { t, language } = useLanguage()
  const [attachments, setAttachments] = useState<Attachment[]>([])
  const [uploading, setUploading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [previewing, setPreviewing] = useState<Attachment | null>(null)
  const genericInputRef = useRef<HTMLInputElement>(null)
  const cadInputRef = useRef<HTMLInputElement>(null)
  const drawingInputRef = useRef<HTMLInputElement>(null)

  async function refetch() {
    setAttachments(await api.getAttachments(itemId))
  }
  useReconnected(refetch)

  // "cancelled" -- bez tego szybkie przełączanie między elementami mogłoby na chwilę
  // pokazać listę załączników STARSZEGO elementu, gdyby jego odpowiedź wróciła później
  // niż dla elementu, na który użytkownik już przeszedł.
  useEffect(() => {
    let cancelled = false
    api
      .getAttachments(itemId)
      .then((data) => {
        if (!cancelled) setAttachments(data)
      })
      .catch(() => {
        if (!cancelled) setAttachments([])
      })
    return () => {
      cancelled = true
    }
  }, [itemId])

  async function uploadFile(file: File, role: "pdf" | "step" | "cad" | "drawing" | null) {
    setError(null)
    setUploading(true)
    try {
      const formData = new FormData()
      formData.append("file", file)
      if (role) formData.append("role", role)
      await api.uploadAttachment(itemId, formData)
      await refetch()
      await onChanged?.()
    } catch (err) {
      setError(err instanceof Error ? err.message : t("item.uploadAttachmentFailed"))
    } finally {
      setUploading(false)
    }
  }

  function handleGenericFileSelected(e: React.ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0]
    e.target.value = ""
    if (file) uploadFile(file, null)
  }

  // W odróżnieniu od PDF/3D (jeden załącznik na rolę, nowy zastępuje poprzedni) -- "cad"
  // się KUMULUJE: makro wysyła każdą rewizję pod unikalną nazwą, więc kolejne wysyłki nie
  // powinny kasować poprzednich (to zachowana historia rewizji, widoczna jako lista).
  function handleCadFileSelected(e: React.ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0]
    e.target.value = ""
    if (file) uploadFile(file, "cad")
  }

  // Sama logika co "cad" wyżej -- "drawing" (rysunek SolidWorks .SLDDRW wgrany przez makro
  // OBOK własnego pliku CAD Części/Złożenia) też się KUMULUJE, jeden na rewizję.
  function handleDrawingFileSelected(e: React.ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0]
    e.target.value = ""
    if (file) uploadFile(file, "drawing")
  }

  // Na rolę przypada najwyżej jeden załącznik — nowy zastępuje poprzedni. Zastępowanie
  // (usunięcie starego, także fizycznego pliku) robi backend (patrz
  // ReplaceExistingRoleAttachmentAsync w AttachmentEndpoints.cs), więc działa identycznie
  // niezależnie od tego, czy plik przychodzi stąd, czy z makra FreeCAD/SolidWorks.
  async function handleRoleUpload(role: "pdf" | "step", file: File) {
    await uploadFile(file, role)
  }

  async function handleDelete(attachment: Attachment) {
    setError(null)
    try {
      await api.deleteAttachment(attachment.id)
      await refetch()
      await onChanged?.()
    } catch (err) {
      setError(err instanceof Error ? err.message : t("item.deleteAttachmentFailed"))
    }
  }

  const pdfAttachment = attachments.find((a) => a.role === "pdf")
  const stepAttachment = attachments.find((a) => a.role === "step")
  // Najnowszy na górze -- serwer zwraca załączniki rosnąco po dacie wysłania (ORDER BY
  // uploaded_at w AttachmentEndpoints.cs), więc dla "cad"/"drawing" (jedyne role z WIELOMA
  // załącznikami naraz, po jednym na rewizję) trzeba odwrócić kolejność.
  const byNewestFirst = (a: Attachment, b: Attachment) =>
    (b.uploadedAt ?? "").localeCompare(a.uploadedAt ?? "")
  const cadAttachments = attachments.filter((a) => a.role === "cad").sort(byNewestFirst)
  const drawingAttachments = attachments.filter((a) => a.role === "drawing").sort(byNewestFirst)
  const genericAttachments = attachments.filter((a) => !a.role)
  // FreeCAD nigdy nie wgra osobnego załącznika "drawing" -- trzyma rysunek TechDraw
  // WEWNĄTRZ tego samego pliku .FCStd co model (w odróżnieniu od SolidWorks, gdzie .SLDDRW
  // to osobny plik). Pusta sekcja rysunków przy pliku .FCStd jest więc oczekiwana, nie
  // brakiem czegoś -- stąd inny komunikat niż zwykłe "brak plików".
  const hasFreeCadCad = cadAttachments.some((a) => a.fileName.toLowerCase().endsWith(".fcstd"))

  return (
    <div>
      {locked && <Hint>{lockedHint ?? t("item.attachmentsLockedHint")}</Hint>}
      {error && <p className="text-[12.5px] text-destructive">{error}</p>}

      {/* CAD i Rysunki obok siebie (nie jeden pod drugim) -- oba to załączniki tego samego
          "kompletu" dokumentacji Części/Złożenia (model + jego rysunek techniczny), więc
          mają sens porównywane w jednym rzędzie, tak samo jak PDF/3D niżej. */}
      <div className="mb-3 flex gap-2 max-md:flex-col">
        {!ofDrawing && (
        <div className="min-w-0 flex-1 rounded-lg bg-muted/30 p-2 ring-1 ring-foreground/10">
          <div className="mb-1 flex flex-wrap items-center justify-between gap-x-2 gap-y-1">
            <span className="text-[12.5px] font-medium text-muted-foreground uppercase">
              {t("item.cadAttachments")}
            </span>
            <input
              ref={cadInputRef}
              type="file"
              className="hidden"
              onChange={handleCadFileSelected}
              disabled={locked || uploading}
            />
            <Button
              size="sm"
              variant="outline"
              disabled={locked || uploading}
              onClick={() => cadInputRef.current?.click()}
            >
              <Upload className="size-3.5" /> {t("common.add")}
            </Button>
          </div>

          {cadAttachments.length > 0 ? (
            <ul className="flex flex-col gap-1">
              {cadAttachments.map((attachment, index) => (
                <li
                  key={attachment.id}
                  // Odstęp przed pierwszą STARSZĄ rewizją (index 1) -- oddziela aktualny
                  // plik (na górze, po sortowaniu byNewestFirst) od historii poniżej,
                  // zamiast jednolitej listy bez wizualnego rozróżnienia "aktualny"/"stare".
                  className={`flex items-center justify-between max-md:flex-wrap gap-2 text-[13px] ${index === 1 ? "mt-2" : ""}`}
                >
                  <a
                    className="truncate text-primary hover:underline"
                    href={api.attachmentDownloadUrl(attachment.id)}
                    download
                  >
                    {attachment.fileName}
                  </a>
                  <div className="flex shrink-0 items-center gap-1 max-md:shrink">
                    <span className="text-muted-foreground">
                      {cadRevision(attachment, t("item.revisionShort"))}
                      {uploadMeta(attachment, language)}
                    </span>
                    {previewKindOf(attachment.fileName) && (
                      <Button
                        size="icon-xs"
                        variant="ghost"
                        onClick={() => setPreviewing(attachment)}
                        aria-label={t("common.preview")}
                      >
                        <Eye className="size-3 text-muted-foreground" />
                      </Button>
                    )}
                    <Button
                      size="icon-xs"
                      variant="ghost"
                      onClick={() => handleDelete(attachment)}
                      disabled={locked}
                      aria-label={t("common.deleteNamed", { name: attachment.fileName })}
                    >
                      <Trash2 className="size-3 text-muted-foreground" />
                    </Button>
                  </div>
                </li>
              ))}
            </ul>
          ) : (
            <Hint>{t("item.noFile")}</Hint>
          )}
        </div>
        )}

        <div className="min-w-0 flex-1 rounded-lg bg-muted/30 p-2 ring-1 ring-foreground/10">
          <div className="mb-1 flex flex-wrap items-center justify-between gap-x-2 gap-y-1">
            <span className="text-[12.5px] font-medium text-muted-foreground uppercase">
              {t(ofDrawing ? "drawing.file" : "item.drawingAttachments")}
            </span>
            <input
              ref={drawingInputRef}
              type="file"
              className="hidden"
              onChange={handleDrawingFileSelected}
              disabled={locked || uploading}
            />
            <Button
              size="sm"
              variant="outline"
              disabled={locked || uploading}
              onClick={() => drawingInputRef.current?.click()}
            >
              <Upload className="size-3.5" /> {t("common.add")}
            </Button>
          </div>

          {drawingAttachments.length > 0 ? (
            <ul className="flex flex-col gap-1">
              {drawingAttachments.map((attachment, index) => (
                <li
                  key={attachment.id}
                  className={`flex items-center justify-between max-md:flex-wrap gap-2 text-[13px] ${index === 1 ? "mt-2" : ""}`}
                >
                  <a
                    className="truncate text-primary hover:underline"
                    href={api.attachmentDownloadUrl(attachment.id)}
                    download
                  >
                    {attachment.fileName}
                  </a>
                  <div className="flex shrink-0 items-center gap-1 max-md:shrink">
                    <span className="text-muted-foreground">
                      {cadRevision(attachment, t("item.revisionShort"))}
                      {uploadMeta(attachment, language)}
                    </span>
                    {previewKindOf(attachment.fileName) && (
                      <Button
                        size="icon-xs"
                        variant="ghost"
                        onClick={() => setPreviewing(attachment)}
                        aria-label={t("common.preview")}
                      >
                        <Eye className="size-3 text-muted-foreground" />
                      </Button>
                    )}
                    <Button
                      size="icon-xs"
                      variant="ghost"
                      onClick={() => handleDelete(attachment)}
                      disabled={locked}
                      aria-label={t("common.deleteNamed", { name: attachment.fileName })}
                    >
                      <Trash2 className="size-3 text-muted-foreground" />
                    </Button>
                  </div>
                </li>
              ))}
            </ul>
          ) : hasFreeCadCad ? (
            <Hint>{t("item.drawingFreeCadHint")}</Hint>
          ) : (
            <Hint>{t("item.noFile")}</Hint>
          )}
        </div>
      </div>

      <FileVersionsList
        itemId={itemId}
        locked={locked}
        // A new upload or a deletion may have added one.
        refreshSignal={attachments}
        onRestored={async () => {
          await refetch()
          await onChanged?.()
        }}
      />

      {/* STEP pod plikami CAD, PDF pod rysunkami: każdy eksport stoi pod tym, z czego powstaje. */}
      <div className="mb-3 flex gap-2 max-md:flex-col">
        {!ofDrawing && (
          <RoleSlot
            role="step"
            attachment={stepAttachment}
            onUpload={(file) => handleRoleUpload("step", file)}
            onDelete={() => stepAttachment && handleDelete(stepAttachment)}
            onPreview={() => stepAttachment && setPreviewing(stepAttachment)}
            disabled={locked || uploading}
          />
        )}
        <RoleSlot
          role="pdf"
          attachment={pdfAttachment}
          onUpload={(file) => handleRoleUpload("pdf", file)}
          onDelete={() => pdfAttachment && handleDelete(pdfAttachment)}
          onPreview={() => pdfAttachment && setPreviewing(pdfAttachment)}
          disabled={locked || uploading}
        />
      </div>

      {genericAttachments.length > 0 ? (
        <ul className="flex flex-col gap-1">
          {genericAttachments.map((attachment) => (
            <li
              key={attachment.id}
              className="flex items-center justify-between max-md:flex-wrap gap-2 text-[13px]"
            >
              <a
                className="truncate text-primary hover:underline"
                href={api.attachmentDownloadUrl(attachment.id)}
                download
              >
                {attachment.fileName}
              </a>
              <div className="flex shrink-0 items-center gap-2 max-md:shrink">
                <span className="text-muted-foreground">
                  {uploadMeta(attachment, language)}
                </span>
                {previewKindOf(attachment.fileName) && (
                  <Button
                    size="icon-sm"
                    variant="ghost"
                    onClick={() => setPreviewing(attachment)}
                    aria-label={t("common.preview")}
                  >
                    <Eye className="size-3.5 text-muted-foreground" />
                  </Button>
                )}
                <Button
                  size="icon-sm"
                  variant="ghost"
                  onClick={() => handleDelete(attachment)}
                  disabled={locked}
                  aria-label={t("common.deleteNamed", { name: attachment.fileName })}
                >
                  <Trash2 className="size-3.5 text-muted-foreground" />
                </Button>
              </div>
            </li>
          ))}
        </ul>
      ) : (
        <Hint>{t("item.noAttachments")}</Hint>
      )}

      <div className="mt-2">
        <input
          ref={genericInputRef}
          type="file"
          className="hidden"
          onChange={handleGenericFileSelected}
          disabled={locked || uploading}
        />
        <Button
          size="sm"
          variant="outline"
          disabled={locked || uploading}
          onClick={() => genericInputRef.current?.click()}
        >
          <Upload className="size-3.5" /> {uploading ? t("common.uploading") : t("item.addAttachment")}
        </Button>
      </div>

      {previewing && (
        <PreviewDialog
          open
          onOpenChange={(open) => !open && setPreviewing(null)}
          fileName={previewing.fileName}
          url={api.attachmentDownloadUrl(previewing.id, previewing.version)}
          kind={previewKindOf(previewing.fileName)!}
        />
      )}
    </div>
  )
}

export { AttachmentsPanel }
