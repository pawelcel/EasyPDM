import { useCallback, useEffect, useRef, useState } from "react"
import { Check, ChevronDown, ChevronRight, Loader2, X } from "lucide-react"

import { api } from "@/api/client"
import { useVisibleInterval } from "@/lib/use-visible-interval"
import type { TransferProgress } from "@/api/types"
import { clearPendingCreateTicket, usePendingCreateTicket } from "@/features/items/pending-create-ticket"
import { announceTransferFinished } from "@/features/transfer/transfer-finished-event"
import { Button } from "@/components/ui/button"
import { useLanguage } from "@/i18n/use-language"

// Stały, krótki okres odpytywania. Pierwsze podejście dobierało go dynamicznie (1 s w
// trakcie biegu, rzadziej w spoczynku) przez setTimeout planujący sam siebie — i okazało się
// kruche: pomiar na żywo pokazał JEDNO odpytanie na 9 sekund zamiast czterech, bo wystarczy
// jedno przemontowanie komponentu, żeby łańcuch się urwał i nigdy nie wznowił. setInterval
// nie ma tej właściwości: tyka niezależnie od tego, co się dzieje z zawartością.
//
// To ten sam wzorzec, co w use-notifications.ts, tylko znacznie częstszy — bo tam chodzi o
// dzwonek, a tu o pasek postępu, który ma się odhaczać na oczach użytkownika. Koszt jednego
// odpytania to odczyt ze słownika w pamięci i kilkadziesiąt bajtów odpowiedzi, bez dotykania
// bazy, więc nawet kilkanaście otwartych kart nic nie kosztuje.
const POLL_INTERVAL_MS = 1_500
// While files are on their way, so that the bar behind a row moves instead of jumping.
const RUNNING_POLL_INTERVAL_MS = 500
// Po zakończeniu lista zostaje tylko na moment z kompletem ptaszków — tyle, żeby dało się
// zobaczyć, że domknęła się w całości. Potem znika sama, bez klikania.
//
// Było 20 s i to było za długo (zgłoszone z praktyki: „znika na końcu, ale długo"). Tyle
// trzeba było czekać, zanim panel przestał zasłaniać róg aplikacji, mimo że nic się już nie
// działo. Krótko można, odkąd trwałym śladem po biegu jest raport w powiadomieniach: lista
// nie musi już być jedynym miejscem, w którym widać, co poszło.
const KEEP_FINISHED_MS = 3_000

function useTransferProgress() {
  const [progress, setProgress] = useState<TransferProgress | null>(null)

  const refetch = useCallback(async () => {
    try {
      const result = await api.getTransferProgress()
      setProgress(result?.progress ?? null)
    } catch {
      // Cicho: panel postępu nie ma jak pokazać własnej awarii i nie jest wart przerywania
      // czegokolwiek. Zostaje przy ostatnim znanym stanie do kolejnego udanego odpytania.
    }
  }, [])

  const running = progress !== null && !progress.finished
  useVisibleInterval(refetch, running ? RUNNING_POLL_INTERVAL_MS : POLL_INTERVAL_MS)

  return { progress, refetch }
}

type ProgressRow = TransferProgress["entries"][number]

// Zakres wierszy pod danym wierszem (jego podzłożenia i części, na dowolnej głębokości) --
// lista przychodzi spłaszczona w kolejności drzewa, więc gałąź to kolejne wiersze o większym
// wcięciu, aż do pierwszego na tym samym poziomie albo wyżej.
function branchEnd(rows: ProgressRow[], index: number): number {
  const depth = rows[index].depth ?? 0
  let end = index + 1
  while (end < rows.length && (rows[end].depth ?? 0) > depth) end++
  return end
}

// Gałąź jest gotowa, gdy ona i wszystko pod nią jest już w PDM: wysłane albo pominięte, bo
// już tam było. Błąd gdziekolwiek w gałęzi trzyma ją rozwiniętą -- ma być widać, co padło.
function branchComplete(rows: ProgressRow[], start: number, end: number): boolean {
  for (let i = start; i < end; i++) {
    if (rows[i].status !== "done" && rows[i].status !== "skipped") return false
  }
  return true
}

