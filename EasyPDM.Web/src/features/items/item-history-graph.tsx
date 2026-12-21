import { useMemo, useState } from "react"
import { ChevronDown, ChevronRight } from "lucide-react"

import {
  PROBLEM_STATUS_KEYS,
  STATUS_LABEL_KEYS,
  revisionLabel,
  type HistoryEntry,
  type ItemProblem,
  type ItemStatus,
} from "@/api/types"
import { buildHistoryRows, type HistoryRow } from "@/features/items/history-graph-rows"
import { useHistoryDescriber } from "@/features/items/use-history-describer"
import { useLanguage } from "@/i18n/use-language"

// The item's history as a line, newest at the top, the way `git log --graph` draws commits: the
// main line carries the revisions and has the colour of the status in force, changes come in
// groups, and a problem is a branch that leaves the line where it was reported and joins it again
// where it was fixed. Every row draws its own slice of the lines, so a row that grows (an opened
// group, a long comment) stretches them with it.

const LANE = 20 // px between the lines
const DOT_Y = 18 // the dots' height in a row, level with its first line of text
const STATUS_COLOR: Record<ItemStatus, string> = {
  w_pracy: "#3b82f6",
  sprawdzany: "#f59e0b",
  wydany: "#22c55e",
  anulowana: "#71717a",
}
const PROBLEM_COLOR = "#f97316"

const laneX = (lane: number) => 12 + lane * LANE

function ItemHistoryGraph({
  history,
  problems,
  revisionNumber,
}: {
  history: HistoryEntry[]
  problems: ItemProblem[]
  revisionNumber: number | null
}) {
  const { t } = useLanguage()
  const { rows, laneCount } = useMemo(
    () => buildHistoryRows(history, problems, revisionNumber),
    [history, problems, revisionNumber]
  )

  // The rows each problem's branch runs through; "end" is -1 while the problem is unresolved.
  const branches = rows.flatMap((row, start) =>
    row.kind !== "problem-start"
      ? []
      : [{ lane: row.lane, start, end: rows.findIndex((r) => r.kind === "problem-end" && r.problem.id === row.problem.id) }]
  )

  return (
    <div>
      {rows.map((row, i) => (
        <div key={`${row.kind}-${row.at}-${i}`} className="flex min-h-9">
          <div className="relative shrink-0" style={{ width: laneX(laneCount) + 14 }}>
            <svg className="absolute inset-0 size-full overflow-visible" aria-hidden>
              {(i > 0 || row.kind.startsWith("problem")) && (
                <line x1={laneX(0)} x2={laneX(0)} y1={-1} y2={DOT_Y} stroke={STATUS_COLOR[row.status]} strokeWidth={3} />
              )}
              {i < rows.length - 1 && (
                <line x1={laneX(0)} x2={laneX(0)} y1={DOT_Y} y2="100%" stroke={STATUS_COLOR[row.before]} strokeWidth={3} />
              )}
              {branches.map(({ lane, start, end }) => {
                if (i > start || i < end) return null
                const x = laneX(lane)
                return (
                  <g key={start} stroke={PROBLEM_COLOR} strokeWidth={2} fill="none">
                    {i !== end && <line x1={x} x2={x} y1={-1} y2={DOT_Y} />}
                    {i !== start && <line x1={x} x2={x} y1={DOT_Y} y2="100%" />}
                    {i === start && <path d={`M ${laneX(0)} ${DOT_Y + 16} C ${laneX(0)} ${DOT_Y + 4}, ${x} ${DOT_Y + 12}, ${x} ${DOT_Y}`} />}
                    {i === end && row.kind === "problem-end" && row.problem.status === "fixed" && (
                      <path strokeDasharray="4 3" d={`M ${x} ${DOT_Y} C ${x} ${DOT_Y - 12}, ${laneX(0)} ${DOT_Y - 4}, ${laneX(0)} ${DOT_Y - 16}`} />
                    )}
                  </g>
                )
              })}
              <Dot row={row} />
            </svg>
          </div>
          <div className="min-w-0 flex-1 py-[9px] text-[12.5px] leading-[18px] break-words">
            <RowText row={row} />
          </div>
        </div>
      ))}
      <div className="mt-2 flex flex-wrap gap-x-3 gap-y-1 text-[11px] text-muted-foreground">
        {[
          ...(Object.keys(STATUS_COLOR) as ItemStatus[])
            .filter((s) => rows.some((r) => r.status === s || r.before === s))
            .map((s) => ({ color: STATUS_COLOR[s], label: t(STATUS_LABEL_KEYS[s]) })),
          ...(laneCount > 0 ? [{ color: PROBLEM_COLOR, label: t("history.graph.problem") }] : []),
        ].map(({ color, label }) => (
          <span key={color} className="inline-flex items-center gap-1.5">
            <span className="h-[3px] w-4 rounded" style={{ background: color }} />
            {label}
          </span>
        ))}
      </div>
    </div>
  )
}

