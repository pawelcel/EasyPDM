import { useEffect, useRef, useState } from "react"

import { api, ApiError } from "@/api/client"
import { type Item } from "@/api/types"
import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { AddNodeDialog } from "@/features/items/add-node-dialog"
import { ItemPicker } from "@/features/items/item-picker"
import { askForCadFormNotices } from "@/features/items/cad-form-notice"
import { clearPendingCreateTicket, usePendingCreateTicket } from "@/features/items/pending-create-ticket"
import { useLanguage } from "@/i18n/use-language"

type Screen = "choice" | "attach" | "duplicate"

// A drawing that can be downloaded instead of the picked part or assembly: the one sent with it
// (ownFile), or a drawing item that shows it.
type DrawingChoice = { itemId: string; ownFile: boolean; name: string }

async function findDrawings(item: Item, extension: string): Promise<DrawingChoice[]> {
  if (item.itemType === "drawing") return []
  const newest = async (id: string) =>
    (await api.getAttachments(id)).filter((a) => a.role === "drawing" && a.fileName.toLowerCase().endsWith(`.${extension}`)).pop()
  const [own, links] = await Promise.all([newest(item.id), api.getDrawingLinks(item.id)])
  const linked = await Promise.all(links.map(async (link) => ((await newest(link.id)) ? link : null)))
  return [
    ...(own ? [{ itemId: item.id, ownFile: true, name: own.fileName }] : []),
    ...linked.filter((l) => l !== null).map((l) => ({ itemId: l.id, ownFile: false, name: l.recordName ?? l.fileName })),
  ]
}

