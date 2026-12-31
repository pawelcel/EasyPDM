import { useEffect, useState } from "react"
import { Info } from "lucide-react"

import { api, isOutage } from "@/api/client"
import type { Client, ClientContact, ClientVerificationSummary, Project } from "@/api/types"
import { Button } from "@/components/ui/button"
import {
  Combobox,
  ComboboxContent,
  ComboboxEmpty,
  ComboboxInput,
  ComboboxItem,
  ComboboxList,
} from "@/components/ui/combobox"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { SectionLabel } from "@/components/ui/section-label"
import { useClients } from "@/features/clients/use-clients"
import { CatalogHistoryCard } from "@/features/history/catalog-history"
import { DocumentationDialog } from "@/features/items/documentation-dialog"
import { ClientVerificationOverview } from "@/features/projects/client-verification-overview"
import { ProjectAttachmentsPanel } from "@/features/projects/project-attachments-panel"
import { ContactInfoDialog } from "@/features/projects/contact-info-dialog"
import { ProjectContactsField } from "@/features/projects/project-contacts-field"
import { ProjectMilestonesCard } from "@/features/projects/project-milestones-card"
import { ProjectProgressCard } from "@/features/projects/project-progress-card"
import { ProjectTeamCard } from "@/features/projects/project-team-card"
import { ProjectLanguagesField } from "@/features/projects/project-languages-field"
import { useLanguage } from "@/i18n/use-language"
import { useDraft } from "@/hooks/use-draft"
import { DraftNote } from "@/components/draft-note"

type ProjectForm = {
  name: string
  description: string
  clientId: number | null
  clientName2Id: number | null
  leadContactId: number | null
  closed: boolean
  startDate: string
  endDate: string
}

function formFromProject(project: Project): ProjectForm {
  return {
    name: project.name,
    description: project.description ?? "",
    clientId: project.clientId,
    clientName2Id: project.clientName2Id,
    leadContactId: project.leadContactId,
    closed: project.closed,
    startDate: project.startDate ?? "",
    endDate: project.endDate ?? "",
  }
}

type ClientChoice = Pick<ProjectForm, "clientId" | "clientName2Id" | "leadContactId">
const clientText = ({ clientId, clientName2Id, leadContactId }: ClientChoice) =>
  JSON.stringify({ clientId, clientName2Id, leadContactId })

function contactLabel(contact: ClientContact | undefined): string {
  if (!contact) return ""
  return [contact.firstName, contact.lastName].filter(Boolean).join(" ") || ""
}

function formsEqual(a: ProjectForm, b: ProjectForm): boolean {
  return (
    a.name === b.name &&
    a.description === b.description &&
    a.clientId === b.clientId &&
    a.clientName2Id === b.clientName2Id &&
    a.leadContactId === b.leadContactId &&
    a.closed === b.closed &&
    a.startDate === b.startDate &&
    a.endDate === b.endDate
  )
}

// Etykieta w wyszukiwarce klienta to zawsze sama nazwa główna -- Nazwa 2 (gdy klient ją ma
// i użytkownik chce wskazać konkretną) wybierana jest osobnym Comboboxem niżej.
function clientLabel(client: Client | undefined): string {
  return client?.name ?? ""
}

