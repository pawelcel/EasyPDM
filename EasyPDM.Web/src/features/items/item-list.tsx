import { useEffect, useRef, useState, type CSSProperties } from "react"
import { FilterX, SlidersHorizontal } from "lucide-react"

import { api } from "@/api/client"
import type { Item, Project } from "@/api/types"
import { PhoneBackButton } from "@/components/phone-back-button"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { ResizeHandle } from "@/components/ui/resize-handle"
import { ClientFilterSelect } from "@/features/items/client-filter-select"
import {
  coerceDatabaseFilters,
  matchesKindFilter,
  type DatabaseFilters,
  type KindFilter,
} from "@/features/items/database-filters"
import { DocumentationDialog, ItemDocumentationDialog } from "@/features/items/documentation-dialog"
import { ItemDetailPanel } from "@/features/items/item-detail-panel"
import { ItemRow } from "@/features/items/item-row"
import { ReportProblemButton } from "@/features/items/report-problem-button"
import { PartKindSelect } from "@/features/items/part-kind-select"
import { RecordTypeSelect, type RecordType } from "@/features/items/record-type-select"
import { SavedFiltersBar } from "@/features/items/saved-filters-bar"
import { ManufacturerFilterSelect } from "@/features/manufacturers/manufacturer-filter-select"
import { ProductSubtypeFilterSelect } from "@/features/manufacturers/product-subtype-filter-select"
import { ProductTypeFilterSelect } from "@/features/manufacturers/product-type-filter-select"
import { ProjectDetailPanel } from "@/features/projects/project-detail-panel"
import { ProjectRow } from "@/features/projects/project-row"
import { usePhoneDetails } from "@/hooks/use-phone-details"
import { useResizableWidth } from "@/hooks/use-resizable-width"
import { ITEMS_LIMIT } from "@/features/items/use-items"
import { useLanguage } from "@/i18n/use-language"
import { deleteErrorMessage } from "@/lib/delete-error"
import { useRecycleBinDays } from "@/lib/use-recycle-bin-days"
import { cn } from "@/lib/utils"
import { useReconnected } from "@/hooks/use-reconnected"

type Selection = { kind: "item"; id: string } | { kind: "project"; id: string }