// Popup widoczny na każdym ekranie, dopóki czeka bilet z makra CAD (zob.
// pending-create-ticket.ts) — CAŁY przepływ dzieje się w jednym oknie modalnym, spójnie z
// resztą aplikacji (ten sam wygląd co AddNodeDialog), bez żadnych swobodnie pływających
// przycisków w nagłówku. Dwa tryby:
//   "create" (upload.py (FreeCAD)) — JAWNY wybór między trzema przyciskami:
//     "Nowy element" zamyka ten popup i od razu otwiera AddNodeDialog (bez z góry ustalonego
//       projektu — sam pyta o projekt i opcjonalnie rodzica jako pierwszy krok, więc NIE
//       trzeba wcześniej nawigować w panelu po lewej) — bilet przekazywany JAWNIE jako prop,
//       więc żadne INNE "Dodaj" w aplikacji nigdy przypadkiem go nie "połknie".
//     "Duplikuj" — wyszukiwarka wskazuje ŹRÓDŁOWY element, potem otwiera ten sam AddNodeDialog
//       co "Nowy element", tylko wstępnie wypełniony jego właściwościami (rodzaj/materiał/
//       producent/numery/norma/masa) — BEZ kopiowania żadnych plików, dalej można je tu
//       edytować przed zapisem. To zwykłe tworzenie nowego elementu, tylko podpowiedziane.
//     "Dograj do istniejącego" — wyszukiwarka + checkbox STEP tutaj, w tym popupie.
//   "download" (download.py (FreeCAD)) — jedyna możliwa akcja, więc wyszukiwarka widoczna
//     OD RAZU, bez checkboksa STEP (nieistotny przy pobieraniu) i bez wyboru trybu.
// "Dograj do istniejącego" i "download" to backendowo ta sama operacja — POST
// /create-tickets/{ticket}/attach-existing nic nie tworzy, tylko wskazuje makru, o który
// element chodzi. "Duplikuj" tej operacji w ogóle nie woła — to zwykłe POST /nodes z
// ticketem (jak "Nowy element"), tylko z properties przepisanymi ze źródła.
// Popup jest celowo NIEODRZUCALNY (brak X, Escape/kliknięcie w tło nic nie robi) — makro
// czeka po drugiej stronie, przypadkowe zamknięcie zostawiłoby je zawieszone.
function PendingTicketBanner() {
  const { t } = useLanguage()
  const pendingTicket = usePendingCreateTicket()
  const isDownload = pendingTicket?.mode === "download"
  const ofDrawing = pendingTicket?.cadItemType === "drawing"
  const isDrawing = ofDrawing && !isDownload
  const [screen, setScreen] = useState<Screen>("choice")
  const [creating, setCreating] = useState(false)
  const [duplicateSource, setDuplicateSource] = useState<Item | null>(null)
  const [item, setItem] = useState<Item | null>(null)
  // The user has already typed or picked something, so a suggestion that arrives late is dropped.
  const touchedRef = useRef(false)
  function pickItem(next: Item | null) {
    touchedRef.current = true
    setItem(next)
  }
  const [exportStep, setExportStep] = useState(true)
  const [exportPdf, setExportPdf] = useState(false)
  const [submitting, setSubmitting] = useState(false)
  const [error, setError] = useState("")

  // Only for a program that said which drawings it opens.
  const drawingExt = isDownload ? pendingTicket?.drawingExt : undefined
  const [drawings, setDrawings] = useState<DrawingChoice[]>([])
  useEffect(() => {
    setDrawings([])
    if (!item || !drawingExt) return
    let cancelled = false
    findDrawings(item, drawingExt)
      .then((found) => {
        if (!cancelled) setDrawings(found)
      })
      .catch(() => {})
    return () => {
      cancelled = true
    }
  }, [item, drawingExt])

  const pickingItem = screen === "attach" || screen === "duplicate"

  useEffect(() => {
    setCreating(false)
    setDuplicateSource(null)
    setItem(null)
    touchedRef.current = false
    setError("")
    setScreen(pendingTicket?.mode === "download" ? "attach" : "choice")
  }, [pendingTicket])

  // Podpowiedź z makra (etykieta lokalnego dokumentu wygląda jak już wysłany element) —
  // zaznaczana automatycznie przy pierwszym pokazaniu wyszukiwarki "Dograj do istniejącego",
  // wybór zawsze można zmienić. NIE dotyczy "Duplikuj" — tam wybieramy ŹRÓDŁO do skopiowania,
  // a nie "ten sam element co lokalny plik". Hooki muszą się wywoływać bezwarunkowo (przed
  // ewentualnym "if (!pendingTicket) return null" niżej) — stąd opcjonalne łańcuchowanie
  // zamiast wczesnego returna wewnątrz efektu.
  useEffect(() => {
    const number = pendingTicket?.suggestedItemNumber
    if (screen !== "attach" || number === undefined) return
    let cancelled = false
    api
      .getItemByNumber(number)
      .then((found) => {
        if (!cancelled && !touchedRef.current) setItem(found)
      })
      .catch(() => {})
    return () => {
      cancelled = true
    }
  }, [screen, pendingTicket])

  if (!pendingTicket) return null

  async function confirmAttach(drawing?: DrawingChoice) {
    if (!item) {
      setError(t("addNode.selectItemRequired"))
      return
    }
    setSubmitting(true)
    setError("")
    try {
      await api.attachExistingToTicket(
        pendingTicket!.ticket,
        drawing?.itemId ?? item.id,
        isDownload || isDrawing ? undefined : exportStep,
        isDownload || isDrawing ? undefined : exportPdf,
        drawing?.ownFile || undefined
      )
      void api.clearCadRequest(pendingTicket!.ticket)
      clearPendingCreateTicket()
    } catch (err) {
      setError(err instanceof ApiError ? err.message : t("addNode.addFailed"))
    } finally {
      setSubmitting(false)
    }
  }

  function confirmDuplicate() {
    if (!item) {
      setError(t("addNode.selectItemRequired"))
      return
    }
    setDuplicateSource(item)
    setCreating(true)
  }

  return (
    <>
      {!creating && (
        <Dialog open>
          <DialogContent showCloseButton={false}>
            <DialogHeader>
              <DialogTitle>{t("app.pendingTicketDialogTitle")}</DialogTitle>
            </DialogHeader>

            <Hint>
              {t(isDownload ? (ofDrawing ? "app.pendingDownloadDrawingHint" : "app.pendingDownloadTicketHint") : isDrawing ? "app.pendingDrawingFileHint" : "app.pendingCreateTicketHint")}
              {pendingTicket.name ? ` (${pendingTicket.name})` : ""}
            </Hint>

            {screen === "choice" && (
              <div className="flex flex-wrap gap-2">
                {/* Pytanie o zgodę na powiadomienia systemowe musi paść Z KLIKNIĘCIA —
                    przeglądarki odrzucają je zadane w tle. To pierwsze kliknięcie w całym
                    przepływie CAD-owym, a kolejne komponenty tego samego biegu już z tej
                    zgody korzystają. Zob. cad-form-notice.ts. */}
                {/* A drawing mostly belongs to an item that is there already, so that comes first. */}
                {isDrawing && (
                  <Button size="sm" onClick={() => { askForCadFormNotices(); setScreen("attach") }}>
                    {t("app.pendingDrawingFileAttachButton")}
                  </Button>
                )}
                <Button size="sm" variant={isDrawing ? "outline" : "default"} onClick={() => { askForCadFormNotices(); setCreating(true) }}>
                  {t(isDrawing ? "app.pendingDrawingFileNewButton" : "app.pendingTicketCreateNewButton")}
                </Button>
                {!isDrawing && (
                  <>
                    <Button size="sm" variant="outline" onClick={() => { askForCadFormNotices(); setScreen("duplicate") }}>
                      {t("app.pendingTicketDuplicateButton")}
                    </Button>
                    <Button size="sm" variant="outline" onClick={() => { askForCadFormNotices(); setScreen("attach") }}>
                      {t("app.pendingTicketAttachExistingButton")}
                    </Button>
                  </>
                )}
              </div>
            )}

            {pickingItem && (
              <div className="flex min-w-0 flex-col gap-2">
                {screen === "duplicate" && <Hint>{t("addNode.duplicateSourceHint")}</Hint>}

                <ItemPicker itemTypes={ofDrawing || (pendingTicket.mayBeDrawing && screen === "attach") ? ["part", "assembly", "drawing"] : ["part", "assembly"]} value={item} onChange={pickItem} />

                {screen === "attach" && !isDownload && !isDrawing && (
                  <>
                    <label className="flex cursor-pointer items-center gap-2 text-sm">
                      <input
                        type="checkbox"
                        checked={exportStep}
                        onChange={(e) => setExportStep(e.target.checked)}
                        className="size-3.5 shrink-0 accent-primary"
                      />
                      {t("addNode.exportStepOptional")}
                    </label>
                    <label className="flex cursor-pointer items-center gap-2 text-sm">
                      <input
                        type="checkbox"
                        checked={exportPdf}
                        onChange={(e) => setExportPdf(e.target.checked)}
                        className="size-3.5 shrink-0 accent-primary"
                      />
                      {t("addNode.exportPdfOptional")}
                    </label>
                  </>
                )}

                <FormError>{error}</FormError>
              </div>
            )}

            {pickingItem && (
              <DialogFooter className="min-w-0 sm:flex-wrap">
                {!(screen === "attach" && isDownload) && (
                  <Button
                    variant="outline"
                    onClick={() => setScreen("choice")}
                    disabled={submitting}
                  >
                    {t("common.cancel")}
                  </Button>
                )}
                {drawings.map((d) => (
                  <Button key={d.itemId} variant="outline" className="max-w-full" title={d.name} onClick={() => confirmAttach(d)} disabled={submitting}>
                    <span className="truncate">
                      {t("app.pendingDownloadDrawingButton")}
                      {drawings.length > 1 && `: ${d.name}`}
                    </span>
                  </Button>
                ))}
                {screen === "duplicate" ? (
                  <Button onClick={confirmDuplicate} disabled={!item}>
                    {t("app.pendingTicketDuplicateButton")}
                  </Button>
                ) : (
                  <Button onClick={() => confirmAttach()} disabled={!item || submitting}>
                    {submitting ? t("common.saving") : t(isDownload ? "common.download" : "common.add")}
                  </Button>
                )}
              </DialogFooter>
            )}
          </DialogContent>
        </Dialog>
      )}

      {creating && (
        <AddNodeDialog
          trigger={<span className="hidden" />}
          initialOpen
          // Duplikat bierze nazwę ze źródła, tak jak resztę właściwości -- wybrano go po to, żeby
          // nowy element był taki jak tamten. Nowy element bierze nazwę pliku CAD.
          initialName={duplicateSource?.fileName || pendingTicket.name}
          cadFileName={pendingTicket.name}
          // Duplikat dziedziczy typ po źródle; nowy element bierze typ rozpoznany przez makro
          // z samego pliku CAD — inaczej okno startuje bez wyboru i złożenie łatwo powstaje
          // jako Część, przez co struktura BOM nie ma się do czego podpiąć.
          lockMode={isDrawing ? "drawing" : undefined}
          offerDrawing={pendingTicket.mayBeDrawing && !duplicateSource}
          initialMode={
            duplicateSource?.itemType === "assembly"
              ? "assembly"
              : duplicateSource
                ? "part"
                : pendingTicket.cadItemType
          }
          // Duplikat ma własne właściwości skopiowane ze źródła i one mają pierwszeństwo —
          // użytkownik świadomie wybrał "skopiuj z istniejącego". Materiał z dokumentu CAD
          // wchodzi tylko tam, gdzie nie ma czego kopiować, czyli przy nowym elemencie.
          initialProperties={
            duplicateSource?.properties ??
            (pendingTicket.material ? { material: pendingTicket.material } : undefined)
          }
          // Materiał z dokumentu CAD jest do obejrzenia, nie do zmiany: po wysyłce makro
          // zapisuje go z właściwości EasyPDM_Material i nadpisałoby tu zrobiony wybór.
          // Duplikat ma materiał skopiowany ze źródła, czyli wybrany świadomie — ten zostaje
          // edytowalny.
          materialLocked={!duplicateSource && !!pendingTicket.material}
          documentSize={pendingTicket.documentSize}
          ticket={pendingTicket.ticket}
          assemblyComponent={pendingTicket.component}
          onOpenChange={(open) => {
            // Zamknięte bez utworzenia (Anuluj/X/Escape) — wraca do wyboru Nowy/Duplikuj/
            // Istniejący zamiast zostawiać ticket w martwym stanie. Po udanym utworzeniu
            // bilet już nie istnieje (onCreated poniżej go czyści), więc ten efekt się nie
            // uruchomi.
            if (!open) {
              setCreating(false)
              setDuplicateSource(null)
              setScreen("choice")
            }
          }}
          onCreated={async () => {
            // Prośba znika też z serwera — inaczej po odświeżeniu strony ta sama karta
            // podjęłaby ją ponownie i pokazała formularz dla komponentu, który już powstał.
            void api.clearCadRequest(pendingTicket.ticket)
            clearPendingCreateTicket()
          }}
        />
      )}
    </>
  )
}

export { PendingTicketBanner }
