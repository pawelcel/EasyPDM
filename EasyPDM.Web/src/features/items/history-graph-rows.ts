import type { HistoryEntry, ItemProblem, ItemStatus } from "@/api/types"

// What the history graph shows, worked out from the item's history and its problems: one row per
// revision, status change, group of changes, and per problem reported or closed. Newest first.

const GROUP_WINDOW_MS = 30 * 60 * 1000 // one person's changes with no longer break than this are one row

// "status" is the one in force after the row, "before" the one until then (the line's two halves).
type RowBase = { at: string; user: string | null; status: ItemStatus; before: ItemStatus }
export type HistoryRow = RowBase &
  (
    | { kind: "revision"; revision: number; comment: string | null; created: boolean }
    | { kind: "status" }
    | { kind: "work"; entries: HistoryEntry[]; userId: string | null }
    | { kind: "problem-start"; problem: ItemProblem; lane: number }
    | { kind: "problem-end"; problem: ItemProblem; lane: number }
  )

const CLOSED: ItemProblem["status"][] = ["fixed", "rejected", "withdrawn"]

// Released or cancelled -> in progress is what starts a revision on the server (PATCH .../status).
// The history has a "revision" entry only when a comment was given, so the status is what counts.
const startsRevision = (e: HistoryEntry) =>
  e.type === "status" && e.toStatus === "w_pracy" && (e.fromStatus === "wydany" || e.fromStatus === "anulowana")

export function buildHistoryRows(history: HistoryEntry[], problems: ItemProblem[], currentRevision: number | null) {
  const comments = new Map<number, string>()
  for (const e of history) if (e.type === "revision" && e.revisionNumber !== null && e.comment) comments.set(e.revisionNumber, e.comment)

  // Releasing an item also takes its holder off, in the same moment; "Released" says it already.
  const releasedAt = new Set(history.filter((e) => e.type === "status" && e.toStatus === "wydany").map((e) => e.at))

  type Event = { time: number; entry?: HistoryEntry; opened?: ItemProblem; closed?: ItemProblem }
  // The server lists newest first; reversed, entries of one moment keep the order they came in.
  const events: Event[] = [...history]
    .reverse()
    .filter((e) => !(e.type === "owner_released" && releasedAt.has(e.at)))
    .map((entry) => ({ time: Date.parse(entry.at), entry }))
  for (const p of problems) {
    events.push({ time: Date.parse(p.createdAt), opened: p })
    if (CLOSED.includes(p.status) && p.decidedAt) events.push({ time: Date.parse(p.decidedAt), closed: p })
  }
  events.sort((a, b) => a.time - b.time)

  // Counted back from the current revision: the history of an old item may lack its first ones.
  const started = history.filter(startsRevision).length
  let revision = Math.max(1, (currentRevision ?? started + 1) - started)
  let status: ItemStatus = "w_pracy"
  const rows: HistoryRow[] = []
  const lanes: (string | null)[] = [] // the problem that holds each lane now
  let laneCount = 0

  for (const { entry, opened, closed } of events) {
    if (opened) {
      const free = lanes.indexOf(null)
      const lane = free < 0 ? lanes.length : free
      lanes[lane] = opened.id
      laneCount = Math.max(laneCount, lane + 1)
      rows.push({ kind: "problem-start", at: opened.createdAt, user: opened.createdBy, status, before: status, problem: opened, lane: lane + 1 })
    } else if (closed) {
      const lane = lanes.indexOf(closed.id)
      if (lane < 0) continue
      lanes[lane] = null
      rows.push({ kind: "problem-end", at: closed.decidedAt!, user: closed.decidedBy, status, before: status, problem: closed, lane: lane + 1 })
    } else if (entry) {
      const base = { at: entry.at, user: entry.userDisplayName }
      if (entry.type === "created") {
        rows.push({ ...base, kind: "revision", status, before: status, revision, comment: null, created: true })
      } else if (entry.type === "status") {
        const before = status
        status = entry.toStatus ?? status
        if (startsRevision(entry)) {
          revision += 1
          rows.push({ ...base, kind: "revision", status, before, revision, comment: comments.get(revision) ?? null, created: false })
        } else rows.push({ ...base, kind: "status", status, before })
      } else if (entry.type !== "revision") {
        const last = rows[rows.length - 1]
        // By id, not by name: two people can have the same one.
        if (last?.kind === "work" && last.userId === entry.userId && last.user === base.user && Date.parse(entry.at) - Date.parse(last.at) <= GROUP_WINDOW_MS) {
          last.entries.push(entry)
          last.at = entry.at
        } else rows.push({ ...base, kind: "work", status, before: status, entries: [entry], userId: entry.userId })
      }
    }
  }
  return { rows: rows.reverse(), laneCount }
}