function StatusIcon({ status }: { status: TransferProgress["entries"][number]["status"] }) {
  if (status === "done")
    return <Check className="size-4 shrink-0 text-[#49c17d]" strokeWidth={3} />
  if (status === "skipped")
    return <Check className="size-4 shrink-0 text-muted-foreground" strokeWidth={3} />
  if (status === "failed")
    return <X className="size-4 shrink-0 text-destructive" strokeWidth={3} />
  if (status === "active")
    return <Loader2 className="size-4 shrink-0 animate-spin text-primary" />
  // Czeka w kolejce: sama kropka. Był tu szewron, ale odkąd lista jest drzewem, wyglądał jak
  // strzałka rozwijania gałęzi — jakby wiersz dało się kliknąć i zwinąć. Kropka siedzi w polu
  // tej samej szerokości co pozostałe ikony, żeby nazwy plików trzymały jedną linię.
  return (
    <span className="flex size-4 shrink-0 items-center justify-center">
      <span className="size-1.5 rounded-full bg-muted-foreground/40" />
    </span>
  )
}

// Lista plików, które makro CAD ma przesłać, odhaczana w trakcie pracy. Przyklejona do
// prawej krawędzi, bo jest towarzyszem tego, co dzieje się w CAD-zie, a nie częścią widoku,
// na którym użytkownik akurat stoi — ma być widoczna niezależnie od tego, czy patrzy na
// drzewo projektu, czy na panel elementu.
function TransferProgressPanel() {
  const { t } = useLanguage()
  const { progress, refetch } = useTransferProgress()
  const [dismissed, setDismissed] = useState(false)
  // Dwuetapowe anulowanie: pierwsze kliknięcie tylko pyta. Pytanie siedzi W panelu, a nie w
  // osobnym oknie, bo panel stoi nad oknami dialogowymi (z-60) — okno potwierdzenia na z-50
  // wylądowałoby POD nim, a do tego w chwili, gdy na ekranie może już wisieć formularz z makra.
  const [confirmingCancel, setConfirmingCancel] = useState(false)
  const [cancelPending, setCancelPending] = useState(false)
  // Ręcznie rozwinięte/zwinięte gałęzie, po indeksie wiersza (układ wierszy jest stały przez
  // cały bieg). Bez wpisu obowiązuje zwijanie samoczynne -- zob. collapsed niżej.
  const [branchOverride, setBranchOverride] = useState<Record<number, boolean>>({})
  const pendingTicket = usePendingCreateTicket()
  const activeRef = useRef<HTMLLIElement | null>(null)

  // Nowy bieg kasuje wcześniejsze zamknięcie panelu ręką — inaczej raz zamknięty panel
  // nie pokazałby się już przy następnej wysyłce. To samo dotyczy rozpoczętego anulowania.
  const startedAt = progress?.startedAt
  useEffect(() => {
    setDismissed(false)
    setConfirmingCancel(false)
    setBranchOverride({})
  }, [startedAt])

  // Zakończona lista znika sama po chwili. Przy okazji budzimy dzwonek: na koniec biegu
  // serwer zapisuje raport jako powiadomienie, a czekanie na kolejne odpytanie dzwonka
  // (30 s) znaczyłoby, że raport pojawia się długo po tym, jak lista zniknęła z ekranu.
  useEffect(() => {
    if (!progress?.finished) return
    announceTransferFinished()
    const id = window.setTimeout(() => setDismissed(true), KEEP_FINISHED_MS)
    return () => window.clearTimeout(id)
  }, [progress?.finished, startedAt])

  // Aktywna pozycja jest przewijana do widoku sama. Przy 80 plikach po kilkunastu
  // odhaczeniach wyjechalaby poza kadr i patrzyloby sie na odhaczony poczatek listy zamiast
  // na to, co trwa. "nearest" zamiast "center": gdy lista i tak miesci sie w calosci,
  // wysrodkowywanie szarpaloby panelem bez powodu.
  const activeKey = progress?.entries.find((e) => e.status === "active")?.key
  useEffect(() => {
    activeRef.current?.scrollIntoView({ block: "nearest", behavior: "smooth" })
  }, [activeKey])

  if (!progress || dismissed) return null

  const failed = progress.entries.filter((e) => e.status === "failed").length

  // Złożenie/podzłożenie, którego cała zawartość jest już w PDM, zwija się samo, żeby gotowe
  // gałęzie nie zasłaniały tego, co jeszcze trwa. Kliknięcie strzałki to nadpisuje do końca
  // biegu. Wiersze ukryte w zwiniętej gałęzi są po prostu pomijane przy rysowaniu.
  const rows = progress.entries
  const visible: { row: ProgressRow; index: number; hidden: number; collapsed: boolean | null }[] = []
  for (let i = 0; i < rows.length; ) {
    const end = branchEnd(rows, i)
    const hasChildren = end > i + 1
    const collapsed = hasChildren ? (branchOverride[i] ?? branchComplete(rows, i, end)) : null
    visible.push({ row: rows[i], index: i, hidden: end - i - 1, collapsed })
    i = collapsed ? end : i + 1
  }
  const pct = progress.total > 0 ? Math.round((progress.done / progress.total) * 100) : 0

  // Anulowanie pozostałej części biegu. Serwer tylko zapisuje prośbę; makro sprawdza ją przy
  // każdym odpytaniu o formularz i przed każdym kolejnym plikiem, więc plik, który akurat
  // leci, zostaje dokończony — przerwanie w połowie zostawiłoby go uszkodzonego.
  //
  // Formularz z makra, jeśli właśnie wisi na ekranie, znika od razu: makro i tak już na niego
  // nie poczeka, a niezamykalne okno zostałoby inaczej bez nikogo po drugiej stronie.
  async function confirmCancel() {
    setCancelPending(true)
    try {
      await api.cancelTransfer()
      if (pendingTicket) {
        void api.clearCadRequest(pendingTicket.ticket)
        clearPendingCreateTicket()
      }
      await refetch()
    } catch {
      // Gdy się nie udało, przycisk zostaje — można spróbować jeszcze raz.
    } finally {
      setCancelPending(false)
      setConfirmingCancel(false)
    }
  }

  async function close() {
    setDismissed(true)
    try {
      await api.dismissTransferProgress()
      await refetch()
    } catch {
      // Zamknięcie jest lokalne i tak — wpis i tak wygaśnie sam po stronie serwera.
    }
  }

  // z-[60], czyli PONAD oknami dialogowymi (Dialog i jego przyciemnienie siedzą na z-50).
  // Przy remisie wygrywa to, co renderuje się później w DOM, a dialogi idą przez portal — panel
  // lądował więc pod ich przyciemnieniem i pod backdrop-blur, czyli był nieczytelny dokładnie
  // wtedy, kiedy jest najbardziej potrzebny: makro wysyła złożenie, co komponent otwiera okno
  // "Żądanie z makra CAD", a użytkownik chce w tej chwili widzieć, ile jeszcze zostało.
  return (
    <div className="fixed right-4 top-20 z-[60] w-[22rem] overflow-hidden rounded-xl border border-border bg-card shadow-xl">
      <div className="flex items-center justify-between gap-2 border-b border-border px-4 py-3">
        <div className="min-w-0">
          <div className="truncate text-sm font-semibold">
            {t(progress.kind === "upload" ? "transfer.uploading" : "transfer.downloading")}
          </div>
          <div className="text-xs text-muted-foreground">
            {t("transfer.counter", { done: progress.done, total: progress.total })}
            {failed > 0 && <span className="text-destructive"> · {t("transfer.failed", { count: failed })}</span>}
            {progress.cancelled && <span> · {t("transfer.cancelled")}</span>}
          </div>
        </div>
        <Button size="sm" variant="ghost" onClick={close} aria-label={t("common.close")}>
          <X className="size-4" />
        </Button>
      </div>

      {!progress.finished && (
        <div className="border-b border-border px-4 py-2 text-xs">
          {progress.cancelled ? (
            <span className="text-muted-foreground">{t("transfer.cancelling")}</span>
          ) : confirmingCancel ? (
            <div className="flex flex-col gap-2">
              <span>{t("transfer.cancelConfirm")}</span>
              <div className="flex gap-2">
                <Button size="sm" variant="destructive" onClick={confirmCancel} disabled={cancelPending}>
                  {t("transfer.cancelConfirmYes")}
                </Button>
                <Button size="sm" variant="ghost" onClick={() => setConfirmingCancel(false)} disabled={cancelPending}>
                  {t("transfer.cancelConfirmNo")}
                </Button>
              </div>
            </div>
          ) : (
            <Button size="sm" variant="outline" onClick={() => setConfirmingCancel(true)}>
              {t("transfer.cancel")}
            </Button>
          )}
        </div>
      )}

      <div className="h-1 w-full bg-muted">
        <div
          className={`h-full transition-[width] duration-300 ${failed > 0 ? "bg-destructive" : "bg-primary"}`}
          style={{ width: `${pct}%` }}
        />
      </div>

      {/* Lista bywa długa (złożenie potrafi mieć kilkadziesiąt komponentów), więc własne
          przewijanie zamiast rozpychania panelu na całą wysokość ekranu. */}
      <ul className="max-h-[22rem] overflow-y-auto px-2 py-2">
        {/* Wiersze, nie pliki: część użyta w kilku złożeniach stoi pod każdym z nich, z tym
            samym statusem. Stąd klucz po pozycji, a przewijanie do PIERWSZEGO aktywnego. */}
        {visible.map(({ row: entry, index, hidden, collapsed }) => (
          <li
            key={`${index}:${entry.key}`}
            ref={
              entry.status === "active" &&
              progress.entries.findIndex((e) => e.status === "active") === index
                ? activeRef
                : undefined
            }
            className={`relative isolate flex items-center gap-2 overflow-hidden rounded-md px-2 py-1.5 text-[13px] ${
              entry.status === "active" ? "bg-primary/10" : ""
            }`}
            // Samo wcięcie, bez ikon złożenia/części: ikona sugerowałaby rodzaj elementu
            // (wykonywana, zakupowa…), a tego lista nie wie — zna tylko miejsce w drzewie.
            style={{ paddingLeft: 8 + (entry.depth ?? 0) * 16 }}
          >
            {/* The row fills as its current file arrives. Keyed by the file, so the next one
                starts from the left instead of sliding back. */}
            {entry.status === "active" && entry.file && (
              <span
                key={entry.file.number}
                aria-hidden
                className="pointer-events-none absolute inset-y-0 left-0 -z-10 bg-primary/15 transition-[width] duration-500 ease-linear motion-reduce:transition-none"
                style={{ width: `${entry.file.percent}%` }}
              />
            )}
            <StatusIcon status={entry.status} />
            <span
              className={`truncate ${
                entry.status === "done"
                  ? "text-muted-foreground line-through decoration-muted-foreground/40"
                  : entry.status === "skipped"
                    ? "text-muted-foreground/70"
                    : entry.status === "failed"
                      ? "text-destructive"
                      : ""
              }`}
              title={entry.label}
            >
              {entry.label}
            </span>
            {collapsed !== null && (
              <button
                type="button"
                onClick={() => setBranchOverride((prev) => ({ ...prev, [index]: !collapsed }))}
                className="ml-auto flex shrink-0 items-center gap-0.5 rounded px-1 text-xs text-muted-foreground hover:bg-accent hover:text-foreground"
                aria-label={collapsed ? t("transfer.expandBranch", { count: hidden }) : t("transfer.collapseBranch")}
                title={collapsed ? t("transfer.expandBranch", { count: hidden }) : t("transfer.collapseBranch")}
              >
                {collapsed && <span>+{hidden}</span>}
                {collapsed ? <ChevronRight className="size-3.5" /> : <ChevronDown className="size-3.5" />}
              </button>
            )}
          </li>
        ))}
      </ul>
    </div>
  )
}

export { TransferProgressPanel }
