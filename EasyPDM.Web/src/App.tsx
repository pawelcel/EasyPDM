import { useEffect, useState } from "react"
import { KeyRound } from "lucide-react"

import { cn } from "@/lib/utils"
import type { CurrentUser } from "@/api/types"
import { AppSidebar } from "@/components/app-sidebar"
import { DownloadCheck } from "@/components/download-check"
import { PhoneMenu } from "@/components/phone-menu"
import { Button } from "@/components/ui/button"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { useDebouncedValue } from "@/hooks/use-debounced-value"
import { MyWorkView } from "@/features/my-work/my-work-view"
import { useAuth } from "@/features/auth/use-auth"
import { LoginView } from "@/features/auth/login-view"
import { NewProjectDialog } from "@/features/projects/new-project-dialog"
import { ProjectSelect } from "@/features/projects/project-select"
import { useProjects } from "@/features/projects/use-projects"
import { AddNodeDialog } from "@/features/items/add-node-dialog"
import { ItemList } from "@/features/items/item-list"
import { ChangePasswordDialog } from "@/features/auth/change-password-dialog"
import { DeviceLoginDialog } from "@/features/auth/device-login-dialog"
import { ProblemCountsProvider } from "@/features/items/problem-counts"
import { PendingDrawingTicketBanner } from "@/features/items/pending-drawing-ticket-banner"
import { PendingTicketBanner } from "@/features/items/pending-ticket-banner"
import { TransferProgressPanel } from "@/features/transfer/transfer-progress-panel"
import { useCadRequests } from "@/features/items/use-cad-requests"
import { useItems } from "@/features/items/use-items"
import { MaterialsView } from "@/features/materials/materials-view"
import { ProcessesView } from "@/features/processes/processes-view"
import { ManufacturersView } from "@/features/manufacturers/manufacturers-view"
import { ClientsView } from "@/features/clients/clients-view"
import { AppearanceSettingsView } from "@/features/settings/appearance-settings-view"
import { AuthorSettingsView } from "@/features/settings/author-settings-view"
import { CompanySettingsView } from "@/features/settings/company-settings-view"
import { CatalogEditableContext } from "@/features/settings/catalog-editable-context"
import { useCatalogReadOnly } from "@/features/settings/use-catalog-read-only"
import { LanguageSettingsView } from "@/features/settings/language-settings-view"
import { LogsView } from "@/features/settings/logs-view"
import { MyProjectsView } from "@/features/settings/my-projects-view"
import { SettingsSectionSelect, SettingsSidebar } from "@/features/settings/settings-sidebar"
import { NamingSettingsView } from "@/features/settings/naming-settings-view"
import { NotificationSettingsView } from "@/features/settings/notification-settings-view"
import { NotificationBell } from "@/features/notifications/notification-bell"
import { StorageSettingsView } from "@/features/settings/storage-settings-view"
import { SupportSettingsView } from "@/features/settings/support-settings-view"
import { TagsSettingsView } from "@/features/settings/tags-settings-view"
import { MilestonesSettingsView } from "@/features/settings/milestones-settings-view"
import { RecycleBinSettingsView } from "@/features/settings/recycle-bin-settings-view"
import { ImportSettingsView } from "@/features/settings/import-settings-view"
import { BomSettingsView } from "@/features/settings/bom-settings-view"
import { TagFilterSelect } from "@/features/tags/tag-filter-select"
import { useTags } from "@/features/tags/use-tags"
import { ProjectTreeView } from "@/features/tree/project-tree-view"
import { UsersView } from "@/features/users/users-view"
import { WelcomeView } from "@/features/welcome/welcome-view"
import { LanguageSelect } from "@/i18n/language-select"
import { useLanguage } from "@/i18n/use-language"
import { warnAboutUnsavedChanges } from "@/lib/unsaved-changes"
import { APP_VERSION } from "@/version"
import { useReconnected } from "@/hooks/use-reconnected"
import { forgetDrafts } from "@/hooks/use-draft"

type View = "welcome" | "myWork" | "projects" | "database" | "materials" | "processes" | "manufacturers" | "clients" | "settings"

const VIEWS: View[] = ["welcome", "myWork", "projects", "database", "materials", "processes", "manufacturers", "clients", "settings"]