function Dot({ row }: { row: HistoryRow }) {
  const color = STATUS_COLOR[row.status]
  switch (row.kind) {
    case "revision":
      return (
        <>
          <circle cx={laneX(0)} cy={DOT_Y} r={10} fill={color} className="stroke-card" strokeWidth={2} />
          <text x={laneX(0)} y={DOT_Y} dy="0.35em" textAnchor="middle" fontSize={10} fontWeight={700} fill="#fff">
            {revisionLabel(row.revision)}
          </text>
        </>
      )
    case "status":
      return <circle cx={laneX(0)} cy={DOT_Y} r={6} fill={color} className="stroke-card" strokeWidth={2} />
    case "work":
      return <circle cx={laneX(0)} cy={DOT_Y} r={4} stroke={color} className="fill-card" strokeWidth={2} />
    default: {
      // Filled where a problem opens and where it is fixed, hollow where it ends without a fix.
      const hollow = row.kind === "problem-end" && row.problem.status !== "fixed"
      return (
        <circle
          cx={laneX(row.lane)}
          cy={DOT_Y}
          r={4.5}
          stroke={PROBLEM_COLOR}
          strokeWidth={2}
          fill={PROBLEM_COLOR}
          className={hollow ? "fill-card" : undefined}
        />
      )
    }
  }
}

function RowText({ row }: { row: HistoryRow }) {
  const { t, language } = useLanguage()
  const describe = useHistoryDescriber()
  const [open, setOpen] = useState(false)
  const meta = (
    <span className="text-[11.5px] text-muted-foreground">
      {" · "}
      {row.user && `${row.user}, `}
      {new Date(row.at).toLocaleString(language, { dateStyle: "short", timeStyle: "short" })}
    </span>
  )
  const revisionOf = (n: number | null) => (n === null ? "—" : revisionLabel(n))

  switch (row.kind) {
    case "revision":
      return (
        <>
          <span className="font-semibold">{t("history.graph.revision", { label: revisionLabel(row.revision) })}</span>
          {row.created && ` — ${t("history.created")}`}
          {row.comment && ` — ${row.comment}`}
          {meta}
        </>
      )
    case "status":
      return (
        <>
          <span className="font-medium">{t(STATUS_LABEL_KEYS[row.status])}</span>
          {meta}
        </>
      )
    case "work": {
      if (row.entries.length === 1)
        return (
          <>
            {describe(row.entries[0])}
            {meta}
          </>
        )
      return (
        <>
          <button
            type="button"
            aria-expanded={open}
            className="hover:underline"
            onClick={() => setOpen(!open)}
          >
            {open ? <ChevronDown className="mr-0.5 inline size-3.5 align-[-2.5px]" /> : <ChevronRight className="mr-0.5 inline size-3.5 align-[-2.5px]" />}
            {t("history.graph.changes", { count: row.entries.length })}
          </button>
          {!open &&
            summary(row.entries).map((chip) => (
              <span key={chip} className="ml-1 rounded border border-border bg-muted px-1 text-[11px] text-muted-foreground">
                {chip}
              </span>
            ))}
          {meta}
          {open && (
            <ul className="mt-1 text-muted-foreground">
              {[...row.entries].reverse().map((entry, k) => (
                <li key={k}>{describe(entry)}</li>
              ))}
            </ul>
          )}
        </>
      )
    }
    case "problem-start":
      return (
        <>
          <span className="font-medium text-orange-600 dark:text-orange-400">
            {t("history.graph.problemReported", { label: revisionOf(row.problem.revisionNumber) })}
          </span>{" "}
          {shorten(row.problem.description)}
          {(row.problem.status === "open" || row.problem.status === "to_fix") && (
            <span className="ml-1 rounded border border-orange-500/50 px-1 text-[11px] text-orange-600 dark:text-orange-400">
              {t(PROBLEM_STATUS_KEYS[row.problem.status])}
            </span>
          )}
          {meta}
        </>
      )
    case "problem-end":
      return (
        <>
          <span className="font-medium text-orange-600 dark:text-orange-400">
            {row.problem.status === "fixed"
              ? t("history.graph.problemFixed", { label: revisionOf(row.problem.fixedRevisionNumber) })
              : t(row.problem.status === "rejected" ? "history.graph.problemRejected" : "history.graph.problemWithdrawn")}
            :
          </span>{" "}
          {shorten(row.problem.decisionComment ?? row.problem.description)}
          {meta}
        </>
      )
  }
}

const shorten = (text: string) => (text.length > 120 ? `${text.slice(0, 117)}…` : text)

// The kinds of files a closed group added, the quickest hint of what it was about.
function summary(entries: HistoryEntry[]): string[] {
  const types = entries
    .filter((e) => e.type === "attachment_added" && e.fileName?.includes("."))
    .map((e) => e.fileName!.split(".").pop()!.toUpperCase())
  return [...new Set(types)].slice(0, 6)
}

export { ItemHistoryGraph }
