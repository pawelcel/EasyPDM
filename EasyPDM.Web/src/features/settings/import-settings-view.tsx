import { useRef, useState } from "react"

import { api, ConnectionError } from "@/api/client"
import type { ImportIssue, ImportResult, Project } from "@/api/types"
import { Button } from "@/components/ui/button"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Label } from "@/components/ui/label"
import { SectionLabel } from "@/components/ui/section-label"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { propertyLabel } from "@/features/items/history-values"
import { ProjectSelect } from "@/features/projects/project-select"
import type { TranslationKey } from "@/i18n/translations"
import { useLanguage } from "@/i18n/use-language"

// The columns that are not properties; the rest are named as in the item panel.
const COLUMN_LABELS: Record<string, TranslationKey> = {
  number: "import.colNumber",
  name: "common.name",
  type: "import.colType",
  kind: "part.kind",
  parent: "import.colParent",
  quantity: "common.quantity",
  orderNumber: "item.colOrderNumber1",
}

// Settings -> Import (administrator): a CSV file is checked and shown first, and saved only then.
function ImportSettingsView({ projects, onImported }: { projects: Project[]; onImported: () => Promise<void> }) {
  const { t, language } = useLanguage()
  const input = useRef<HTMLInputElement>(null)
  const [projectId, setProjectId] = useState("")
  const [file, setFile] = useState<File | null>(null)
  const [result, setResult] = useState<ImportResult | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")

  async function send(next: File, save: boolean) {
    setBusy(true)
    setError("")
    try {
      const answer = await api.importItems(next, projectId, language, save)
      setResult(answer)
      if (answer.saved) {
        setFile(null)
        await onImported()
      }
    } catch (err) {
      // The browser refuses to read a file that was changed since it was chosen, which looks like a
      // lost connection.
      const unreadable = err instanceof ConnectionError && (await next.arrayBuffer().then(() => false, () => true))
      setError(unreadable ? t("import.fileChanged") : err instanceof Error ? err.message : String(err))
    } finally {
      setBusy(false)
    }
  }

  function choose(next: File | undefined) {
    if (input.current) input.current.value = ""   // the same file, corrected, can be chosen again
    if (!next) return
    setFile(next)
    setResult(null)
    void send(next, false)
  }

  const count = result ? result.parts + result.assemblies : 0

  return (
    <div className="mx-auto flex max-w-4xl flex-col gap-4">
      <h2 className="text-lg font-semibold tracking-tight">{t("settings.import")}</h2>

      <div className="flex flex-col gap-3 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <Hint>{t("import.intro")}</Hint>
        <ul className="list-disc space-y-1 pl-5 text-[12.5px] text-muted-foreground">
          <li>{t("import.ruleRows")}</li>
          <li>{t("import.ruleNumber")}</li>
          <li>{t("import.ruleExisting")}</li>
        </ul>
        <a className="text-sm text-primary hover:underline" href={api.importTemplateUrl(language)} download>
          {t("import.template")}
        </a>

        <Label>{t("import.project")}</Label>
        <ProjectSelect projects={projects} value={projectId} onChange={setProjectId} />
        {!projectId && <Hint>{t("import.noProject")}</Hint>}

        <div className="flex flex-wrap items-center gap-2">
          <input ref={input} type="file" accept=".csv,.txt,text/csv" className="hidden" onChange={(e) => choose(e.target.files?.[0])} />
          <Button type="button" variant="outline" disabled={busy} onClick={() => input.current?.click()}>
            {t("import.choose")}
          </Button>
          {file && <span className="text-sm">{file.name}</span>}
          {busy && <Hint>{t("import.working")}</Hint>}
        </div>
        <FormError>{error}</FormError>
      </div>

      {result && (
        <div className="flex flex-col gap-3 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
          <SectionLabel>{t(result.saved ? "import.done" : result.errorCount > 0 ? "import.hasErrors" : "import.preview")}</SectionLabel>
          <div className="text-sm">
            {t("import.summary", { parts: result.parts, assemblies: result.assemblies, links: result.links })}
            {result.existing > 0 && ` ${t("import.existing", { count: result.existing })}`}
          </div>
          {result.newMaterials.length > 0 && (
            <Hint>
              {t("import.newMaterials")} {result.newMaterials.join(", ")}
            </Hint>
          )}
          {result.newManufacturers.length > 0 && (
            <Hint>
              {t("import.newManufacturers")} {result.newManufacturers.join(", ")}
            </Hint>
          )}

          <Issues title={t("import.errors", { count: result.errorCount })} issues={result.errors} total={result.errorCount} strong />
          <Issues title={t("import.warnings", { count: result.warningCount })} issues={result.warnings} total={result.warningCount} />

          {!result.saved && result.errorCount === 0 && count > 0 && file && (
            <div>
              <Button type="button" disabled={busy} onClick={() => send(file, true)}>
                {t("import.run", { count })}
              </Button>
            </div>
          )}

          {!result.saved && result.items.length > 0 && (
            <div className="overflow-x-auto">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>{t("import.colNumber")}</TableHead>
                    <TableHead>{t("common.name")}</TableHead>
                    <TableHead>{t("import.colType")}</TableHead>
                    <TableHead>{t("import.goesInto")}</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {result.items.map((item) => (
                    <TableRow key={item.line}>
                      <TableCell>{item.number}</TableCell>
                      <TableCell>{item.name}</TableCell>
                      <TableCell>{item.itemType && t(item.itemType === "assembly" ? "itemType.assembly" : "itemType.part")}</TableCell>
                      <TableCell>{item.parents.map((p) => `${p.number} × ${p.quantity}`).join(", ") || "—"}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
              {count > result.items.length && <Hint>{t("import.more", { count: count - result.items.length })}</Hint>}
            </div>
          )}
        </div>
      )}
    </div>
  )
}

function Issues({ title, issues, total, strong }: { title: string; issues: ImportIssue[]; total: number; strong?: boolean }) {
  const { t } = useLanguage()
  if (total === 0) return null

  function columnName(column: string | null): string {
    if (!column) return ""
    return COLUMN_LABELS[column] ? t(COLUMN_LABELS[column]) : propertyLabel(column, t)
  }

  return (
    <details open={strong}>
      <summary className={`cursor-pointer text-sm ${strong ? "text-destructive" : "text-muted-foreground"}`}>{title}</summary>
      <ul className="mt-1 flex max-h-72 flex-col gap-0.5 overflow-y-auto text-[12.5px]">
        {issues.map((issue, i) => (
          <li key={i}>
            <span className="text-muted-foreground">{t("import.line", { line: issue.line })}</span>{" "}
            {t(`import.issue.${issue.code}`, { column: columnName(issue.column), value: issue.value ?? "" })}
          </li>
        ))}
        {total > issues.length && <li className="text-muted-foreground">{t("import.more", { count: total - issues.length })}</li>}
      </ul>
    </details>
  )
}

export { ImportSettingsView }
