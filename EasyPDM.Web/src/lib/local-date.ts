// Today's date as year-month-day in the user's own time zone. toISOString() gives the day in UTC,
// which in Poland is still yesterday until one or two in the morning. Used for the date of a price
// and for the name of a downloaded documentation ZIP: "5(Assembly).A 2026-11-25.zip" (sorts by
// date; sent from the browser because a server in Docker often runs on UTC).
export function localDate(): string {
  const d = new Date()
  const pad = (n: number) => String(n).padStart(2, "0")
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
}