// Nawigacja żyje wyłącznie w stanie Reacta -- bez tego F5 zawsze zerowałoby użytkownika
// do ekranu powitalnego. Odczytujemy początkowy widok/projekt/sekcję ustawień z query
// stringa (ścieżka strony się nie zmienia, więc nie trzeba nic ruszać w serwowaniu SPA),
// a efekt niżej trzyma URL zsynchronizowany przy każdej zmianie.
// "?item=<id>" opens that item in the whole-database view, the way a notification does -- the
// link the CAD add-ons use for "Open in browser"; with "&report=1" the report form opens on it
// too (their "Report a problem"). Read once at start, so it survives the login screen. The URL sync
// below keeps the open item in the address, so a reload opens it again; with "view=projects" and a
// project it is opened in that project's tree.
function readUrlState() {
  const params = new URLSearchParams(window.location.search)
  const view = params.get("view")
  const itemId = params.get("item")
  const inProject = view === "projects" && !!params.get("projectId")
  return {
    view: itemId && !inProject ? ("database" as View) : VIEWS.includes(view as View) ? (view as View) : "welcome",
    itemId,
    reportItemId: itemId && params.get("report") === "1" ? itemId : null,
    projectId: params.get("projectId") ?? "",
    settingsSection: params.get("section") ?? "users",
  }
}

// Everything that asks the server for data is below the login: before it, each request would only
// be refused.
function App() {
  const { user, loading, refetch, logout } = useAuth()
  if (loading) return null
  if (!user) return <LoginView onLoggedIn={refetch} />
  return (
    <Workspace
      key={user.id}
      user={user}
      logout={() => {
        forgetDrafts() // of whoever logs in next they are not
        void logout()
      }}
    />
  )
}

