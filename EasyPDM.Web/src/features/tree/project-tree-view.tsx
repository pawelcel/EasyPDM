
import { useEffect, useState, type CSSProperties } from "react"
import { api, ApiError, UsedInApprovedError } from "@/api/client"
import {
  itemDisplayLabel,
  projectLabel,
  STATUS_LABEL_KEYS,
  type ItemStatus,
  type Project,
} from "@/api/types"
import { PhoneBackButton } from "@/components/phone-back-button"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import { FormError } from "@/components/ui/form-error"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { ResizeHandle } from "@/components/ui/resize-handle"
import { AddTagRow } from "@/features/tags/add-tag-row"
import { DocumentationDialog, ItemDocumentationDialog } from "@/features/items/documentation-dialog"
import { ClientVerificationDialog } from "@/features/items/client-verification-dialog"
import { ItemDetailPanel } from "@/features/items/item-detail-panel"
import { useClientVerifications } from "@/features/items/use-client-verifications"
import { ProjectDetailPanel } from "@/features/projects/project-detail-panel"
import { ItemTree } from "@/features/tree/item-tree"
import { ReportProblemButton } from "@/features/items/report-problem-button"
import { useProjectTree } from "@/features/tree/use-project-tree"
import { usePhoneDetails } from "@/hooks/use-phone-details"
import { useResizableWidth } from "@/hooks/use-resizable-width"
import { useLanguage } from "@/i18n/use-language"
import { deleteErrorMessage } from "@/lib/delete-error"
import { useRecycleBinDays } from "@/lib/use-recycle-bin-days"

// parentId: string (zwykłe dziecko) | null (prawdziwy korzeń projektu, bez rodzica) |
// undefined (przeszliśmy tu przyciskiem "Przejdź" na zagłębionym wpisie BOM-u — prawdziwy
// rodzic istnieje, ale to jakieś POD-złożenie, którego tu nie znamy). Rozróżnienie
// null/undefined jest celowe — patrz handleRemoveFromStructure i miejsce, gdzie
// onRemoveFromStructure jest (nie) przekazywane do ItemDetailPanel.
import { cn } from "@/lib/utils"

type Selection = { kind: "project" } | { kind: "item"; id: string; parentId: string | null | undefined }

