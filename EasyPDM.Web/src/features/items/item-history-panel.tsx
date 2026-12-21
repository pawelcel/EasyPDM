import { useEffect, useState } from "react"
import { GitCommitVertical, List } from "lucide-react"

import { api } from "@/api/client"
import type { HistoryEntry, ItemProblem } from "@/api/types"
import { ItemHistoryGraph } from "@/features/items/item-history-graph"
import { Hint } from "@/components/ui/hint"
import { SectionLabel } from "@/components/ui/section-label"
import { useProblemCounts } from "@/features/items/use-problem-counts"
import { useHistoryDescriber } from "@/features/items/use-history-describer"
import { useLanguage } from "@/i18n/use-language"

// Historia Części/Złożenia — połączona chronologicznie z kilku źródeł po stronie backendu
// (utworzenie, zmiany statusu, rewizje z komentarzem, dodanie/usunięcie załącznika,
// zablokowanie/zwolnienie właściciela, zmiany nazwy, właściwości i tagów). Tylko do odczytu — nie da się tu niczego edytować
// ani usunąć.
function ItemHistoryPanel({
  itemId,
  revisionNumber,
  refreshSignal,
}: {
  itemId: string
  revisionNumber: number | null
  // Rośnie za każdym razem, gdy rodzic wykona akcję mogącą dopisać nowy wpis do historii
  // (status, blokada/zwolnienie, właściwości, załączniki) — sam "itemId" się wtedy nie
  // zmienia, więc bez tego panel nie wiedziałby, kiedy doczytać świeże dane.
  refreshSignal?: number
}) {
  const { t, language } = useLanguage()
  const [entries, setEntries] = useState<HistoryEntry[]>([])
  const describe = useHistoryDescriber()
  const [problems, setProblems] = useState<ItemProblem[]>([])
  // The graph or the plain list, as the person last chose (kept in this browser).
  const [view, setView] = useState<"graph" | "list">(() => (localStorage.getItem("pdm_history_view") === "list" ? "list" : "graph"))
  function choose(v: "graph" | "list") {
    setView(v)
    localStorage.setItem("pdm_history_view", v)
  }

  useEffect(() => {
    // Dwie akcje wykonane szybko po sobie (np. blokada, zaraz potem zmiana właściwości)
    // odpalają dwa równoległe GET-y — bez tego flagą starsze (wolniejsze) żądanie mogłoby
    // odpowiedzieć PO nowszym i nadpisać świeże dane nieaktualną listą.
    let cancelled = false
    api
      .getItemHistory(itemId)
      .then((result) => {
        if (!cancelled) setEntries(result)
      })
      .catch(() => {
        if (!cancelled) setEntries([])
      })
    return () => {
      cancelled = true
    }
  }, [itemId, refreshSignal])

  // Problems have a signal of their own: reporting or deciding one changes nothing in the item.
  const { version: problemsVersion } = useProblemCounts()
  useEffect(() => {
    let cancelled = false
    api
      .getProblems(itemId)
      .then((result) => {
        if (!cancelled) setProblems(result)
      })
      .catch(() => {
        if (!cancelled) setProblems([])
      })
    return () => {
      cancelled = true
    }
  }, [itemId, problemsVersion])

  return (
    <>
      <div className="flex items-center justify-between gap-2">
        <SectionLabel>{t("history.title")}</SectionLabel>
        {entries.length > 0 && (
          <div className="flex gap-0.5" role="group" aria-label={t("history.view.label")}>
            {(["graph", "list"] as const).map((v) => (
              <button
                key={v}
                type="button"
                aria-pressed={view === v}
                title={t(v === "graph" ? "history.view.graph" : "history.view.list")}
                onClick={() => choose(v)}
                className={`rounded p-1 ${view === v ? "bg-muted text-foreground" : "text-muted-foreground hover:text-foreground"}`}
              >
                {v === "graph" ? <GitCommitVertical className="size-3.5" /> : <List className="size-3.5" />}
              </button>
            ))}
          </div>
        )}
      </div>
      {entries.length === 0 ? (
        <Hint>{t("history.empty")}</Hint>
      ) : view === "graph" ? (
        <div className="max-h-[26rem] overflow-y-auto pr-1">
          <ItemHistoryGraph history={entries} problems={problems} revisionNumber={revisionNumber} />
        </div>
      ) : (
        // Wpisów historii z czasem przybywa dużo (każda zmiana statusu/właściwości/
        // załącznika dopisuje kolejny) — bez ograniczenia wysokości lista rozpychała panel
        // i robiła się nieczytelna. max-h ~5 wierszy + przewijanie w środku; entries już
        // przychodzi z backendu najnowsze-pierwsze (ORDER BY at DESC), więc 5 widocznych
        // bez przewijania to zawsze 5 najnowszych.
        <ul className="flex max-h-[7.5rem] flex-col gap-1 overflow-y-auto">
          {entries.map((entry, index) => (
            <li key={index} className="text-[12.5px]">
              <span className="text-muted-foreground">
                {new Date(entry.at).toLocaleString(language)}
              </span>
              {" — "}
              {describe(entry)}
              {entry.userDisplayName && (
                <span className="text-muted-foreground"> ({entry.userDisplayName})</span>
              )}
            </li>
          ))}
        </ul>
      )}
    </>
  )
}

export { ItemHistoryPanel }