function Workspace({ user, logout }: { user: CurrentUser; logout: () => void }) {
  const { t } = useLanguage()
  const { refetch: refetchUser } = useAuth()
  const [changingPassword, setChangingPassword] = useState(false)

  // Podejmuje prośby, które makro CAD zostawia na serwerze zamiast otwierać nową kartę na
  // każdy komponent złożenia — zob. use-cad-requests.ts. Tu, a nie w PendingTicketBanner,
  // bo ma działać niezależnie od tego, czy jakikolwiek bilet akurat czeka.
  useCadRequests()
  const [initialUrlState] = useState(readUrlState)
  const [view, setView] = useState<View>(initialUrlState.view)
  const [settingsSection, setSettingsSection] = useState(initialUrlState.settingsSection)
  const [projectId, setProjectId] = useState(initialUrlState.projectId)
  const [selectedTags, setSelectedTags] = useState<string[]>([])
  const [search, setSearch] = useState("")
  const [treeRefreshKey, setTreeRefreshKey] = useState(0)
  const debouncedSearch = useDebouncedValue(search, 300)
  // Cel nawigacji z dzwonka powiadomień do konkretnego elementu w "Cała baza" — ItemList
  // konsumuje to raz (zob. jego własny useEffect) i zgłasza zużycie przez
  // onPendingItemSelectionConsumed, żeby nie zaznaczać tego samego elementu w kółko.
  const [pendingItemSelection, setPendingItemSelection] = useState<string | null>(
    initialUrlState.view === "database" ? initialUrlState.itemId : null
  )
  const [reportItemId, setReportItemId] = useState<string | null>(initialUrlState.reportItemId)
  const [pendingProjectItem, setPendingProjectItem] = useState<string | null>(
    initialUrlState.view === "projects" ? initialUrlState.itemId : null
  )
  // The item whose details the current view shows, reported by the view itself.
  const [shownItemId, setShownItemId] = useState<string | null>(null)

  const { projects, refetch: refetchProjects } = useProjects()
  const { tags: allTags, refetch: refetchTags } = useTags()
  const {
    items,
    truncated: itemsTruncated,
    loading,
    error,
    refetch: refetchItems,
  } = useItems({ search: debouncedSearch, tags: selectedTags })

  const selectedProject = projects.find((p) => p.id === projectId) ?? null
  const isAdmin = user.role === "admin"
  const catalogsReadOnly = useCatalogReadOnly(isAdmin)

  // Wejście w "Całą bazę" odświeża listę elementów. useItems wisi na poziomie App, a nie w
  // samym widoku — przełączenie widoku go nie przemontowuje, więc bez tego lista pokazuje
  // stan sprzed zmian zrobionych gdzie indziej (np. usunięcia elementów w drzewie projektu)
  // dopóki ktoś nie kliknie "Odśwież". Zgłoszone z praktyki.
  //
  // Po wejściu w widok, nie po każdej zmianie czegokolwiek: to jedno zapytanie w momencie,
  // w którym ktoś i tak czeka na pokazanie listy.
  useEffect(() => {
    if (view === "database") refetchItems()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [view])

  // "Użytkownicy"/"Magazyn plików" są dostępne tylko dla admina, ale każdy może wejść w
  // Ustawienia (Wygląd/Język) — gdyby zwykły użytkownik trafił tu z domyślnym
  // settingsSection="users", zamiast tego lądował na ekranie "Brak uprawnień".
  useEffect(() => {
    if (
      !isAdmin &&
      (settingsSection === "users" ||
        settingsSection === "storage" ||
        settingsSection === "logs" ||
        settingsSection === "naming" ||
        settingsSection === "tags" ||
        settingsSection === "milestones" ||
        settingsSection === "recycleBin" ||
        settingsSection === "bom" ||
        settingsSection === "import" ||
        settingsSection === "company")
    ) {
      setSettingsSection("appearance")
    }
  }, [isAdmin, settingsSection])

  useEffect(() => warnAboutUnsavedChanges(), [])
  useReconnected(() => Promise.all([refetchProjects(), refetchItems(), refetchTags()]))

  // An item still waiting for its view to load counts as shown, or a reload in that moment loses it.
  const urlItemId =
    view === "database"
      ? (pendingItemSelection ?? shownItemId)
      : view === "projects"
        ? (pendingProjectItem ?? shownItemId)
        : null
  useEffect(() => {
    const params = new URLSearchParams()
    params.set("view", view)
    if (view === "projects" && projectId) params.set("projectId", projectId)
    if (view === "settings") params.set("section", settingsSection)
    if (urlItemId) params.set("item", urlItemId)
    const query = params.toString()
    // The state stays: usePhoneDetails marks its history entry there.
    window.history.replaceState(window.history.state, "", query ? `?${query}` : window.location.pathname)
  }, [view, projectId, settingsSection, urlItemId])

  async function refreshAfterMutation() {
    await refetchProjects()
    await refetchItems()
    setTreeRefreshKey((k) => k + 1)
  }

  function navigateToProject(id: string) {
    setProjectId(id)
    setView("projects")
  }

  // "My work" opens an assembly inside its project, not in the whole database.
  function navigateToProjectItem(projectId: string, itemId: string) {
    setProjectId(projectId)
    setPendingProjectItem(itemId)
    setView("projects")
  }

  function navigateToItem(id: string) {
    setView("database")
    setPendingItemSelection(id)
  }

  const userLabel = `${user.displayName} (${t(user.role === "admin" ? "app.role.admin" : "app.role.user")})`
  // On a phone the toolbars belong to the list and leave the screen together with it.
  const toolbarClass =
    "flex flex-wrap gap-2.5 max-md:mt-2.5 max-md:gap-2 max-md:group-has-[[data-phone-details]]/app:hidden"

  return (
    <ProblemCountsProvider>
    <div className="group/app flex h-dvh overflow-hidden bg-background text-foreground">
      <AppSidebar activeId={view} onSelect={(id) => setView(id as View)} />

      {view === "settings" && (
        <SettingsSidebar
          activeId={settingsSection}
          isAdmin={isAdmin}
          myLabel={user.displayName}
          onSelect={setSettingsSection}
        />
      )}

      <div className="flex min-w-0 flex-1 flex-col overflow-hidden">
        <header className="border-b bg-background px-3 py-2.5 md:px-8 md:py-5">
          <div className="flex items-center justify-between md:mb-3.5">
            <div className="flex items-baseline gap-1.5 max-md:items-center">
              <PhoneMenu
                activeId={view}
                userLabel={userLabel}
                onSelect={(id) => setView(id as View)}
                onChangePassword={() => setChangingPassword(true)}
                onLogout={logout}
              />
              <button
                type="button"
                onClick={() => setView("welcome")}
                className="text-xl font-semibold tracking-tight hover:text-primary"
              >
                easyPDM
              </button>
              <span className="text-[12.5px] text-muted-foreground/60">v{APP_VERSION}</span>
            </div>
            <div className="flex items-center gap-2.5 text-[13px] text-muted-foreground">
              <span className="max-md:hidden">{userLabel}</span>
              <NotificationBell
                onNavigateToItem={navigateToItem}
                onNavigateToProject={navigateToProject}
                onNavigateToSettings={() => {
                  setView("settings")
                  setSettingsSection("storage")
                }}
              />
              <LanguageSelect className="w-24 max-md:hidden" />
              <Button
                size="icon-sm"
                variant="ghost"
                className="max-md:hidden"
                aria-label={t("security.changePassword")}
                title={t("security.changePassword")}
                onClick={() => setChangingPassword(true)}
              >
                <KeyRound className="size-4" />
              </Button>
              <Button size="sm" variant="outline" className="max-md:hidden" onClick={logout}>
                {t("app.logout")}
              </Button>
            </div>
          </div>

          <PendingTicketBanner />
          <PendingDrawingTicketBanner />
          <DeviceLoginDialog />
          {changingPassword && (
            <ChangePasswordDialog onClose={() => setChangingPassword(false)} onChanged={refetchUser} />
          )}
          <DownloadCheck />
          <TransferProgressPanel />

          {view === "settings" && (
            <div className="mt-2.5 md:hidden">
              <SettingsSectionSelect
                activeId={settingsSection}
                isAdmin={isAdmin}
                myLabel={user.displayName}
                onSelect={setSettingsSection}
              />
            </div>
          )}

          {view === "projects" && (
            <div className={toolbarClass}>
              <ProjectSelect projects={projects} value={projectId} onChange={setProjectId} />
              {isAdmin && (
                <NewProjectDialog
                  onCreated={async (project) => {
                    setProjectId(project.id)
                    await refreshAfterMutation()
                  }}
                />
              )}
              {selectedProject && (
                <AddNodeDialog
                  trigger={<Button>{t("addNode.triggerButton")}</Button>}
                  projectId={selectedProject.id}
                  parentId={null}
                  parentType={null}
                  onCreated={refreshAfterMutation}
                />
              )}
              <Button
                variant="outline"
                onClick={() => {
                  refetchProjects()
                  setTreeRefreshKey((k) => k + 1)
                }}
              >
                {t("common.refresh")}
              </Button>
            </div>
          )}

          {view === "database" && (
            <div className={toolbarClass}>
              <Input
                data-search
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                placeholder={t("app.searchPlaceholder")}
                className="min-w-52 flex-1"
              />
              <TagFilterSelect tags={allTags} value={selectedTags} onChange={setSelectedTags} />
              <Button
                variant="outline"
                onClick={() => {
                  refetchTags()
                  refetchItems()
                }}
              >
                {t("common.refresh")}
              </Button>
            </div>
          )}
        </header>

        <main
          className={cn(
            "min-h-0 flex-1 px-3 py-3 md:px-8 md:py-6",
            // Widoki Projektu i Całej bazy mają WŁASNY, dwukolumnowy scroll (lista/drzewo i
            // panel elementu przewijają się niezależnie, zob. ProjectTreeView/ItemList) —
            // reszta widoków przewija się normalnie, jako jeden, wspólny obszar.
            view === "projects" || view === "database" ? "overflow-hidden" : "overflow-y-auto"
          )}
        >
          {user?.defaultPassword && (
            <div role="alert" className="mb-5 flex flex-wrap items-center gap-3 rounded-lg border border-destructive/50 bg-destructive/10 px-4 py-3 text-sm">
              <span className="font-medium">{t("security.defaultPassword")}</span>
              <Button
                size="sm"
                variant="outline"
                onClick={() => setChangingPassword(true)}
              >
                {t("security.changePassword")}
              </Button>
            </div>
          )}

          {view === "welcome" && <WelcomeView onNavigate={setView} />}

          {view === "projects" &&
            (selectedProject ? (
              <ProjectTreeView
                key={`${selectedProject.id}-${treeRefreshKey}`}
                project={selectedProject}
                isAdmin={isAdmin}
                allTags={allTags}
                onTagsRefetch={refetchTags}
                onProjectUpdated={refetchProjects}
                onProjectDeleted={async () => {
                  setProjectId("")
                  await refetchProjects()
                }}
                openItemId={pendingProjectItem}
                onOpenItemConsumed={() => setPendingProjectItem(null)}
                onShownItemChange={setShownItemId}
              />
            ) : (
              <Hint>{t("app.selectProjectHint")}</Hint>
            ))}

          {view === "database" && (
            <ItemList
              items={items}
              truncated={itemsTruncated}
              loading={loading}
              error={error}
              projects={projects}
              search={debouncedSearch}
              tags={selectedTags}
              onSearchChange={setSearch}
              onTagsChange={setSelectedTags}
              isAdmin={isAdmin}
              onItemsRefetch={refetchItems}
              allTags={allTags}
              onTagsRefetch={refetchTags}
              onProjectsRefetch={refetchProjects}
              onNavigateToProject={navigateToProject}
              pendingSelectedItemId={pendingItemSelection}
              onPendingSelectedItemIdConsumed={() => setPendingItemSelection(null)}
              onShownItemChange={setShownItemId}
              reportItemId={reportItemId}
              onReportOpened={() => setReportItemId(null)}
            />
          )}

          {catalogsReadOnly &&
            (view === "materials" || view === "processes" || view === "manufacturers" || view === "clients") && (
              <div className="mx-auto mb-3 max-w-3xl">
                <Hint>{t("catalog.readOnlyHint")}</Hint>
              </div>
            )}
          {view === "myWork" && (
            <MyWorkView
              onOpenProject={navigateToProject}
              onOpenItem={navigateToProjectItem}
              onOpenDatabaseItem={navigateToItem}
            />
          )}
          {view === "materials" && <MaterialsView readOnly={catalogsReadOnly} />}
          {view === "processes" && <ProcessesView readOnly={catalogsReadOnly} />}

          {view === "manufacturers" && (
            <CatalogEditableContext.Provider value={!catalogsReadOnly}>
              <ManufacturersView />
            </CatalogEditableContext.Provider>
          )}

          {view === "clients" && (
            <CatalogEditableContext.Provider value={!catalogsReadOnly}>
              <ClientsView onNavigateToProject={navigateToProject} />
            </CatalogEditableContext.Provider>
          )}

          {view === "settings" &&
            settingsSection === "users" &&
            (isAdmin ? <UsersView /> : <Hint>{t("settings.noPermission")}</Hint>)}

          {view === "settings" &&
            settingsSection === "storage" &&
            (isAdmin ? <StorageSettingsView /> : <Hint>{t("settings.noPermission")}</Hint>)}

          {view === "settings" &&
            settingsSection === "logs" &&
            (isAdmin ? <LogsView /> : <Hint>{t("settings.noPermission")}</Hint>)}

          {view === "settings" &&
            settingsSection === "naming" &&
            (isAdmin ? <NamingSettingsView /> : <Hint>{t("settings.noPermission")}</Hint>)}

          {view === "settings" &&
            settingsSection === "company" &&
            (isAdmin ? <CompanySettingsView /> : <Hint>{t("settings.noPermission")}</Hint>)}

          {view === "settings" &&
            settingsSection === "milestones" &&
            (isAdmin ? <MilestonesSettingsView /> : <Hint>{t("settings.noPermission")}</Hint>)}

          {view === "settings" &&
            settingsSection === "recycleBin" &&
            (isAdmin ? <RecycleBinSettingsView /> : <Hint>{t("settings.noPermission")}</Hint>)}

          {view === "settings" &&
            settingsSection === "bom" &&
            (isAdmin ? <BomSettingsView /> : <Hint>{t("settings.noPermission")}</Hint>)}

          {view === "settings" &&
            settingsSection === "import" &&
            (isAdmin ? (
              <ImportSettingsView projects={projects} onImported={refreshAfterMutation} />
            ) : (
              <Hint>{t("settings.noPermission")}</Hint>
            ))}

          {view === "settings" &&
            settingsSection === "tags" &&
            (isAdmin ? (
              <TagsSettingsView
                onTagDeleted={async (name) => {
                  setSelectedTags((current) => current.filter((tag) => tag !== name))
                  await refetchTags()
                  await refetchItems()
                }}
              />
            ) : (
              <Hint>{t("settings.noPermission")}</Hint>
            ))}

          {view === "settings" && settingsSection === "notifications" && (
            <NotificationSettingsView isAdmin={isAdmin} />
          )}

          {view === "settings" && settingsSection === "appearance" && <AppearanceSettingsView />}

          {view === "settings" && settingsSection === "language" && <LanguageSettingsView isAdmin={isAdmin} />}

          {view === "settings" && settingsSection === "author" && <AuthorSettingsView />}

          {view === "settings" && settingsSection === "support" && <SupportSettingsView />}

          {view === "settings" && settingsSection === "myProjects" && (
            <MyProjectsView displayName={user.displayName} projects={projects} />
          )}
        </main>
      </div>
    </div>
    </ProblemCountsProvider>
  )
}

export default App