function ProjectTreeView({
  project,
  isAdmin,
  allTags,
  onTagsRefetch,
  onProjectUpdated,
  onProjectDeleted,
  openItemId,
  onOpenItemConsumed,
  onShownItemChange,
}: {
  project: Project
  isAdmin: boolean
  // Every tag in use, suggested when adding a tag to an item.
  allTags: string[]
  onTagsRefetch: () => void | Promise<void>
  onProjectUpdated: () => void | Promise<void>
  onProjectDeleted: () => void | Promise<void>
  // An item to select on arrival (e.g. an assembly picked in "My work"); consumed once shown.
  openItemId?: string | null
  onOpenItemConsumed?: () => void
  // The item whose details are open, null when none are.
  onShownItemChange?: (id: string | null) => void
}) {
  const { t } = useLanguage()
  const binDays = useRecycleBinDays(isAdmin)
  const tree = useProjectTree(project.id)
  const { clientVerifications, refetchClientVerifications } = useClientVerifications(project.id)
  // Element, dla którego otwarte jest okno weryfikacji klienta (null = zamknięte).
  const [verifyingItemId, setVerifyingItemId] = useState<string | null>(null)
  // Domyślnie zaznaczony jest sam projekt — to teraz pierwsza (i zawsze widoczna) pozycja
  // w strukturze, więc naturalnie jest tym, co widać po wejściu w projekt.
  const [selection, setSelection] = useState<Selection>(
    openItemId ? { kind: "item", id: openItemId, parentId: undefined } : { kind: "project" }
  )
  const details = usePhoneDetails(!!openItemId)
  useEffect(() => {
    if (!openItemId) return
    details.show()
    setSelection({ kind: "item", id: openItemId, parentId: undefined })
    onOpenItemConsumed?.()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [openItemId])
  // On a phone "back" returns to the list with the item still selected: it is not shown then.
  const shownItemId = details.open ? (selection.kind === "item" ? selection.id : null) : null
  useEffect(() => {
    onShownItemChange?.(shownItemId)
    return () => onShownItemChange?.(null)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [shownItemId])
  const [confirmingDelete, setConfirmingDelete] = useState(false)
  const [deletingPending, setDeletingPending] = useState(false)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [confirmingProjectDelete, setConfirmingProjectDelete] = useState(false)
  const [projectDeletingPending, setProjectDeletingPending] = useState(false)
  const [projectDeleteError, setProjectDeleteError] = useState<string | null>(null)
  // Błędy akcji przy zaznaczonym projekcie/elemencie z belki nad drzewem (usuń ze
  // struktury, duplikuj) — osobne od bulkError (akcje masowe) i od formularza projektu.
  const [itemActionError, setItemActionError] = useState<string | null>(null)

  // Zaznaczenie "checkboxami" (do akcji masowych) jest niezależne od "selection" powyżej —
  // to drugie decyduje, co pokazuje panel po prawej, pierwsze służy wyłącznie do wsadowego
  // dodania tagu / zmiany statusu / usunięcia wielu elementów naraz. Checkboxy istnieją w
  // drzewie tylko, gdy "selectionMode" jest włączony — bez świadomego wejścia w ten tryb nie
  // da się nic zaznaczyć (unika przypadkowego zaznaczania przy zwykłym przeglądaniu drzewa).
  const [selectionMode, setSelectionMode] = useState(false)
  const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set())
  // Rodzic wiersza, którym dany element został zaznaczony. Sam identyfikator elementu tu nie
  // wystarcza: ten sam element potrafi wisieć w drzewie w kilku miejscach (jako korzeń projektu
  // i pod złożeniem), a "usuń ze struktury" odpina JEDNO, wskazane miejsce. null = wiersz
  // korzenia projektu, czyli nie ma czego odpinać i gasimy showInTree — dokładnie jak przy
  // pojedynczym elemencie (zob. handleRemoveFromStructure).
  const [selectedParents, setSelectedParents] = useState<Map<string, string | null>>(new Map())
  const [confirmingBulkDelete, setConfirmingBulkDelete] = useState(false)
  const [bulkDeletingPending, setBulkDeletingPending] = useState(false)
  const [bulkError, setBulkError] = useState<string | null>(null)
  // Zapamiętywana per przeglądarka (nie per projekt), żeby użytkownik ustawił ją raz i
  // miał tak samo w każdym projekcie.
  const { width: treeWidth, startResize } = useResizableWidth("easypdm.projectTreeWidth", 220, 640, 320)

  function toggleSelectionMode() {
    setSelectionMode((prev) => {
      const next = !prev
      if (!next) {
        setSelectedIds(new Set())
        setSelectedParents(new Map())
        setBulkError(null)
      }
      return next
    })
  }

  // "Usuń ze struktury" dla elementu z rodzicem odpina WYŁĄCZNIE wskazane miejsce. Projekt
  // odbieramy tylko wtedy, gdy element nie stoi już nigdzie indziej w tym projekcie -- ani
  // jako widoczny korzeń, ani pod innym rodzicem. Wcześniej projekt był odbierany zawsze, a że
  // korzeń pokazuje tylko elementy z tym projektem, element stojący też w korzeniu znikał
  // stamtąd razem z odpinanym miejscem -- wyglądało to jak usunięcie ze wszystkich miejsc
  // naraz (zgłoszone z praktyki). removedEdges/hiddenRoots: miejsca zdjęte już w tym samym
  // wsadzie (akcja masowa), których dane drzewa jeszcze nie znają.
  async function detachFromStructure(
    id: string,
    parentId: string | null,
    removedEdges: Set<string>,
    hiddenRoots: Set<string>
  ) {
    if (!parentId) {
      // Korzeń -- nie ma czego odpiąć, element przestaje być widoczny jako korzeń (rekord
      // i przynależność do projektu zostają).
      await api.setShowInTree(id, false)
      hiddenRoots.add(id)
      return
    }
    await api.removeChild(parentId, id)
    removedEdges.add(`${parentId}:${id}`)
    const item = tree.itemsById.get(id)
    const stillRoot = !!item && item.projectId === project.id && item.showInTree && !hiddenRoots.has(id)
    const stillChild = tree.relations.some(
      (r) => r.childId === id && !removedEdges.has(`${r.parentId}:${id}`)
    )
    if (!stillRoot && !stillChild) {
      // Nigdzie go już nie ma: zamiast pokazywać się w korzeniu bieżącego projektu (zaśmiecałby
      // jego strukturę czymś, co z tym projektem nie ma już nic wspólnego) staje się BEZ
      // PROJEKTU. Nadal w pełni widoczny i znajdywalny przez "Cała baza"; to samo zachowanie
      // co synchronizacja BOM w makrach CAD (zob. sync_stale_children/SyncStaleChildren).
      await api.moveItemToProject(id, null)
    }
  }

  // Jeśli wybrany element zniknął z drzewka (np. go usunięto), wracamy do projektu. Not while the
  // tree is still loading: an item to open on arrival (openItemId) is not in it yet.
  useEffect(() => {
    if (tree.loading) return
    if (selection.kind === "item" && !tree.itemsById.has(selection.id)) {
      setSelection({ kind: "project" })
    }
  }, [selection, tree.itemsById, tree.loading])

  // Analogicznie dla zaznaczenia masowego — elementy usunięte gdzie indziej znikają z Setu.
  useEffect(() => {
    setSelectedIds((prev) => {
      const next = new Set([...prev].filter((id) => tree.itemsById.has(id)))
      return next.size === prev.size ? prev : next
    })
    setSelectedParents((prev) => {
      const next = new Map([...prev].filter(([id]) => tree.itemsById.has(id)))
      return next.size === prev.size ? prev : next
    })
  }, [tree.itemsById])

  const selectedItem = selection.kind === "item" ? tree.itemsById.get(selection.id) : undefined
  const verifyingItem = verifyingItemId ? tree.itemsById.get(verifyingItemId) : undefined
  // Opened by a link, a reload or "My work", the item comes without its parent. When it stands in
  // one place only, that is the one meant.
  const selectedItemParentId = (() => {
    if (selection.kind !== "item") return null
    if (selection.parentId !== undefined || !selectedItem) return selection.parentId
    const places = [
      ...(tree.roots.some((r) => r.id === selection.id) ? [null] : []),
      ...tree.relations.filter((r) => r.childId === selection.id).map((r) => r.parentId),
    ]
    return places.length === 1 ? places[0] : undefined
  })()
  const selectedForBulk = [...selectedIds].map((id) => tree.itemsById.get(id)).filter((i) => i != null)
  // Elementy "Wydane" są celowo wykluczone z masowej zmiany statusu — pojedyncza zmiana z
  // "Wydany" podnosi rewizję i normalnie wymaga potwierdzenia (z opcjonalnym komentarzem do
  // rewizji); w trybie masowym nie ma jak tego potwierdzić, więc taka zmiana jest tu zablokowana.
  const eligibleForStatus = selectedForBulk.some(
    (i) => (i.itemType === "part" || i.itemType === "assembly") && i.status !== "wydany"
  )

  // Ctrl+klik w wiersz drzewa. Włącza tryb zaznaczania sam, bo inaczej pierwszy taki klik
  // zaznaczałby coś, czego nie widać: checkboxy i belka akcji pojawiają się dopiero w tym
  // trybie. Wyłączyć go nadal można przyciskiem, co od razu czyści zaznaczenie.
  function toggleSelectFromRow(id: string, parentId: string | null) {
    setSelectionMode(true)
    toggleSelect(id, parentId)
  }

  function toggleSelect(id: string, parentId: string | null) {
    setSelectedParents((prev) => {
      // Stan czytany z samej mapy, nie z selectedIds — obie zmiany idą wtedy z tego samego
      // źródła prawdy i nie da się ich rozjechać dwoma kliknięciami w jednym cyklu.
      const next = new Map(prev)
      if (next.has(id)) next.delete(id)
      else next.set(id, parentId)
      return next
    })
    setSelectedIds((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }

  async function handleRemoveFromStructure() {
    if (selection.kind !== "item") return
    setItemActionError(null)
    try {
      await detachFromStructure(selection.id, selectedItemParentId ?? null, new Set(), new Set())
      setSelection({ kind: "project" })
      details.back()
      await tree.refetch()
    } catch (err) {
      setItemActionError(err instanceof Error ? err.message : t("item.removeFromStructureFailed"))
    }
  }

  async function handleDuplicateSelected() {
    if (!selectedItem) return
    setItemActionError(null)
    try {
      const { id: newItemId } = await api.duplicateItem(
        selectedItem.id,
        selectedItemParentId !== undefined
          ? { parentId: selectedItemParentId, insertAfterOriginal: true }
          : undefined
      )
      await tree.refetch()
      setSelection({ kind: "item", id: newItemId, parentId: selectedItemParentId })
    } catch (err) {
      setItemActionError(err instanceof Error ? err.message : t("item.duplicateFailed"))
    }
  }

  async function confirmDeleteCompletely() {
    if (!selectedItem) return
    setDeletingPending(true)
    setDeleteError(null)
    try {
      await api.deleteItem(selectedItem.id)
      setConfirmingDelete(false)
      setSelection({ kind: "project" })
      details.back()
      await tree.refetch()
    } catch (err) {
      setDeleteError(deleteErrorMessage(err, t("item.deleteFailed"), t))
    } finally {
      setDeletingPending(false)
    }
  }

  // Zamknięcie/otwarcie rusza wyłącznie tę jedną flagę (osobny endpoint), więc nie ma jak
  // nadpisać właściwości, które użytkownik mógł właśnie edytować w panelu obok.
  async function toggleProjectClosed() {
    setItemActionError(null)
    try {
      await api.setProjectClosed(project.id, !project.closed)
      await onProjectUpdated()
    } catch (err) {
      setItemActionError(err instanceof Error ? err.message : t("project.saveFailed"))
    }
  }

  async function confirmProjectDelete() {
    setProjectDeletingPending(true)
    setProjectDeleteError(null)
    try {
      await api.deleteProject(project.id)
      setConfirmingProjectDelete(false)
      await onProjectDeleted()
    } catch (err) {
      setProjectDeleteError(err instanceof Error ? err.message : t("project.deleteFailed"))
    } finally {
      setProjectDeletingPending(false)
    }
  }

  async function handleBulkAddTag(name: string) {
    for (const id of selectedIds) {
      await api.addTag(id, name)
    }
    await tree.refetch()
    await onTagsRefetch()
  }

  async function handleBulkStatusChange(status: ItemStatus) {
    setBulkError(null)
    let failures = 0
    let skippedReleased = 0
    for (const id of selectedIds) {
      const item = tree.itemsById.get(id)
      if (!item || (item.itemType !== "part" && item.itemType !== "assembly")) continue
      // Zmiana statusu z "Wydany" podnosi rewizję i normalnie wymaga potwierdzenia — w trybie
      // masowym nie ma jak go zebrać, więc takie elementy są pomijane, nie tylko wysyłane
      // "na ślepo" do backendu.
      if (item.status === "wydany") {
        skippedReleased++
        continue
      }
      try {
        await api.setStatus(id, status)
      } catch {
        failures++
      }
    }
    const messages = [
      skippedReleased > 0 ? t("bulk.statusChangeSkippedReleased", { count: skippedReleased }) : null,
      failures > 0 ? t("bulk.statusChangeFailed", { count: failures }) : null,
    ].filter((m) => m !== null)
    setBulkError(messages.length > 0 ? messages.join(" ") : null)
    await tree.refetch()
  }

  // Masowe "usuń ze struktury" — dla każdego zaznaczenia dokładnie to samo, co robi
  // handleRemoveFromStructure dla pojedynczego elementu, z rodzicem tego wiersza, którym
  // element został zaznaczony. Bez okna potwierdzenia, tak samo jak przy pojedynczym: nic nie
  // ginie, rekordy zostają i nadal są znajdywalne w "Całej bazie".
  //
  // Pętla leci do końca nawet, gdy któryś element zawiedzie: zatrzymanie się na pierwszym
  // błędzie zostawiłoby zaznaczenie odpięte w połowie, bez powiedzenia których dotyczy.
  async function handleBulkRemoveFromStructure() {
    setBulkError(null)
    let failures = 0
    const removedEdges = new Set<string>()
    const hiddenRoots = new Set<string>()
    for (const id of selectedIds) {
      const parentId = selectedParents.get(id) ?? null
      try {
        await detachFromStructure(id, parentId, removedEdges, hiddenRoots)
      } catch {
        failures += 1
      }
    }
    // Podgląd po prawej wraca na projekt, jeśli pokazywał któryś z odpiętych elementów —
    // tak samo jak przy pojedynczym odpięciu. Inaczej zostaje otwarty na elemencie, którego
    // w tym drzewie już nie ma, razem z jego akcjami (wyłapane zrzutem ekranu w teście).
    // Sprzątanie "zniknął z drzewa" tego nie łapie: rekord dalej istnieje, tylko bez projektu.
    if (selection.kind === "item" && selectedIds.has(selection.id)) {
      setSelection({ kind: "project" })
    }
    setSelectedIds(new Set())
    setSelectedParents(new Map())
    if (failures > 0) setBulkError(t("bulk.removeFromStructureFailed", { count: failures }))
    await tree.refetch()
  }

  async function confirmBulkDelete() {
    setBulkDeletingPending(true)
    setBulkError(null)
    try {
      // A component is refused while an approved assembly uses it. That one may be selected too, so
      // the refused ones are tried again after the others, as long as that gets any further.
      let left = [...selectedIds]
      while (left.length > 0) {
        const refused: string[] = []
        let reason: unknown
        for (const id of left) {
          try {
            await api.deleteItem(id)
          } catch (err) {
            // Gone together with the assembly or folder it was in.
            if (err instanceof ApiError && err.status === 404) continue
            if (!(err instanceof UsedInApprovedError)) throw err
            refused.push(id)
            reason = err
          }
        }
        if (refused.length === left.length) throw reason
        left = refused
      }
      setConfirmingBulkDelete(false)
      setSelectedIds(new Set())
      setSelectedParents(new Map())
    } catch (err) {
      // Elementy usunięte PRZED tym, który zawiódł, zostają usunięte — tree.refetch()
      // poniżej (w finally) zsynchronizuje listę, a okno zostaje otwarte z komunikatem
      // zamiast cicho "zawiesić się" bez żadnej informacji i bez odświeżenia.
      setBulkError(deleteErrorMessage(err, t("bulk.deleteFailed"), t))
    } finally {
      setBulkDeletingPending(false)
      await tree.refetch()
    }
  }

  return (
    <div className="flex h-full flex-col gap-3" data-phone-details={details.open || undefined}>
      <div
        className={cn(
          "flex flex-wrap items-center gap-2 rounded-xl bg-card p-2 ring-1 ring-foreground/10",
          selectedIds.size === 0 && "md:flex-nowrap md:items-start"
        )}
      >
        {details.open && <PhoneBackButton onClick={details.back} />}
        <div
          className={cn(
            "shrink-0",
            selectedIds.size === 0 && "md:w-[min(var(--tree-width),50%)] md:min-w-fit",
            details.open && "max-md:hidden"
          )}
          style={{ "--tree-width": `${treeWidth}px` } as CSSProperties}
        >
          <Button size="sm" variant={selectionMode ? "default" : "outline"} onClick={toggleSelectionMode}>
            {selectionMode ? t("bulk.disableSelection") : t("bulk.enableSelection")}
          </Button>
        </div>

        {selectionMode && selectedIds.size > 0 && (
          <>
            <span className="px-1 text-[12.5px] text-muted-foreground">
              {t("bulk.selectedCount", { count: selectedIds.size })}
            </span>
            <AddTagRow onAdd={handleBulkAddTag} />
            <Select
              value=""
              onValueChange={(v) => v && handleBulkStatusChange(v as ItemStatus)}
              disabled={!eligibleForStatus}
            >
              <SelectTrigger className="w-40">
                <SelectValue>{() => t("item.statusChangeConfirm")}</SelectValue>
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="w_pracy">{t(STATUS_LABEL_KEYS.w_pracy)}</SelectItem>
                <SelectItem value="sprawdzany">{t(STATUS_LABEL_KEYS.sprawdzany)}</SelectItem>
                <SelectItem value="wydany">{t(STATUS_LABEL_KEYS.wydany)}</SelectItem>
              </SelectContent>
            </Select>
            {/* Odpięcie od struktury jest dostępne dla każdego, tak samo jak przy pojedynczym
                elemencie — usunięcie całkowite zostaje przy administratorze. */}
            <Button size="sm" variant="outline" onClick={handleBulkRemoveFromStructure}>
              {t("bulk.removeFromStructureButton")}
            </Button>
            {isAdmin && (
              <Button
                size="sm"
                variant="destructive"
                onClick={() => {
                  setBulkError(null)
                  setConfirmingBulkDelete(true)
                }}
              >
                {t("bulk.deleteButton")}
              </Button>
            )}
            <Button
              size="sm"
              variant="ghost"
              onClick={() => {
                setSelectedIds(new Set())
                setSelectedParents(new Map())
              }}
            >
              {t("bulk.clearSelection")}
            </Button>
          </>
        )}

        {/* Akcje dotyczące aktualnie zaznaczonego węzła drzewa (projekt albo element) —
            wyrównane do lewej krawędzi panelu podglądu poniżej: przycisk "Zaznacz wiele" zajmuje
            szerokość drzewa (najwyżej połowę belki), a odstęp belki odpowiada ResizeHandle,
            żeby nie mieszać się z przyciskiem "Zaznacz wiele"/akcjami masowymi po lewej,
            a jednocześnie podążały za suwakiem szerokości drzewa. Dawniej renderowane
            wewnątrz ProjectDetailPanel/ItemDetailPanel — stamtąd całkowicie usunięte
            (hideActions).
            W zwykłym układzie, nie absolutnie: belka rośnie, gdy przyciski się zawijają (wąskie
            okno, niemiecki przy powiększeniu 200%), zamiast pozwolić im wyjść poza siebie. */}
        {/* Akcje projektu ustępują zaznaczeniu z tego samego powodu co akcje elementu niżej:
            belka z zaznaczeniem bywa szeroka i obok niej nie ma już miejsca. */}
        {selection.kind === "project" && selectedIds.size === 0 && (
          <div
            className={cn(
              "flex flex-wrap items-center gap-1.5 max-md:w-full md:min-w-0 md:flex-1",
              !details.open && "max-md:hidden"
            )}
          >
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
              <Button size="sm" variant="secondary" onClick={toggleProjectClosed}>
                {project.closed ? t("project.reopenButton") : t("project.closeButton")}
              </Button>
            )}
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

        {/* Akcje pojedynczego elementu ustępują, gdy cokolwiek jest zaznaczone masowo. Bez
            tego obok siebie stały DWA przyciski o tym samym znaczeniu — jeden działający na
            element, na którym stoi podgląd, drugi na całe zaznaczenie — i nie dało się po
            wyglądzie poznać, który jest który (wyłapane testem w przeglądarce). */}
        {selection.kind === "item" && selectedItem && selectedIds.size === 0 && (
          <div
            className={cn(
              "flex flex-wrap items-center gap-1.5 max-md:w-full md:min-w-0 md:flex-1",
              !details.open && "max-md:hidden"
            )}
          >
            {selectedItemParentId !== undefined && (
              <Button size="sm" variant="outline" onClick={handleRemoveFromStructure}>
                {t("item.removeFromStructure")}
              </Button>
            )}
            {(selectedItem.itemType === "part" || selectedItem.itemType === "assembly") && (
              <Button size="sm" variant="outline" onClick={handleDuplicateSelected}>
                {t("item.duplicate")}
              </Button>
            )}
            {/* Weryfikacja klienta dotyczy tego, co klient faktycznie dostał, czyli wersji
                WYDANEJ — dla elementu w pracy/sprawdzanego nie ma jeszcze czego akceptować
                (backend pilnuje tego samego warunku, zob. ClientVerificationEndpoints).
                Przycisk zostaje na belce ZAWSZE (dla Części/Złożeń), tylko wyszarzony —
                znikający przycisk wygląda jak brak takiej funkcji w ogóle, a wyszarzony od
                razu mówi, że jest, tylko jeszcze nie teraz; powód wyjaśnia podpowiedź. */}
            {(selectedItem.itemType === "part" || selectedItem.itemType === "assembly") && (
              <Button
                size="sm"
                variant="outline"
                disabled={selectedItem.status !== "wydany"}
                title={
                  selectedItem.status !== "wydany"
                    ? t("clientVerification.onlyReleasedHint")
                    : undefined
                }
                onClick={() => setVerifyingItemId(selectedItem.id)}
              >
                {t("clientVerification.button")}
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
            <ReportProblemButton item={selectedItem} />
            {isAdmin && (
              <Button
                size="sm"
                variant="destructive"
                onClick={() => {
                  setDeleteError(null)
                  setConfirmingDelete(true)
                }}
              >
                {t("item.deleteCompletely")}
              </Button>
            )}
          </div>
        )}
      </div>
      <FormError>{bulkError}</FormError>
      <FormError>{itemActionError}</FormError>

      <div className="flex min-h-0 flex-1">
        <div
          className={cn(
            "flex min-h-0 w-full shrink-0 flex-col overflow-y-auto rounded-xl bg-card ring-1 ring-foreground/10 md:w-(--tree-width)",
            details.open && "max-md:hidden"
          )}
          style={{ "--tree-width": `${treeWidth}px` } as CSSProperties}
        >
          <ItemTree
            tree={tree}
            projectId={project.id}
            projectName={projectLabel(project)}
            isProjectSelected={selection.kind === "project"}
            selectedId={selection.kind === "item" ? selection.id : null}
            onSelect={(id, parentId) => {
              setSelection({ kind: "item", id, parentId })
              details.show()
            }}
            onSelectProject={() => {
              setSelection({ kind: "project" })
              details.show()
            }}
            selectionMode={selectionMode}
            selectedIds={selectedIds}
            onToggleSelect={toggleSelectFromRow}
            onError={setItemActionError}
            onRemoveFromStructure={(id, parentId) => detachFromStructure(id, parentId, new Set(), new Set())}
            clientVerifications={clientVerifications}
          />
        </div>

        <ResizeHandle onMouseDown={startResize} />

        <div className={cn("min-h-0 min-w-0 flex-1 overflow-y-auto", !details.open && "max-md:hidden")}>
          {selectedItem ? (
            <ItemDetailPanel
              key={selectedItem.id}
              item={selectedItem}
              projectName={project.name}
              documentationLanguageId={project.mainLanguageId}
              documentationLanguageIds={project.multilingual ? project.languageIds : undefined}
              childEntries={tree.childrenOf(selectedItem.id)}
              onSelectChild={(childId, parentId) => setSelection({ kind: "item", id: childId, parentId })}
              onItemsRefetch={tree.refetch}
              allTags={allTags}
              onTagsRefetch={onTagsRefetch}
              clientVerification={clientVerifications.get(selectedItem.id) ?? null}
              // Akcje (usuń ze struktury/duplikuj/dokumentacja/usuń całkowicie) renderowane
              // w belce nad drzewem zamiast tutaj — zob. hideActions.
              hideActions
            />
          ) : (
            <ProjectDetailPanel
              project={project}
              isAdmin={isAdmin}
              onUpdated={onProjectUpdated}
              onDeleted={onProjectDeleted}
              // Zestawienie weryfikacji dla całego projektu -- te same dane, które zasilają
              // znaczniki w drzewku, więc nie ma drugiego zapytania.
              clientVerifications={[...clientVerifications.values()]}
              onSelectItem={(itemId) => setSelection({ kind: "item", id: itemId, parentId: undefined })}
              hideActions
            />
          )}
        </div>
      </div>

      {verifyingItemId && verifyingItem && (
        <ClientVerificationDialog
          projectId={project.id}
          itemId={verifyingItemId}
          itemLabel={itemDisplayLabel(verifyingItem)}
          open
          onOpenChange={(next) => {
            if (!next) setVerifyingItemId(null)
          }}
          onChanged={refetchClientVerifications}
        />
      )}

      {confirmingDelete && selectedItem && (
        <ConfirmDialog
          open
          title={binDays ? t("item.moveToBin") : t("item.deleteCompletely")}
          description={
            binDays
              ? t("item.deleteToBinDescription", { name: selectedItem.fileName, days: binDays })
              : t("item.deleteConfirmDescription", { name: selectedItem.fileName })
          }
          confirmLabel={binDays ? t("item.moveToBin") : t("item.deleteCompletely")}
          variant="destructive"
          onConfirm={confirmDeleteCompletely}
          onCancel={() => setConfirmingDelete(false)}
          pending={deletingPending}
          error={deleteError}
        />
      )}

      {confirmingProjectDelete && (
        <ConfirmDialog
          open
          title={t("project.deleteButton")}
          description={t("project.deleteConfirmDescription", {
            name: project.name,
            count: project.itemCount,
          })}
          confirmLabel={t("project.deleteButton")}
          variant="destructive"
          onConfirm={confirmProjectDelete}
          onCancel={() => setConfirmingProjectDelete(false)}
          pending={projectDeletingPending}
          error={projectDeleteError}
        />
      )}

      {confirmingBulkDelete && (
        <ConfirmDialog
          open
          title={t("bulk.deleteButton")}
          description={
            binDays
              ? t("bulk.deleteToBinDescription", { count: selectedIds.size, days: binDays })
              : t("bulk.deleteConfirmDescription", { count: selectedIds.size })
          }
          confirmLabel={binDays ? t("item.moveToBin") : t("bulk.deleteButton")}
          variant="destructive"
          onConfirm={confirmBulkDelete}
          onCancel={() => setConfirmingBulkDelete(false)}
          pending={bulkDeletingPending}
          error={bulkError}
        />
      )}
    </div>
  )
}

export { ProjectTreeView }