function ProjectDetailPanel({
  project,
  isAdmin,
  onUpdated,
  onDeleted,
  onNavigateToProject,
  hideActions = false,
  clientVerifications = [],
  onSelectItem,
}: {
  project: Project
  isAdmin: boolean
  onUpdated: () => void | Promise<void>
  onDeleted: () => void | Promise<void>
  onNavigateToProject?: () => void
  // Widok projektu (ProjectTreeView) pokazuje te same akcje w belce nad drzewem
  // (razem z akcjami zaznaczonego elementu) zamiast w tym panelu — tu renderowane są
  // tylko przy wywołaniu z "Cała baza" (item-list.tsx), gdzie osobnej belki nie ma.
  hideActions?: boolean
  // Zestawienie weryfikacji klienta dla całego projektu (ostatni wynik na element).
  // Podawane z widoku projektu, który i tak je pobiera na znaczniki w drzewku.
  clientVerifications?: ClientVerificationSummary[]
  // Skok do elementu w strukturze z wiersza zestawienia; brak = przycisk się nie pokazuje.
  onSelectItem?: (itemId: string) => void
}) {
  const { t, language } = useLanguage()
  const { clients } = useClients("")
  // No separate edit mode; the form follows what the server has. Its fields are saved together, but
  // each has a draft of its own: a colleague's change of one does not touch what was typed into
  // another. The client, its Name 2 and the lead depend on each other and are one.
  const saved = formFromProject(project)
  const draftKey = `project:${project.id}`
  const drafts = {
    name: useDraft(saved.name, `${draftKey}:name`, !isAdmin),
    description: useDraft(saved.description, `${draftKey}:description`, !isAdmin),
    startDate: useDraft(saved.startDate, `${draftKey}:start`, !isAdmin),
    endDate: useDraft(saved.endDate, `${draftKey}:end`, !isAdmin),
    client: useDraft(clientText(saved), `${draftKey}:client`, !isAdmin),
  }
  const form: ProjectForm = {
    ...(JSON.parse(drafts.client.text) as ClientChoice),
    name: drafts.name.text,
    description: drafts.description.text,
    startDate: drafts.startDate.text,
    endDate: drafts.endDate.text,
    closed: saved.closed,
  }
  const textsOf = (f: ProjectForm) => [
    [drafts.name, f.name] as const,
    [drafts.description, f.description] as const,
    [drafts.startDate, f.startDate] as const,
    [drafts.endDate, f.endDate] as const,
    [drafts.client, clientText(f)] as const,
  ]
  const setForm = (next: ProjectForm) => textsOf(next).forEach(([draft, text]) => draft.set(text))
  const name2s = clients.find((c) => c.id === form.clientId)?.name2s ?? []
  const [error, setError] = useState("")
  const [confirmingDelete, setConfirmingDelete] = useState(false)
  const [milestonesVersion, setMilestonesVersion] = useState(0)
  const [deletingPending, setDeletingPending] = useState(false)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [leadContacts, setLeadContacts] = useState<ClientContact[]>([])
  const [showingLeadContact, setShowingLeadContact] = useState(false)
  const selectedLeadContact = leadContacts.find((c) => c.id === form.leadContactId)

  // Prowadzącego wybiera się z kontaktów TEGO klienta -- zarówno jego własnych (name2_id
  // IS NULL), jak i przypisanych do wybranej Nazwy 2 -- ten sam zestaw dwóch zapytań i to
  // samo łączenie po stronie frontu co w ClientName2DetailPanel (własne + odziedziczone).
  useEffect(() => {
    if (!form.clientId) {
      setLeadContacts([])
      return
    }
    let cancelled = false
    async function loadContacts(clientId: number, clientName2Id: number | null) {
      const [client, name2] = await Promise.all([
        api.getClient(clientId),
        clientName2Id ? api.getClientName2(clientId, clientName2Id) : Promise.resolve(null),
      ])
      if (cancelled) return
      setLeadContacts(name2 ? [...client.contacts, ...name2.contacts] : client.contacts)
    }
    loadContacts(form.clientId, form.clientName2Id)
    return () => {
      cancelled = true
    }
  }, [form.clientId, form.clientName2Id])

  // Nazwa/Opis/daty wywołują save() na KAŻDYM blur, niezależnie czy coś w nich faktycznie
  // się zmieniło (np. samo kliknięcie w pole i wyjście bez edycji) — bez tej strażniczej
  // funkcji taki "pusty" zapis wysyła CAŁY, wcześniejszy stan formularza (zob. `next`
  // budowane przez spread `form` w innych onValueChange), który może dogonić i nadpisać
  // W TLE świeższą zmianę zrobioną tuż po (np. wybór Prowadzącego zaraz po kliknięciu z
  // pola Nazwa) — dokładnie ten sam wyścig dwóch równoległych PATCH-ów, co przy przycisku
  // Zamknij/Otwórz projekt niżej, tylko odpalany przez zwykłe przejście fokusu między
  // polami zamiast klikiem w przycisk. Pomijając zapis, gdy formularz nie różni się od
  // ostatniego stanu z serwera, ten "widmowy" PATCH w ogóle nie powstaje.
  function saveIfChanged() {
    if (!formsEqual(form, formFromProject(project))) save(form)
  }

  async function save(next: ProjectForm) {
    if (!next.name.trim()) return
    setError("")
    try {
      await api.updateProject(project.id, {
        name: next.name.trim(),
        description: next.description.trim() || null,
        clientId: next.clientId,
        clientName2Id: next.clientName2Id,
        leadContactId: next.leadContactId,
        closed: next.closed,
        startDate: next.startDate || null,
        endDate: next.endDate || null,
      })
      await onUpdated()
    } catch (err) {
      if (isOutage(err)) textsOf(next).forEach(([draft, text]) => draft.keep(text))
      else {
        textsOf(next).forEach(([draft]) => draft.release())
        setError(err instanceof Error ? err.message : t("project.saveFailed"))
      }
    }
  }

  async function confirmDelete() {
    setDeletingPending(true)
    setDeleteError(null)
    try {
      await api.deleteProject(project.id)
      setConfirmingDelete(false)
      await onDeleted()
    } catch (err) {
      setDeleteError(err instanceof Error ? err.message : t("project.deleteFailed"))
    } finally {
      setDeletingPending(false)
    }
  }

  const created = new Date(project.createdAt).toLocaleString(language)

  return (
    <div className="flex flex-col gap-4">
    <div className={PANEL_CARD}>
      {!hideActions && (
        <div className="mb-3 flex flex-col gap-1.5 border-b pb-3">
          <div className="flex flex-wrap gap-1.5">
            {onNavigateToProject && (
              <Button size="sm" variant="outline" onClick={onNavigateToProject}>
                {t("project.goToProject")}
              </Button>
            )}
            <DocumentationDialog
              trigger={
                <Button size="sm" variant="outline">
                  {t("documentation.button")}
                </Button>
              }
              fetchExtensions={() => api.getProjectDocumentationExtensions(project.id)}
              fetchUnreleased={() => api.getProjectDocumentationUnreleased(project.id)}
              buildDownloadUrl={(extensions, _bom, releasedOnly) => api.projectDocumentationUrl(project.id, extensions, releasedOnly)}
            />
            {isAdmin && (
              <Button
                size="sm"
                variant="destructive"
                onClick={() => {
                  setDeleteError(null)
                  setConfirmingDelete(true)
                }}
              >
                {t("project.deleteButton")}
              </Button>
            )}
          </div>
        </div>
      )}

      <div className="text-[15px] font-semibold">{project.name}</div>
      <div className="text-[12.5px] text-muted-foreground">
        {t("project.subtitle", {
          date: created,
          count: project.itemCount,
          itemWord: t(project.itemCount === 1 ? "project.itemSingular" : "project.itemPlural"),
        })}
      </div>
      {/* Sam przycisk Zamknij/Otwórz projekt mieszka w belce nad drzewem (ProjectTreeView),
          razem z resztą akcji projektu — tu zostaje wyłącznie informacja o stanie. */}
      {form.closed && <Hint>{t("project.closedHint")}</Hint>}

      <SectionLabel>{t("item.properties")}</SectionLabel>
      <div className="flex flex-col gap-2">
        <Label htmlFor="project-name">{t("common.name")}</Label>
        <Input
          id="project-name"
          value={form.name}
          disabled={!isAdmin}
          onChange={(e) => setForm({ ...form, name: e.target.value })}
          onBlur={saveIfChanged}
        />

        <Label htmlFor="project-description">{t("project.description")}</Label>
        {isAdmin ? (
          <Input
            id="project-description"
            value={form.description}
            onChange={(e) => setForm({ ...form, description: e.target.value })}
            onBlur={saveIfChanged}
            placeholder={t("project.noDescription")}
          />
        ) : project.description ? (
          <p className="text-sm whitespace-pre-wrap">{project.description}</p>
        ) : (
          <Hint>{t("project.noDescription")}</Hint>
        )}

        <Label htmlFor="project-client">{t("project.client")}</Label>
        {clients.length > 0 ? (
          <Combobox
            items={clients.map((c) => c.id)}
            value={form.clientId}
            onValueChange={(v) => {
              const next = { ...form, clientId: (v as number | null) ?? null, clientName2Id: null, leadContactId: null }
              setForm(next)
              save(next)
            }}
            itemToStringLabel={(id: number) => clientLabel(clients.find((c) => c.id === id))}
            disabled={!isAdmin}
          >
            <ComboboxInput id="project-client" placeholder={t("part.searchPlaceholder")} showClear />
            <ComboboxContent>
              <ComboboxEmpty>{t("client.noMatchingClients")}</ComboboxEmpty>
              <ComboboxList>
                {(id: number) => (
                  <ComboboxItem key={id} value={id}>
                    {clientLabel(clients.find((c) => c.id === id))}
                  </ComboboxItem>
                )}
              </ComboboxList>
            </ComboboxContent>
          </Combobox>
        ) : (
          <Hint>{t("project.noClientsHint")}</Hint>
        )}
        {!form.clientId && project.client && (
          <Hint>{t("project.legacyClientValue", { value: project.client })}</Hint>
        )}

        <Label htmlFor="project-client-name2">{t("project.clientName2")}</Label>
        <Combobox
          items={name2s.map((n) => n.id)}
          value={form.clientName2Id}
          onValueChange={(v) => {
            const next = { ...form, clientName2Id: (v as number | null) ?? null, leadContactId: null }
            setForm(next)
            save(next)
          }}
          itemToStringLabel={(id: number) => name2s.find((n) => n.id === id)?.name2 ?? ""}
          disabled={!isAdmin || !form.clientId}
        >
          <ComboboxInput
            id="project-client-name2"
            placeholder={t("part.searchPlaceholder")}
            showClear
            disabled={!isAdmin || !form.clientId}
          />
          <ComboboxContent>
            <ComboboxEmpty>{t("project.noMatchingClientName2")}</ComboboxEmpty>
            <ComboboxList>
              {(id: number) => (
                <ComboboxItem key={id} value={id}>
                  {name2s.find((n) => n.id === id)?.name2 ?? ""}
                </ComboboxItem>
              )}
            </ComboboxList>
          </ComboboxContent>
        </Combobox>


        <div className="flex gap-2">
          <div className="flex flex-1 flex-col gap-2">
            <Label htmlFor="project-start-date">{t("project.startDate")}</Label>
            <Input
              id="project-start-date"
              type="date"
              value={form.startDate}
              disabled={!isAdmin}
              onChange={(e) => setForm({ ...form, startDate: e.target.value })}
              onBlur={saveIfChanged}
            />
          </div>
          <div className="flex flex-1 flex-col gap-2">
            <Label htmlFor="project-end-date">{t("project.endDate")}</Label>
            <Input
              id="project-end-date"
              type="date"
              value={form.endDate}
              disabled={!isAdmin}
              onChange={(e) => setForm({ ...form, endDate: e.target.value })}
              onBlur={saveIfChanged}
            />
          </div>
        </div>

        {Object.values(drafts).some((d) => d.unconfirmed) && <DraftNote draft={{ unconfirmed: true }} />}
        {[drafts.name, drafts.description, drafts.startDate, drafts.endDate].map(
          (d, i) => !d.unconfirmed && <DraftNote key={i} draft={d} />
        )}
        <FormError>{error}</FormError>

        <ProjectLanguagesField project={project} isAdmin={isAdmin} onUpdated={onUpdated} />
      </div>

    </div>

      {/* Dokumenty całego zlecenia (oferta / potwierdzenie / pozostałe) -- w osobnej karcie,
          bo to osobna rzecz niż pola projektu, i widoczna dla każdego z dostępem do projektu,
          nie tylko dla administratora edytującego właściwości. */}
      <div className={PANEL_CARD}>
        <ProjectAttachmentsPanel projectId={project.id} />
      </div>

      <div className={PANEL_CARD}>
        <SectionLabel>{t("project.clientPeople")}</SectionLabel>
        <div className="flex flex-col gap-2">
          <Label htmlFor="project-lead-contact">{t("project.leadContact")}</Label>
          {form.clientId && leadContacts.length > 0 ? (
            <div className="flex items-center gap-1.5">
              <div className="flex-1">
                <Combobox
                  items={leadContacts.map((c) => c.id)}
                  value={form.leadContactId}
                  onValueChange={(v) => {
                    const next = { ...form, leadContactId: (v as number | null) ?? null }
                    setForm(next)
                    save(next)
                  }}
                  itemToStringLabel={(id: number) => contactLabel(leadContacts.find((c) => c.id === id))}
                  disabled={!isAdmin}
                >
                  <ComboboxInput id="project-lead-contact" placeholder={t("part.searchPlaceholder")} showClear />
                  <ComboboxContent>
                    <ComboboxEmpty>{t("project.noMatchingLeadContact")}</ComboboxEmpty>
                    <ComboboxList>
                      {(id: number) => (
                        <ComboboxItem key={id} value={id}>
                          {contactLabel(leadContacts.find((c) => c.id === id))}
                        </ComboboxItem>
                      )}
                    </ComboboxList>
                  </ComboboxContent>
                </Combobox>
              </div>
              {selectedLeadContact && (
                <Button
                  type="button"
                  size="icon"
                  variant="outline"
                  aria-label={t("project.leadContactDetailsAria")}
                  onClick={() => setShowingLeadContact(true)}
                >
                  <Info className="size-4" />
                </Button>
              )}
            </div>
          ) : (
            <Hint>{form.clientId ? t("project.noLeadContactsHint") : t("project.leadContactNeedsClientHint")}</Hint>
          )}

          <ProjectContactsField
            projectId={project.id}
            clientId={project.clientId}
            clientName2Id={project.clientName2Id}
            availableContacts={leadContacts}
            isAdmin={isAdmin}
          />

          {showingLeadContact && selectedLeadContact && (
            <ContactInfoDialog contact={selectedLeadContact} onClose={() => setShowingLeadContact(false)} />
          )}
        </div>
      </div>

      <ProjectTeamCard projectId={project.id} isAdmin={isAdmin} />

      <ProjectMilestonesCard projectId={project.id} reloadKey={milestonesVersion} onChanged={() => setMilestonesVersion((v) => v + 1)} />

      <ProjectProgressCard projectId={project.id} reloadKey={milestonesVersion} onSelectItem={onSelectItem} />

      <ClientVerificationOverview summaries={clientVerifications} onSelectItem={onSelectItem} />

      <CatalogHistoryCard path={`projects/${project.id}`} />

      {!hideActions && confirmingDelete && (
        <ConfirmDialog
          open
          title={t("project.deleteButton")}
          description={t("project.deleteConfirmDescription", {
            name: project.name,
            count: project.itemCount,
          })}
          confirmLabel={t("project.deleteButton")}
          variant="destructive"
          onConfirm={confirmDelete}
          onCancel={() => setConfirmingDelete(false)}
          pending={deletingPending}
          error={deleteError}
        />
      )}
    </div>
  )
}

export { ProjectDetailPanel }