function ItemList({
  items,
  truncated = false,
  loading,
  error,
  projects,
  search,
  tags,
  onSearchChange,
  onTagsChange,
  isAdmin,
  onItemsRefetch,
  allTags,
  onTagsRefetch,
  onProjectsRefetch,
  onNavigateToProject,
  pendingSelectedItemId,
  onPendingSelectedItemIdConsumed,
  onShownItemChange,
  reportItemId,
  onReportOpened,
}: {
  items: Item[]
  // Serwer zwrócił tylko pierwsze ITEMS_LIMIT pasujących — pokazujemy prośbę o zawężenie.
  truncated?: boolean
  loading: boolean
  error: boolean
  projects: Project[]
  search: string
  tags: string[]
  onSearchChange: (value: string) => void
  onTagsChange: (value: string[]) => void
  isAdmin: boolean
  onItemsRefetch: () => void | Promise<void>
  // Every tag in use, suggested when adding a tag to an item.
  allTags: string[]
  onTagsRefetch: () => void | Promise<void>
  onProjectsRefetch: () => void | Promise<void>
  onNavigateToProject: (projectId: string) => void
  // Nawigacja z zewnątrz (np. z dzwonka powiadomień) do konkretnego elementu, niezależnie
  // od aktualnych filtrów/wyszukiwania — zob. useEffect niżej, korzysta z tego samego
  // mechanizmu co "Przejdź" na wierszu BOM-u (handleSelectChild/externalItem).
  pendingSelectedItemId?: string | null
  onPendingSelectedItemIdConsumed?: () => void
  // The item whose details are open, null when none are.
  onShownItemChange?: (id: string | null) => void
  // The item to open the report form on as soon as it is shown ("Report a problem" in CAD).
  reportItemId?: string | null
  onReportOpened?: () => void
}) {
  const { t } = useLanguage()
  const binDays = useRecycleBinDays(isAdmin)
  const [recordType, setRecordType] = useState<RecordType>("all")
  const [partKind, setPartKind] = useState<KindFilter>("all")
  const [manufacturer, setManufacturer] = useState("")
  const [productType, setProductType] = useState("")
  const [productSubtype, setProductSubtype] = useState("")
  // clientId (jako string, jak wymagają wartości <Select>) klienta przypisanego do
  // PROJEKTU elementu/projektu — w odróżnieniu od "rodzaju"/"producenta" to nie jest
  // filtr specyficzny dla Części, więc działa niezależnie od recordType (na projektach
  // i na elementach naraz).
  const [client, setClient] = useState("")
  const [selection, setSelection] = useState<Selection | null>(null)
  // Zapamiętywana per przeglądarka, niezależnie od szerokości drzewa w widoku projektu
  // (features/tree/project-tree-view.tsx) — to inny układ (płaska lista, nie drzewo).
  const { width: listWidth, startResize } = useResizableWidth("easypdm.databaseListWidth", 220, 640, 320)
  const details = usePhoneDetails(!!pendingSelectedItemId)
  // Phone only: the filters take half the screen, so they wait behind a button.
  const [filtersOpen, setFiltersOpen] = useState(false)
  // Element pobrany BEZPOŚREDNIO po ID (przez przycisk "Przejdź" na wierszu BOM-u), z
  // pominięciem aktualnie przefiltrowanej/wyszukanej listy po lewej — cel nawigacji może
  // wcale nie pasować do bieżących filtrów (inny rodzaj/producent/wynik wyszukiwania), więc
  // szukanie go w visibleItems byłoby zawodne (efekt niżej resetujący zaznaczenie przy
  // filtrowaniu i tak wywaliłby je jako "zniknęło z listy"). Ma pierwszeństwo przed
  // selection — czyszczony przy każdym zwykłym kliknięciu w lewej liście.
  const [externalItem, setExternalItem] = useState<Item | null>(null)
  // The item handleSelectChild is still fetching.
  const [openingItemId, setOpeningItemId] = useState<string | null>(pendingSelectedItemId ?? null)
  const [confirmingDeleteId, setConfirmingDeleteId] = useState<string | null>(null)
  const [deletingPending, setDeletingPending] = useState(false)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [confirmingProjectDelete, setConfirmingProjectDelete] = useState(false)
  const [projectDeletingPending, setProjectDeletingPending] = useState(false)
  const [projectDeleteError, setProjectDeleteError] = useState<string | null>(null)
  // Błąd akcji przy zaznaczonym projekcie/elemencie z belki nad listą (duplikuj) — zob.
  // features/tree/project-tree-view.tsx, ta sama belka co w widoku projektu.
  const [itemActionError, setItemActionError] = useState<string | null>(null)
  const [selectedItemChildren, setSelectedItemChildren] = useState<
    { item: Item; quantity: number; position: number }[]
  >([])

  // Licznik żądań — jeśli użytkownik kliknie "Przejdź" na drugim wierszu BOM-u zanim
  // odpowiedź na pierwsze kliknięcie wróci, a odpowiedzi dotrą w innej kolejności niż
  // zostały wysłane, bez tego strażnika panel pokazałby element ze STARSZEGO kliknięcia
  // zamiast tego, na który użytkownik faktycznie czeka.
  const selectChildRequestId = useRef(0)

  // Choosing something else also calls off an answer still on its way: it would otherwise arrive
  // later and take the panel over from what was chosen since.
  function leaveExternalItem() {
    selectChildRequestId.current++
    setOpeningItemId(null)
    setExternalItem(null)
  }

  async function handleSelectChild(childId: string) {
    details.show()
    setSelection(null)
    setOpeningItemId(childId)
    const requestId = ++selectChildRequestId.current
    try {
      const item = await api.getItem(childId)
      if (selectChildRequestId.current === requestId) setExternalItem(item)
    } catch {
      if (selectChildRequestId.current === requestId) setExternalItem(null)
    } finally {
      if (selectChildRequestId.current === requestId) setOpeningItemId(null)
    }
  }

  useEffect(() => {
    if (!pendingSelectedItemId) return
    handleSelectChild(pendingSelectedItemId)
    onPendingSelectedItemIdConsumed?.()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [pendingSelectedItemId])

  // externalItem to zamrożona migawka (pobrana raz przez handleSelectChild), niepowiązana
  // z odświeżeniem listy items — bez tego edycje (zmiana nazwy/statusu/właściwości) na
  // elemencie pokazanym przez "Przejdź" nie byłyby widoczne w panelu, dopóki ktoś nie
  // zaznaczyłby czegoś innego i nie wrócił.
  async function refetchItemsAndExternal() {
    const requestId = selectChildRequestId.current
    await onItemsRefetch()
    if (externalItem && selectChildRequestId.current === requestId) {
      const fresh = await api.getItem(externalItem.id).catch(() => null)
      if (selectChildRequestId.current === requestId) setExternalItem(fresh)
    }
  }

  // The list itself is read again by App.
  useReconnected(async () => {
    const requestId = selectChildRequestId.current
    if (!externalItem) return
    const fresh = await api.getItem(externalItem.id)
    if (selectChildRequestId.current === requestId) setExternalItem(fresh)
  })

  // Filtr "rodzaj" ma sens tylko dla Części/Złożeń, "producent" tylko dla zakupowych, a
  // "typ produktu" tylko w obrębie konkretnego producenta — zmiana filtra wyżej w
  // hierarchii kasuje te niżej, żeby nie został "ukryty" filtr, który dalej coś zawęża,
  // choć jego kontrolka jest już wyszarzona albo w ogóle zniknęła.
  function changeRecordType(next: RecordType) {
    setRecordType(next)
    setPartKind("all")
    setManufacturer("")
    setProductType("")
    setProductSubtype("")
    setSelection(null)
  }

  function changePartKind(next: KindFilter) {
    setPartKind(next)
    setManufacturer("")
    setProductType("")
    setProductSubtype("")
  }

  function changeManufacturer(next: string) {
    setManufacturer(next)
    setProductType("")
    setProductSubtype("")
  }

  function changeProductType(next: string) {
    setProductType(next)
    setProductSubtype("")
  }

  // Wczytanie zapisanego zestawu filtrów ustawia WSZYSTKIE wartości naraz, więc celowo
  // omija powyższe funkcje z kaskadowym resetem (np. changeRecordType zerowałby partKind
  // i manufacturer, które ten sam zapis chce ustawić na coś innego niż "wszystkie").
  function applyFilters(f: DatabaseFilters) {
    onSearchChange(f.search)
    onTagsChange(f.tags)
    setRecordType(f.recordType)
    setPartKind(f.partKind)
    setManufacturer(f.manufacturer)
    setProductType(f.productType)
    setProductSubtype(f.productSubtype)
    setClient(f.client)
    setSelection(null)
  }

  const hasActiveFilters =
    !!search ||
    tags.length > 0 ||
    recordType !== "all" ||
    partKind !== "all" ||
    !!manufacturer ||
    !!productType ||
    !!productSubtype ||
    !!client

  function clearFilters() {
    applyFilters(coerceDatabaseFilters({}))
  }

  async function confirmDeleteCompletely() {
    if (!confirmingDeleteId) return
    setDeletingPending(true)
    setDeleteError(null)
    try {
      await api.deleteItem(confirmingDeleteId)
      setConfirmingDeleteId(null)
      setSelection(null)
      leaveExternalItem()
      details.back()
      await onItemsRefetch()
    } catch (err) {
      setDeleteError(deleteErrorMessage(err, t("item.deleteFailed"), t))
    } finally {
      setDeletingPending(false)
    }
  }

  async function handleDuplicateSelected() {
    if (!selectedItem) return
    setItemActionError(null)
    try {
      const { id: newItemId } = await api.duplicateItem(selectedItem.id)
      await refetchItemsAndExternal()
      leaveExternalItem()
      setSelection({ kind: "item", id: newItemId })
    } catch (err) {
      setItemActionError(err instanceof Error ? err.message : t("item.duplicateFailed"))
    }
  }

  async function confirmProjectDelete() {
    if (!selectedProject) return
    setProjectDeletingPending(true)
    setProjectDeleteError(null)
    try {
      await api.deleteProject(selectedProject.id)
      setConfirmingProjectDelete(false)
      setSelection(null)
      details.back()
      await onProjectsRefetch()
    } catch (err) {
      setProjectDeleteError(err instanceof Error ? err.message : t("project.deleteFailed"))
    } finally {
      setProjectDeletingPending(false)
    }
  }

  // Elementy same nie niosą klienta -- tylko ich PROJEKT (Project.clientId) -- stąd mapa
  // do doczytania klienta elementu po projectId; element bez projektu (projectId=null,
  // zob. elementy bez projektu) nigdy nie pasuje do żadnego wybranego klienta.
  const projectsById = new Map(projects.map((p) => [p.id, p]))

  const visibleProjects =
    recordType === "project"
      ? projects.filter(
          (p) =>
            (!search || p.name.toLowerCase().includes(search.toLowerCase())) &&
            (!client || String(p.clientId) === client)
        )
      : []

  const visibleItems =
    recordType === "project"
      ? []
      : items.filter((item) => {
          if (recordType === "part" && item.itemType !== "part") return false
          if (recordType === "assembly" && item.itemType !== "assembly") return false
          if (recordType === "other" && (item.itemType === "part" || item.itemType === "assembly")) {
            return false
          }
          if (!matchesKindFilter(item, partKind)) return false
          if (manufacturer && item.properties.manufacturer !== manufacturer) return false
          if (productType && item.properties.productType !== productType) return false
          if (productSubtype && item.properties.productSubtype !== productSubtype) return false
          if (client && String(projectsById.get(item.projectId ?? "")?.clientId) !== client) {
            return false
          }
          return true
        })

  const selectedItem =
    externalItem ?? (selection?.kind === "item" ? (visibleItems.find((i) => i.id === selection.id) ?? null) : null)

  // On a phone "back" returns to the list with the item still selected: it is not shown then.
  const shownItemId = details.open ? (openingItemId ?? selectedItem?.id ?? null) : null
  useEffect(() => {
    onShownItemChange?.(shownItemId)
    return () => onShownItemChange?.(null)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [shownItemId])

  // Jeśli zaznaczony rekord zniknie z bieżącej, przefiltrowanej listy (zmiana filtra,
  // odświeżenie, usunięcie) — panel po prawej wraca do stanu "nic nie wybrano".
  useEffect(() => {
    if (!selection) return
    const stillVisible =
      selection.kind === "item"
        ? visibleItems.some((item) => item.id === selection.id)
        : visibleProjects.some((p) => p.id === selection.id)
    if (!stillVisible) setSelection(null)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [visibleItems, visibleProjects])

  // W odróżnieniu od widoku projektu (project-tree-view.tsx), tu nie ma z góry załadowanego
  // całego drzewka relacji — zaznaczony element może być z dowolnego projektu, więc bezpośrednie
  // dzieci (do sekcji BOM/Pliki w ItemDetailPanel) dociągamy osobno, dopiero po zaznaczeniu.
  useEffect(() => {
    if (!selectedItem) {
      setSelectedItemChildren([])
      return
    }
    let cancelled = false
    api
      .getItemChildren(selectedItem.id)
      .then((children) => {
        if (!cancelled) setSelectedItemChildren(children)
      })
      .catch(() => {
        if (!cancelled) setSelectedItemChildren([])
      })
    return () => {
      cancelled = true
    }
    // Zależność po id (nie po całym obiekcie) — visibleItems/selectedItem dostają nową
    // referencję tablicy przy każdym re-renderze; refetch ma sens tylko przy realnej zmianie
    // zaznaczenia, nie przy każdym niepowiązanym re-renderze listy.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedItem?.id])

  if (loading) return <Hint>{t("common.loading")}</Hint>
  if (error) return <Hint>{t("database.loadError")}</Hint>

  const selectedProject =
    selection?.kind === "project" ? (visibleProjects.find((p) => p.id === selection.id) ?? null) : null
  const deletingItem = confirmingDeleteId
    ? (externalItem?.id === confirmingDeleteId ? externalItem : visibleItems.find((i) => i.id === confirmingDeleteId))
    : null

  return (
    <div className="flex h-full flex-col gap-3" data-phone-details={details.open || undefined}>
      <Button
        size="sm"
        variant={hasActiveFilters ? "secondary" : "outline"}
        className={cn("self-start md:hidden", details.open && "hidden")}
        aria-expanded={filtersOpen}
        onClick={() => setFiltersOpen((o) => !o)}
      >
        <SlidersHorizontal className="size-4" />
        {t("filter.toggle")}
      </Button>
      <div className={cn("flex flex-wrap gap-2", (details.open || !filtersOpen) && "max-md:hidden")}>
        <RecordTypeSelect value={recordType} onChange={changeRecordType} />
        <PartKindSelect
          value={partKind}
          onChange={changePartKind}
          disabled={recordType === "project" || recordType === "other"}
        />
        <ManufacturerFilterSelect
          value={manufacturer}
          onChange={changeManufacturer}
          disabled={partKind !== "purchased"}
        />
        {manufacturer && (
          <ProductTypeFilterSelect
            manufacturerName={manufacturer}
            value={productType}
            onChange={changeProductType}
          />
        )}
        {manufacturer && productType && (
          <ProductSubtypeFilterSelect
            manufacturerName={manufacturer}
            productTypeName={productType}
            value={productSubtype}
            onChange={setProductSubtype}
          />
        )}
        <ClientFilterSelect projects={projects} value={client} onChange={setClient} />
        <SavedFiltersBar
          currentFilters={{ search, tags, recordType, partKind, manufacturer, productType, productSubtype, client }}
          onApply={applyFilters}
        />
        <Button
          variant="outline"
          onClick={clearFilters}
          disabled={!hasActiveFilters}
          aria-label={t("filter.clearAllAria")}
          title={t("filter.clearAllAria")}
        >
          <FilterX className="size-4" />
          {t("filter.clearAll")}
        </Button>
      </div>

      {truncated && <Hint>{t("database.truncatedHint", { limit: String(ITEMS_LIMIT) })}</Hint>}

      {/* Belka zawsze widoczna (nie tylko po zaznaczeniu czegoś) — zmieniają się jedynie
          przyciski w środku, żeby układ się nie "przeskakiwał" przy zaznaczaniu/odznaczaniu.
          Akcje dotyczące aktualnie zaznaczonego wiersza (projekt albo element) — wyrównane
          (padding belki, najwyżej połowa jej szerokości; belka rośnie, gdy przyciski się
          zawijają, np. po niemiecku przy powiększeniu 200%) do lewej krawędzi panelu podglądu poniżej
          (listWidth + szerokość ResizeHandle), tak samo jak w widoku projektu (zob.
          features/tree/project-tree-view.tsx). Dawniej renderowane wewnątrz
          ProjectDetailPanel/ItemDetailPanel — stamtąd całkowicie usunięte (hideActions). */}
      <div
        className={cn(
          "flex flex-col gap-1.5 rounded-xl bg-card p-2 ring-1 ring-foreground/10 md:min-h-9 md:py-1 md:pl-[min(var(--details-left),50%)]",
          !details.open && "max-md:hidden"
        )}
        style={{ "--details-left": `${listWidth + 16}px` } as CSSProperties}
      >
        <PhoneBackButton onClick={details.back} />
        {selectedProject && (
          <div className="flex flex-wrap items-center gap-1.5">
            <Button size="sm" variant="outline" onClick={() => onNavigateToProject(selectedProject.id)}>
              {t("project.goToProject")}
            </Button>
            <DocumentationDialog
              trigger={
                <Button size="sm" variant="outline">
                  {t("documentation.button")}
                </Button>
              }
              fetchExtensions={() => api.getProjectDocumentationExtensions(selectedProject.id)}
              fetchUnreleased={() => api.getProjectDocumentationUnreleased(selectedProject.id)}
              buildDownloadUrl={(extensions, _bom, releasedOnly) => api.projectDocumentationUrl(selectedProject.id, extensions, releasedOnly)}
            />
            {isAdmin && (
              <Button
                size="sm"
                variant="destructive"
                onClick={() => {
                  setProjectDeleteError(null)
                  setConfirmingProjectDelete(true)
                }}
              >
                {t("project.deleteButton")}
              </Button>
            )}
          </div>
        )}

        {selectedItem && (
          <div className="flex flex-wrap items-center gap-1.5">
            {(selectedItem.itemType === "part" || selectedItem.itemType === "assembly") && (
              <Button size="sm" variant="outline" onClick={handleDuplicateSelected}>
                {t("item.duplicate")}
              </Button>
            )}
            {(selectedItem.itemType === "part" || selectedItem.itemType === "assembly") && (
              <ItemDocumentationDialog
                item={selectedItem}
                trigger={
                  <Button size="sm" variant="outline">
                    {t("documentation.button")}
                  </Button>
                }
              />
            )}
            <ReportProblemButton
              item={selectedItem}
              openNow={selectedItem.id === reportItemId}
              onOpened={onReportOpened}
            />
            {isAdmin && (
              <Button
                size="sm"
                variant="destructive"
                onClick={() => {
                  setDeleteError(null)
                  setConfirmingDeleteId(selectedItem.id)
                }}
              >
                {t("item.deleteCompletely")}
              </Button>
            )}
          </div>
        )}
      </div>
      <FormError>{itemActionError}</FormError>

      {visibleProjects.length === 0 && visibleItems.length === 0 && !details.open ? (
        <Hint>{t("database.empty")}</Hint>
      ) : (
        <div className="flex min-h-0 flex-1">
          {/* Własny, niezależny scroll tej kolumny (a nie całej strony) — przy dużej bazie
              lista elementów rośnie dowolnie, ale rodzic ma ograniczoną wysokość (h-full na
              korzeniu + overflow-hidden na <main> dla tego widoku, zob. App.tsx). Szerokość
              przeciągalna uchwytem niżej (zob. useResizableWidth). */}
          <div
            className={cn(
              "flex min-h-0 w-full shrink-0 flex-col gap-0.5 overflow-y-auto rounded-xl bg-card p-2 ring-1 ring-foreground/10 md:w-(--list-width)",
              details.open && "max-md:hidden"
            )}
            style={{ "--list-width": `${listWidth}px` } as CSSProperties}
          >
            {visibleProjects.map((project) => (
              <ProjectRow
                key={project.id}
                project={project}
                selected={!externalItem && selection?.kind === "project" && selection.id === project.id}
                onSelect={() => {
                  leaveExternalItem()
                  setSelection({ kind: "project", id: project.id })
                  details.show()
                }}
              />
            ))}
            {visibleItems.map((item) => (
              <ItemRow
                key={item.id}
                item={item}
                projectName={projects.find((p) => p.id === item.projectId)?.name}
                selected={selectedItem?.id === item.id}
                onSelect={() => {
                  leaveExternalItem()
                  setSelection({ kind: "item", id: item.id })
                  details.show()
                }}
              />
            ))}
          </div>

          <ResizeHandle onMouseDown={startResize} />

          <div className={cn("min-h-0 min-w-0 flex-1 overflow-y-auto", !details.open && "max-md:hidden")}>
            {selectedItem ? (
              <ItemDetailPanel
                key={selectedItem.id}
                item={selectedItem}
                projectName={projects.find((p) => p.id === selectedItem.projectId)?.name}
                documentationLanguageId={projects.find((p) => p.id === selectedItem.projectId)?.mainLanguageId}
                documentationLanguageIds={(() => {
                  const project = projects.find((p) => p.id === selectedItem.projectId)
                  return project?.multilingual ? project.languageIds : undefined
                })()}
                childEntries={selectedItemChildren}
                onSelectChild={handleSelectChild}
                onItemsRefetch={refetchItemsAndExternal}
                allTags={allTags}
                onTagsRefetch={onTagsRefetch}
                // Akcje (duplikuj/dokumentacja/usuń całkowicie) renderowane w belce nad
                // listą zamiast tutaj — zob. hideActions.
                hideActions
              />
            ) : selectedProject ? (
              <ProjectDetailPanel
                key={selectedProject.id}
                project={selectedProject}
                isAdmin={isAdmin}
                onUpdated={onProjectsRefetch}
                onDeleted={async () => {
                  setSelection(null)
                  details.back()
                  await onProjectsRefetch()
                }}
                hideActions
              />
            ) : (
              <div className="rounded-xl bg-card p-4 ring-1 ring-foreground/10">
                <Hint>{t("database.selectItemHint")}</Hint>
              </div>
            )}
          </div>
        </div>
      )}

      {deletingItem && (
        <ConfirmDialog
          open
          title={binDays ? t("item.moveToBin") : t("item.deleteCompletely")}
          description={
            binDays
              ? t("item.deleteToBinDescription", { name: deletingItem.fileName, days: binDays })
              : t("item.deleteConfirmDescription", { name: deletingItem.fileName })
          }
          confirmLabel={binDays ? t("item.moveToBin") : t("item.deleteCompletely")}
          variant="destructive"
          onConfirm={confirmDeleteCompletely}
          onCancel={() => setConfirmingDeleteId(null)}
          pending={deletingPending}
          error={deleteError}
        />
      )}

      {confirmingProjectDelete && selectedProject && (
        <ConfirmDialog
          open
          title={t("project.deleteButton")}
          description={t("project.deleteConfirmDescription", {
            name: selectedProject.name,
            count: selectedProject.itemCount,
          })}
          confirmLabel={t("project.deleteButton")}
          variant="destructive"
          onConfirm={confirmProjectDelete}
          onCancel={() => setConfirmingProjectDelete(false)}
          pending={projectDeletingPending}
          error={projectDeleteError}
        />
      )}
    </div>
  )
}

export { ItemList }
