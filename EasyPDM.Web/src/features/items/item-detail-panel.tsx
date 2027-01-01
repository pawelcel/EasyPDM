import { Fragment, useCallback, useEffect, useRef, useState } from "react"
import {
  DndContext,
  DragOverlay,
  PointerSensor,
  closestCenter,
  useSensor,
  useSensors,
  type DragEndEvent,
} from "@dnd-kit/core"
import { SortableContext, arrayMove, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable"
import { CSS } from "@dnd-kit/utilities"
import { ArrowUpRight, Eye, GripVertical, TriangleAlert, Upload } from "lucide-react"

import { api } from "@/api/client"
import {
  bomPositionLabel,
  canEditOwnerLocked,
  fileTypeLabel,
  hasLifecycle,
  isLocked,
  itemDisplayLabel,
  itemTypeLabelKey,
  processLabel,
  readProcessRefs,
  revisionLabel,
  type BomEntry,
  type ClientVerificationSummary,
  type Item,
} from "@/api/types"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { PANEL_CARD } from "@/components/ui/panel-card"
import { SectionLabel } from "@/components/ui/section-label"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { TagPill } from "@/components/ui/tag-pill"
import { AddNodeDialog } from "@/features/items/add-node-dialog"
import { AddTagRow } from "@/features/tags/add-tag-row"
import { AttachmentsPanel } from "@/features/items/attachments-panel"
import { useAuth } from "@/features/auth/use-auth"
import { ItemDocumentationDialog } from "@/features/items/documentation-dialog"
import { DrawingLinksPanel } from "@/features/items/drawing-links-panel"
import { DrawingPropertyForm } from "@/features/items/drawing-property-form"
import { CandidatesPanel } from "@/features/items/candidates-panel"
import { ProblemsPanel } from "@/features/items/problems-panel"
import { useProblemCounts } from "@/features/items/use-problem-counts"
import { ItemHistoryPanel } from "@/features/items/item-history-panel"
import { BomCostLine } from "@/features/items/bom-cost"
import { UsedInPanel } from "@/features/items/used-in-panel"
import { OwnerControl } from "@/features/items/owner-control"
import { PartPropertyForm, PartSummaryFields } from "@/features/items/part-property-form"
import { PropertyEditor } from "@/features/items/property-editor"
import { StatusControl } from "@/features/items/status-control"
import { ItemPreviewBox } from "@/features/preview/item-preview-box"
import { PreviewDialog } from "@/features/preview/preview-dialog"
import { AssemblyAssigneesCard } from "@/features/items/assembly-assignees-card"
import { AssemblyMilestonesCard } from "@/features/items/assembly-milestones-card"
import { DocumentationLanguageProvider } from "@/features/project-languages/documentation-language"
import { useDocumentationLanguageId } from "@/features/project-languages/use-documentation-language-id"
import { useLanguage } from "@/i18n/use-language"
import { useHiddenBomColumns } from "@/lib/use-bom-columns"
import { useOptimisticOrder } from "@/lib/optimistic-order"
import { previewKindOf } from "@/lib/file-preview"
import { useDraft } from "@/hooks/use-draft"
import { DraftNote } from "@/components/draft-note"


// W BOM-ie nie każda Część ma Materiał/Producenta/Numery zamówieniowe (zależy od "rodzaju") —
// brakującą wartość pokazujemy jako "-", zamiast pustej komórki.
// Obróbki (properties.processes) w kolumnie BOM-u po przecinku, z opisem w nawiasie — ta sama
// nazwa bywa kilka razy z różną specyfikacją.
// W głównym języku projektu (zob. DocumentationLanguageProvider), z kopii tłumaczeń w elemencie.
function bomProcessesOrDash(properties: Record<string, unknown>, languageId: number | undefined): string {
  const refs = readProcessRefs(properties.processes)
  return refs.length > 0 ? refs.map((ref) => processLabel(ref, languageId)).join(", ") : "-"
}

function bomPropertyOrDash(properties: Record<string, unknown>, key: string): string {
  const value = properties[key]
  return typeof value === "string" && value.trim() ? value : "-"
}

// Klucze, które dla Złożenia ma już swoje DEDYKOWANE pole w PartPropertyForm wyżej
// (rodzaj — przyciski w PartSummaryFields; producent/seria-typ/podtyp — pola Zakupowego;
// client — pole Klienta rodzaju Klienta) — generyczny PropertyEditor niżej pokazuje
// "resztę" (Masę i dowolne własne klucze), więc
// bez tego filtra te same wartości pokazałyby się DRUGI raz jako zwykłe, wolno edytowalne
// wiersze, myląc redundancją i pozwalając rozjechać je od specjalizowanego pola.
const ASSEMBLY_MANAGED_PROPERTY_KEYS = new Set([
  "rodzaj",
  "manufacturer",
  "productType",
  "productSubtype",
  "client",
  "clientName2",
  // Masa ma własne pole w PartPropertyForm (wspólne dla wszystkich rodzajów) — bez tego
  // wpisu pokazałaby się dwa razy: jako pole i jako surowy klucz w edytorze niżej.
  "mass",
  // Dodatkowe informacje — własne pole przy każdym rodzaju Złożenia, jak przy Części.
  "notes",
  // Tłumaczenia nazwy — własne okno przy polu nazwy.
  "nameTexts",
  // Obróbki — własne pole przy Złożeniu "Wykonywanym"; bez tego wpisu samo wybranie obróbki
  // wywoływało edytor surowych właściwości z listą obiektów jako wartością.
  "processes",
  // Shown as a line of its own; changing it would make a second import create the item again.
  "importedNumber",
])

// A purchased assembly has a price field; on another kind these are somebody's own keys.
const PURCHASED_ASSEMBLY_KEYS = new Set(["price", "currency", "priceType", "priceDate", "priceBy"])

function propertyEditorEntries(item: Item): Record<string, unknown> {
  if (item.itemType !== "assembly") return item.properties
  return Object.fromEntries(
    Object.entries(item.properties).filter(
      ([key]) =>
        !ASSEMBLY_MANAGED_PROPERTY_KEYS.has(key) &&
        !(item.properties.rodzaj === "Zakupowe" && PURCHASED_ASSEMBLY_KEYS.has(key))
    )
  )
}

// Zmiana nazwy Folderu/Pliku — odpowiednik pola nazwy w PartSummaryFields (Część/Złożenie),
// tylko bez rodzaju/materiału/blokad statusu i właściciela (te dotyczą wyłącznie Części i
// Złożeń — isLocked/canEditOwnerLocked zawsze zwracają "odblokowane" dla Folderu/Pliku, bo
// oba pola w bazie są w ich przypadku puste).
function ItemNameField({
  item,
  disabled,
  onChanged,
}: {
  item: Item
  // A drawing has a status and an owner; a folder and a file are always open.
  disabled: boolean
  onChanged: () => void | Promise<void>
}) {
  const { t } = useLanguage()
  const name = useDraft(item.fileName, `name:${item.id}`, disabled)
  const [error, setError] = useState<string | null>(null)

  async function saveName() {
    const trimmed = name.text.trim()
    if (!trimmed || trimmed === item.fileName) {
      name.reset()
      return
    }
    try {
      setError(null)
      await api.renameItem(item.id, trimmed)
      await onChanged()
    } catch (err) {
      if (!name.failed(err)) setError(err instanceof Error ? err.message : t("item.renameFailed"))
    }
  }

  return (
    <div className="flex flex-col gap-1.5">
      {isLocked(item) ? <Hint>{t("part.lockedHint")}</Hint> : disabled && <Hint>{t("item.ownerLockedHint")}</Hint>}
      <Label htmlFor="item-name">{t("common.name")}</Label>
      <Input
        id="item-name"
        value={name.text}
        disabled={disabled}
        aria-invalid={name.unconfirmed || undefined}
        onChange={(e) => name.set(e.target.value)}
        onBlur={saveName}
        onKeyDown={(e) => {
          if (e.key === "Enter") (e.target as HTMLInputElement).blur()
        }}
      />
      <DraftNote draft={name} />
      <FormError>{error}</FormError>
    </div>
  )
}

function ItemDetailPanel({
  item,
  projectName,
  showHeader = true,
  childEntries = [],
  onSelectChild,
  onItemsRefetch,
  allTags,
  onTagsRefetch,
  onRemoveFromStructure,
  onDeleteCompletely,
  onDuplicated,
  duplicateParentId,
  hideActions = false,
  clientVerification = null,
  documentationLanguageId,
  documentationLanguageIds,
}: {
  item: Item
  projectName?: string
  showHeader?: boolean
  childEntries?: { item: Item; quantity: number; position: number }[]
  // parentId przekazywany razem z id — dla bezpośredniego dziecka to zawsze TEN element
  // (poprawny rodzic). Dla zagłębionego wpisu (głębszego niż jeden poziom) to celowo
  // undefined: jego prawdziwy bezpośredni rodzic to jakieś POD-złożenie (nie to złożenie),
  // więc podanie złego parentId zepsułoby "Usuń ze struktury" po przejściu tam (odpięłoby od
  // NIEWŁAŚCIWEGO rodzica albo błędnie schowało jako "korzeń"). undefined ≠ null: null to
  // świadomie stwierdzony PRAWDZIWY korzeń projektu (bez żadnego rodzica), undefined to
  // "rodzic istnieje, ale nieznany tutaj" — z undefined "Usuń ze struktury" się nie pokazuje.
  onSelectChild?: (id: string, parentId: string | null | undefined) => void
  onItemsRefetch: () => void | Promise<void>
  // Every tag in use: suggested in the add-tag field, without the ones this item has.
  allTags: string[]
  onTagsRefetch: () => void | Promise<void>
  onRemoveFromStructure?: () => void | Promise<void>
  onDeleteCompletely?: () => void | Promise<void>
  onDuplicated?: (newItemId: string) => void | Promise<void>
  // Obecność tego pola (nawet gdy null — oryginał jest korzeniem projektu) włącza
  // umieszczenie kopii DOKŁADNIE pod oryginałem, na tym samym poziomie struktury. Brak tego
  // pola (undefined — np. duplikowanie z widoku całej bazy, bez załadowanej struktury/relacji)
  // po prostu dopisuje kopię na koniec listy korzeni projektu.
  duplicateParentId?: string | null
  // Widok projektu (ProjectTreeView) pokazuje te same akcje w belce nad drzewem (razem z
  // akcjami zaznaczonego projektu) zamiast w tym panelu — tu renderowane są tylko przy
  // wywołaniu z "Cała baza" (item-list.tsx), gdzie osobnej belki nie ma.
  hideActions?: boolean
  // Ostatni wynik weryfikacji klienta dla tego elementu W BIEŻĄCYM projekcie. Podawany
  // wyłącznie z widoku projektu -- w "Całej bazie" nie ma kontekstu projektu, więc ta sekcja
  // się tam nie pokazuje (null), zgodnie z zasadą, że weryfikacja nie idzie za elementem.
  clientVerification?: ClientVerificationSummary | null
  // Główny język projektu, w którego kontekście element jest oglądany — w nim pokazują się
  // obróbki (zob. DocumentationLanguageProvider). Brak = domyślny język dokumentacji.
  documentationLanguageId?: number
  // Języki projektu wielojęzycznego — na nie tłumaczy się nazwę; brak = wszystkie języki.
  documentationLanguageIds?: number[]
}) {
  const { t, language } = useLanguage()
  const { user } = useAuth()
  const [actionError, setActionError] = useState<string | null>(null)
  const openProblems = useProblemCounts().counts.get(item.id) ?? 0
  const problemsRef = useRef<HTMLDivElement>(null)
  const canDuplicate =
    (item.itemType === "part" || item.itemType === "assembly") && onDuplicated !== undefined
  const canDownloadDocumentation = hasLifecycle(item)
  // Niezależne od isLocked (status 'w_pracy') — dopóki właściciel ma tego elementu
  // zablokowanego, tylko on może edytować (nawet admin nie omija tego).
  const ownerEditable = user ? canEditOwnerLocked(item, user.id) : true

  // ItemHistoryPanel odświeża się sam tylko przy zmianie itemId (wejście w inny element) —
  // akcje, które dopisują nowy wpis do historii (status, blokada/zwolnienie, właściwości,
  // załączniki), NIE zmieniają itemId, więc same z siebie nie odświeżyłyby panelu historii.
  // Ten licznik przekazywany jest do ItemHistoryPanel jako dodatkowa zależność, żeby po
  // każdej takiej akcji faktycznie doczytał świeże dane zamiast czekać na ponowne zaznaczenie.
  const [historyRefreshSignal, setHistoryRefreshSignal] = useState(0)
  // Picking a candidate brings files and BOM lines that the other cards have to read anew.
  const [acceptedCandidates, setAcceptedCandidates] = useState(0)
  const [assigneesVersion, setAssigneesVersion] = useState(0)
  const hiddenColumns = useHiddenBomColumns()
  const [previewingMainFile, setPreviewingMainFile] = useState(false)
  const [previewingFileId, setPreviewingFileId] = useState<string | null>(null)
  async function refreshAfterAction() {
    setHistoryRefreshSignal((n) => n + 1)
    await onItemsRefetch()
  }

  async function handleDuplicate() {
    setActionError(null)
    try {
      const { id: newItemId } = await api.duplicateItem(
        item.id,
        duplicateParentId !== undefined
          ? { parentId: duplicateParentId, insertAfterOriginal: true }
          : undefined
      )
      await onItemsRefetch()
      await onDuplicated?.(newItemId)
    } catch (err) {
      setActionError(err instanceof Error ? err.message : t("item.duplicateFailed"))
    }
  }

  // onRemoveFromStructure to funkcja przekazana z rodzica (project-tree-view.tsx) — jeśli
  // backend ją odrzuci (np. element/rodzic zablokowany przez innego właściciela), rzuci
  // błąd; łapiemy go tutaj, żeby przycisk nie "milczał" zamiast pokazać komunikat.
  async function handleRemoveFromStructureClick() {
    if (!onRemoveFromStructure) return
    setActionError(null)
    try {
      await onRemoveFromStructure()
    } catch (err) {
      setActionError(err instanceof Error ? err.message : t("item.removeFromStructureFailed"))
    }
  }
  const attachedFiles = childEntries.filter((c) => c.item.itemType === "file").map((c) => c.item)
  const bomOrder = useOptimisticOrder()
  const bomEntries = bomOrder.apply(
    childEntries.filter((c) => c.item.itemType === "part" || c.item.itemType === "assembly"),
    (c) => c.item.id
  )
  const modified = item.modifiedAt ? new Date(item.modifiedAt).toLocaleString(language) : "—"
  const typeLabelKey = itemTypeLabelKey(item)
  const typeLabel = typeLabelKey ? t(typeLabelKey) : fileTypeLabel(item)

  const [bomError, setBomError] = useState<string | null>(null)
  const [activeChildId, setActiveChildId] = useState<string | null>(null)
  const [nestedBom, setNestedBom] = useState<BomEntry[]>([])
  const dragSensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 4 } }))

  // Elementy zagłębione głębiej niż bezpośrednie dziecko (np. część w złożeniu podpiętym
  // pod to złożenie) — bezpośrednie dzieci przychodzą przez childEntries/bomEntries,
  // to dociąga resztę.
  // Counts the refreshes of the structure: a change of the BOM is an entry in the history too.
  const [bomVersion, setBomVersion] = useState(0)
  const refetchNestedBom = useCallback(() => {
    setBomVersion((v) => v + 1)
    api.getBom(item.id).then(setNestedBom).catch(() => setNestedBom([]))
  }, [item.id])

  // Odświeżamy przy wejściu w ten element ORAZ za każdym razem, gdy childEntries się zmienia
  // (nowa referencja tablicy przychodzi po każdym tree.refetch()) — zmiana L.p. bezpośrednich
  // dzieci może przyjść nie tylko z tej tabeli (drag&drop/ręczny wpis tutaj), ale też z
  // przeciągania w drzewku po lewej, dodania/usunięcia elementu gdzie indziej itd. Grupowanie
  // zagłębionych wpisów po path[0] opiera się na aktualnych "position", więc musi nadążać za
  // KAŻDĄ zmianą struktury, nie tylko tą zainicjowaną z poziomu BOM-u.
  useEffect(() => {
    if (item.itemType !== "assembly") return
    refetchNestedBom()
  }, [item.itemType, refetchNestedBom, childEntries])

  // path[0] odpowiada "position" bezpośredniego dziecka, pod którym dany wpis się
  // zagłębia — backend zwraca wiersze już posortowane po path, więc kolejność w każdej
  // grupie jest od razu poprawna (depth-first).
  const nestedByTopPosition = new Map<number, BomEntry[]>()
  for (const entry of nestedBom) {
    const top = entry.path[0]
    const group = nestedByTopPosition.get(top)
    if (group) group.push(entry)
    else nestedByTopPosition.set(top, [entry])
  }

  async function handleBomDragEnd(event: DragEndEvent) {
    setActiveChildId(null)
    const { active, over } = event
    if (!over || active.id === over.id) return

    const ids = bomEntries.map((e) => e.item.id)
    const fromIndex = ids.indexOf(String(active.id))
    const toIndex = ids.indexOf(String(over.id))
    if (fromIndex === -1 || toIndex === -1) return

    const reordered = arrayMove(ids, fromIndex, toIndex)

    setBomError(null)
    try {
      await bomOrder.commit(reordered, () => api.reorderChildren(item.id, reordered), onItemsRefetch)
    } catch (err) {
      setBomError(err instanceof Error ? err.message : t("item.reorderFailed"))
    }
  }

  async function handleAddTag(name: string) {
    await api.addTag(item.id, name)
    setHistoryRefreshSignal((n) => n + 1)
    await onTagsRefetch()
    await onItemsRefetch()
  }

  async function handleRemoveTag(tagName: string) {
    try {
      setActionError(null)
      await api.removeTag(item.id, tagName)
      setHistoryRefreshSignal((n) => n + 1)
      await onItemsRefetch()
    } catch (err) {
      setActionError(err instanceof Error ? err.message : t("tag.removeFailed"))
    }
  }

  return (
    <DocumentationLanguageProvider languageId={documentationLanguageId} languageIds={documentationLanguageIds}>
    <div className="flex flex-col gap-4">
    <div className={PANEL_CARD}>
      {!hideActions &&
        (onRemoveFromStructure || canDuplicate || canDownloadDocumentation || onDeleteCompletely) && (
        <div className="mb-3 flex flex-col gap-1.5 border-b pb-3">
          <div className="flex flex-wrap gap-1.5">
            {onRemoveFromStructure && (
              <Button size="sm" variant="outline" onClick={handleRemoveFromStructureClick}>
                {t("item.removeFromStructure")}
              </Button>
            )}
            {canDuplicate && (
              <Button size="sm" variant="outline" onClick={handleDuplicate}>
                {t("item.duplicate")}
              </Button>
            )}
            {canDownloadDocumentation && (
              <ItemDocumentationDialog
                item={item}
                trigger={
                  <Button size="sm" variant="outline">
                    {t("documentation.button")}
                  </Button>
                }
              />
            )}
            {onDeleteCompletely && (
              <Button size="sm" variant="destructive" onClick={onDeleteCompletely}>
                {t("item.deleteCompletely")}
              </Button>
            )}
          </div>
          <FormError>{actionError}</FormError>
        </div>
      )}

      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="min-w-0 flex-1">
          {showHeader && (
            <>
              <div className="flex items-baseline gap-2">
                <span className="text-[15px] font-semibold">{itemDisplayLabel(item)}</span>
                {item.revisionLabel !== null && (
                  <span className="text-[12.5px] text-muted-foreground">
                    rev. {item.revisionLabel}
                  </span>
                )}
                {/* The list is at the bottom of a long panel: said up here, one click away. */}
                {openProblems > 0 && (
                  <button
                    type="button"
                    onClick={() => problemsRef.current?.scrollIntoView({ behavior: "smooth", block: "center" })}
                    className="inline-flex items-center gap-1 self-center text-[12.5px] font-medium text-amber-600 underline-offset-4 hover:underline dark:text-amber-400"
                  >
                    <TriangleAlert className="size-3.5" /> {t("problem.headerLink", { count: openProblems })}
                  </button>
                )}
              </div>
              <div className="text-[12.5px] text-muted-foreground">
                {typeLabel} · {t("item.modifiedOn")} {modified}
                {projectName ? ` · ${projectName}` : ""}
              </div>
            </>
          )}

          {hasLifecycle(item) && (
            <div className="mt-2">
              <StatusControl item={item} disabled={!ownerEditable} onChanged={refreshAfterAction} />
              <OwnerControl item={item} onChanged={refreshAfterAction} />
            </div>
          )}

          {(item.itemType === "part" || item.itemType === "assembly") && (
            <div className="mt-3">
              <PartSummaryFields item={item} onChanged={refreshAfterAction} />
            </div>
          )}

          {(item.itemType === "folder" || item.itemType === "file" || item.itemType === "drawing") && (
            <div className="mt-3">
              <ItemNameField item={item} disabled={isLocked(item) || !ownerEditable} onChanged={refreshAfterAction} />
            </div>
          )}

          {item.itemType === "file" &&
            (item.filePath ? (
              <div className="mt-3 flex items-center gap-3">
                <a className="text-[13px] text-primary hover:underline" href={api.fileDownloadUrl(item.id)} download>
                  {t("item.downloadFile")}
                </a>
                {previewKindOf(item.fileName) && (
                  <Button size="sm" variant="outline" onClick={() => setPreviewingMainFile(true)}>
                    <Eye className="size-3.5" /> {t("common.preview")}
                  </Button>
                )}
              </div>
            ) : (
              <Hint>{t("item.fileNotUploaded")}</Hint>
            ))}
        </div>

        <ItemPreviewBox item={item} refreshSignal={historyRefreshSignal} />
      </div>

      {previewingMainFile && item.itemType === "file" && (
        <PreviewDialog
          open
          onOpenChange={(open) => !open && setPreviewingMainFile(false)}
          fileName={item.fileName}
          url={api.fileDownloadUrl(item.id)}
          kind={previewKindOf(item.fileName)!}
        />
      )}

      {item.itemType === "folder" && (
        <div className="mt-3">
          {item.projectId != null ? (
            <AddNodeDialog
              trigger={
                <Button size="sm" variant="outline">
                  <Upload className="size-3.5" /> {t("item.uploadFile")}
                </Button>
              }
              projectId={item.projectId}
              parentId={item.id}
              parentType={item.itemType}
              lockMode="file"
              onCreated={onItemsRefetch}
            />
          ) : (
            // Folder bez projektu (np. odpięty przez "Usuń ze struktury") -- AddNodeDialog z
            // fixedParentId ZAWSZE wymaga też realnego fixedProjectId, bo POST tworzący nowy
            // element jest w API zapięty pod konkretnym projektem
            // (/api/projects/{projectId}/nodes|items) -- nie istnieje droga stworzenia
            // elementu z project_id=null wprost. Bez tej podpowiedzi przycisk "Wgraj plik"
            // wyglądałby tak samo jak zwykle, ale nic by nie robił.
            <Hint>{t("item.uploadFileNoProjectHint")}</Hint>
          )}
        </div>
      )}

      <SectionLabel>{t("item.tags")}</SectionLabel>
      <div className="flex flex-wrap gap-1.5">
        {item.tags.length > 0 ? (
          item.tags.map((tag) => (
            <TagPill
              key={tag}
              name={tag}
              onRemove={() => handleRemoveTag(tag)}
              removable={!isLocked(item) && ownerEditable}
            />
          ))
        ) : (
          <Hint>{t("item.noTags")}</Hint>
        )}
      </div>
      <AddTagRow
        onAdd={handleAddTag}
        className="mt-2"
        disabled={isLocked(item) || !ownerEditable}
        suggestions={allTags.filter((tag) => !item.tags.includes(tag))}
      />

      <SectionLabel>{t("item.properties")}</SectionLabel>
      {/* Część i Złożenie mają komplet pól zależnych od rodzaju (masa, dodatkowe informacje,
          pola rodzaju) i nie potrzebują edytora surowych właściwości klucz–wartość, z którym
          nie było wiadomo, co zrobić. Złożenie pokazuje go tylko wtedy, gdy ma już wpisane
          własne klucze — żeby ich nie schować; da się je tam poprawić albo usunąć. Folder i
          Plik nie mają pól rodzaju, więc zostaje im edytor. */}
      {item.itemType === "part" ? (
        <PartPropertyForm item={item} onChanged={refreshAfterAction} onOpenItem={onSelectChild && ((id) => onSelectChild(id, undefined))} />
      ) : item.itemType === "assembly" ? (
        <>
          <PartPropertyForm item={item} onChanged={refreshAfterAction} onOpenItem={onSelectChild && ((id) => onSelectChild(id, undefined))} />
          {Object.keys(propertyEditorEntries(item)).length > 0 && (
            <PropertyEditor
              itemId={item.id}
              properties={propertyEditorEntries(item)}
              allProperties={item.properties}
              locked={isLocked(item) || !ownerEditable}
              lockedHint={!ownerEditable && !isLocked(item) ? t("item.ownerLockedHint") : undefined}
              onChanged={refreshAfterAction}
            />
          )}
        </>
      ) : item.itemType === "drawing" ? (
        <DrawingPropertyForm item={item} disabled={isLocked(item) || !ownerEditable} onChanged={refreshAfterAction} />
      ) : (
        <PropertyEditor
          itemId={item.id}
          properties={propertyEditorEntries(item)}
          allProperties={item.properties}
          locked={isLocked(item) || !ownerEditable}
          lockedHint={!ownerEditable && !isLocked(item) ? t("item.ownerLockedHint") : undefined}
          onChanged={refreshAfterAction}
        />
      )}

    </div>

      {item.itemType === "assembly" && (
        <div className={PANEL_CARD}>
          <div className="flex items-end justify-between gap-2">
            <SectionLabel>{t("item.bom")}</SectionLabel>
            <div className="mb-1 flex items-center gap-3 text-[12.5px]">
              <a className="text-primary hover:underline" href={api.bomCsvUrl(item.id)} download>
                {t("item.downloadCsv")}
              </a>
              <a
                className="text-primary hover:underline"
                href={api.bomAggregatedCsvUrl(item.id)}
                download
              >
                {t("item.downloadCsvAggregated")}
              </a>
            </div>
          </div>
          {bomEntries.length > 0 ? (
            <DndContext
              sensors={dragSensors}
              collisionDetection={closestCenter}
              onDragStart={(e) => setActiveChildId(String(e.active.id))}
              onDragEnd={handleBomDragEnd}
              onDragCancel={() => setActiveChildId(null)}
            >
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead className="w-10">{t("item.colPosition")}</TableHead>
                    <TableHead>{t("common.name")}</TableHead>
                    <TableHead>{t("item.colRevision")}</TableHead>
                    <TableHead className="text-right">{t("common.quantity")}</TableHead>
                    {!hiddenColumns.has("material") && <TableHead>{t("common.material")}</TableHead>}
                    {!hiddenColumns.has("processes") && <TableHead>{t("part.processes")}</TableHead>}
                    {!hiddenColumns.has("norm") && <TableHead>{t("part.norm")}</TableHead>}
                    {!hiddenColumns.has("manufacturer") && <TableHead>{t("common.manufacturer")}</TableHead>}
                    {!hiddenColumns.has("productType") && <TableHead>{t("part.productType")}</TableHead>}
                    {!hiddenColumns.has("productSubtype") && <TableHead>{t("part.productSubtype")}</TableHead>}
                    {!hiddenColumns.has("orderNumber") && <TableHead>{t("item.colOrderNumber1")}</TableHead>}
                    {!hiddenColumns.has("orderNumber2") && <TableHead>{t("item.colOrderNumber2")}</TableHead>}
                    <TableHead className="w-8" />
                  </TableRow>
                </TableHeader>
                <TableBody>
                  <SortableContext items={bomEntries.map((e) => e.item.id)} strategy={verticalListSortingStrategy}>
                    {bomEntries.map(({ item: child, quantity, position }) => (
                      <SortableBomRow
                        key={child.id}
                        parentId={item.id}
                        child={child}
                        quantity={quantity}
                        position={position}
                        nestedEntries={nestedByTopPosition.get(position) ?? []}
                        onSelectChild={onSelectChild}
                        onItemsRefetch={onItemsRefetch}
                        setBomError={setBomError}
                        hiddenColumns={hiddenColumns}
                        // Struktura wydanego (albo sprawdzanego/anulowanego) złożenia jest zamrożona
                        // razem z jego właściwościami — zmienia się po powrocie do "W pracy".
                        disabled={!ownerEditable || isLocked(item)}
                      />
                    ))}
                  </SortableContext>
                </TableBody>
              </Table>
              <DragOverlay>
                {activeChildId
                  ? (() => {
                      const dragged = bomEntries.find((e) => e.item.id === activeChildId)
                      return dragged ? <BomDragPreview item={dragged.item} /> : null
                    })()
                  : null}
              </DragOverlay>
            </DndContext>
          ) : (
            <Hint>{t("item.noPartsInAssembly")}</Hint>
          )}
          {!hiddenColumns.has("price") && <BomCostLine itemId={item.id} refreshSignal={bomVersion} onSelectChild={onSelectChild} />}
          <FormError>{bomError}</FormError>
        </div>
      )}

      {item.itemType === "assembly" && item.projectId && (
        <AssemblyAssigneesCard itemId={item.id} onChanged={() => setAssigneesVersion((v) => v + 1)} />
      )}

      {item.itemType === "assembly" && item.projectId && <AssemblyMilestonesCard itemId={item.id} reloadKey={assigneesVersion} />}

      {hasLifecycle(item) && (
        <DrawingLinksPanel
          item={item}
          editable={!isLocked(item) && ownerEditable}
          ownerEditable={ownerEditable}
          refreshSignal={historyRefreshSignal}
          onOpenItem={onSelectChild && ((id) => onSelectChild(id, undefined))}
          onChanged={refreshAfterAction}
        />
      )}

      {(item.itemType === "part" || item.itemType === "assembly") && (
        <CandidatesPanel
          itemId={item.id}
          status={item.status}
          refreshSignal={historyRefreshSignal}
          onAccepted={async () => {
            setAcceptedCandidates((n) => n + 1)
            setBomVersion((v) => v + 1)
            await refreshAfterAction()
          }}
        />
      )}

    <div className={PANEL_CARD}>
      {item.itemType === "folder" && (
        <>
          <SectionLabel>{t("item.files")}</SectionLabel>
          {attachedFiles.length > 0 ? (
            <ul className="flex flex-col gap-1">
              {attachedFiles.map((file) => (
                <li key={file.id} className="flex items-center justify-between gap-2 text-[13px]">
                  <span className="truncate">{file.fileName}</span>
                  {file.filePath ? (
                    <span className="flex shrink-0 items-center gap-2">
                      {previewKindOf(file.fileName) && (
                        <Button size="icon-sm" variant="ghost" onClick={() => setPreviewingFileId(file.id)} aria-label={t("common.preview")}>
                          <Eye className="size-3.5 text-muted-foreground" />
                        </Button>
                      )}
                      <a className="text-primary hover:underline" href={api.fileDownloadUrl(file.id)} download>
                        {t("common.download")}
                      </a>
                    </span>
                  ) : (
                    <span className="shrink-0 text-muted-foreground">{t("item.noFile")}</span>
                  )}
                </li>
              ))}
            </ul>
          ) : (
            <Hint>{t("item.noFilesAdded")}</Hint>
          )}
          {previewingFileId &&
            (() => {
              const file = attachedFiles.find((f) => f.id === previewingFileId)
              const kind = file ? previewKindOf(file.fileName) : null
              if (!file || !kind) return null
              return (
                <PreviewDialog
                  open
                  onOpenChange={(open) => !open && setPreviewingFileId(null)}
                  fileName={file.fileName}
                  url={api.fileDownloadUrl(file.id)}
                  kind={kind}
                />
              )
            })()}
        </>
      )}

      {item.itemType !== "folder" && (
        <>
          <SectionLabel>{t("item.attachments")}</SectionLabel>
          <AttachmentsPanel
            itemId={item.id}
            key={acceptedCandidates}
            ofDrawing={item.itemType === "drawing"}
            locked={isLocked(item) || !ownerEditable}
            lockedHint={!ownerEditable && !isLocked(item) ? t("item.ownerLockedHint") : undefined}
            onChanged={refreshAfterAction}
          />
        </>
      )}

      {/* Ostatni wynik weryfikacji klienta -- tylko w widoku projektu (prop podawany stamtąd),
          bo weryfikacja należy do pary element+projekt i nie ma sensu bez tego kontekstu. */}
      {clientVerification && (
        <>
          <SectionLabel>{t("clientVerification.lastResult")}</SectionLabel>
          <div className="flex flex-wrap items-center gap-2 text-sm">
            <Badge
              variant={
                clientVerification.result === "zweryfikowany"
                  ? "default"
                  : clientVerification.result === "do_poprawy"
                    ? "destructive"
                    : "secondary"
              }
            >
              {t(
                clientVerification.result === "zweryfikowany"
                  ? "clientVerification.resultVerified"
                  : clientVerification.result === "do_poprawy"
                    ? "clientVerification.resultNeedsWork"
                    : "clientVerification.resultPending"
              )}
            </Badge>
            <span className="text-muted-foreground">
              {new Date(clientVerification.createdAt).toLocaleString(language)}
              {clientVerification.revisionNumber !== null &&
                ` · ${t("item.revisionShort")} ${revisionLabel(clientVerification.revisionNumber)}`}
            </span>
          </div>
          {clientVerification.revisionNumber !== item.revisionNumber && (
            <Hint>{t("clientVerification.staleRevisionHint")}</Hint>
          )}
        </>
      )}

    </div>

      {hasLifecycle(item) && (
        <div ref={problemsRef} className={PANEL_CARD}>
          <ProblemsPanel itemId={item.id} />
        </div>
      )}

      {(item.itemType === "part" || item.itemType === "assembly") && (
        <div className={PANEL_CARD}>
          <UsedInPanel itemId={item.id} onSelectChild={onSelectChild} />
        </div>
      )}

      {hasLifecycle(item) && (
        <div className={PANEL_CARD}>
          <ItemHistoryPanel itemId={item.id} revisionNumber={item.revisionNumber} refreshSignal={historyRefreshSignal + bomVersion} />
        </div>
      )}
    </div>
    </DocumentationLanguageProvider>
  )
}

// Jeden wiersz bezpośredniego dziecka w BOM-ie (przeciągalny przez uchwyt) razem z jego
// zagłębionymi wpisami (tylko do odczytu, bez własnego uchwytu — podążają za rodzicem,
// bo grupowanie po position/path[0] jest liczone na nowo przy każdym renderze).
function SortableBomRow({
  parentId,
  child,
  quantity,
  position,
  nestedEntries,
  onSelectChild,
  onItemsRefetch,
  setBomError,
  hiddenColumns,
  disabled = false,
}: {
  parentId: string
  hiddenColumns: Set<string>
  child: Item
  quantity: number
  position: number
  nestedEntries: BomEntry[]
  onSelectChild?: (id: string, parentId: string | null | undefined) => void
  onItemsRefetch: () => void | Promise<void>
  setBomError: (message: string | null) => void
  disabled?: boolean
}) {
  const languageId = useDocumentationLanguageId()
  const { t } = useLanguage()
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({
    id: child.id,
    disabled,
  })

  return (
    <Fragment>
      <TableRow
        ref={setNodeRef}
        style={{ transform: CSS.Transform.toString(transform), transition }}
        className={isDragging ? "relative z-10 opacity-40" : undefined}
      >
        <TableCell className="text-muted-foreground">
          <div className="flex items-center gap-1">
            <span
              {...attributes}
              {...listeners}
              className={
                disabled
                  ? "text-muted-foreground/30"
                  : "cursor-grab touch-none text-muted-foreground/50 hover:text-muted-foreground active:cursor-grabbing"
              }
              aria-label={t("item.dragToReorderAria")}
            >
              <GripVertical className="size-3.5" />
            </span>
            <BomPositionCell
              parentId={parentId}
              childId={child.id}
              position={position}
              onChanged={onItemsRefetch}
              onError={setBomError}
              disabled={disabled}
            />
          </div>
        </TableCell>
        <TableCell>{itemDisplayLabel(child)}</TableCell>
        <TableCell>{child.revisionLabel ?? "—"}</TableCell>
        <TableCell className="text-right">
          <BomQuantityCell
            parentId={parentId}
            childId={child.id}
            quantity={quantity}
            onChanged={onItemsRefetch}
            onError={setBomError}
            disabled={disabled}
          />
        </TableCell>
        {!hiddenColumns.has("material") && <TableCell>{bomPropertyOrDash(child.properties, "material")}</TableCell>}
        {!hiddenColumns.has("processes") && <TableCell>{bomProcessesOrDash(child.properties, languageId)}</TableCell>}
        {!hiddenColumns.has("norm") && <TableCell>{bomPropertyOrDash(child.properties, "norm")}</TableCell>}
        {!hiddenColumns.has("manufacturer") && <TableCell>{bomPropertyOrDash(child.properties, "manufacturer")}</TableCell>}
        {!hiddenColumns.has("productType") && <TableCell>{bomPropertyOrDash(child.properties, "productType")}</TableCell>}
        {!hiddenColumns.has("productSubtype") && <TableCell>{bomPropertyOrDash(child.properties, "productSubtype")}</TableCell>}
        {!hiddenColumns.has("orderNumber") && <TableCell>{bomPropertyOrDash(child.properties, "orderNumber")}</TableCell>}
        {!hiddenColumns.has("orderNumber2") && <TableCell>{bomPropertyOrDash(child.properties, "orderNumber2")}</TableCell>}
        <TableCell>
          {onSelectChild && (
            <Button
              type="button"
              size="icon-xs"
              onClick={() => onSelectChild(child.id, parentId)}
              aria-label={t("item.goToItemAria")}
              title={t("item.goToItemAria")}
            >
              <ArrowUpRight />
            </Button>
          )}
        </TableCell>
      </TableRow>
      {nestedEntries.map((entry) => (
        <TableRow key={entry.itemId + bomPositionLabel(entry.path)} className="text-muted-foreground">
          <TableCell>
            <div className="flex items-center gap-1">
              <span className="size-3.5 shrink-0" />
              <Input
                type="text"
                disabled
                value={bomPositionLabel(entry.path)}
                className="h-7 w-12 text-center text-[13px]"
              />
            </div>
          </TableCell>
          <TableCell style={{ paddingLeft: (entry.depth - 1) * 16 }}>
            {entry.itemNumber !== null
              ? `${entry.itemNumberPrefix ?? ""}${entry.itemNumber}(${entry.fileName})`
              : entry.fileName}
          </TableCell>
          <TableCell>{entry.revisionLabel ?? "—"}</TableCell>
          <TableCell className="text-right">{entry.quantity}</TableCell>
          {!hiddenColumns.has("material") && <TableCell>{bomPropertyOrDash(entry.properties, "material")}</TableCell>}
          {!hiddenColumns.has("processes") && <TableCell>{bomProcessesOrDash(entry.properties, languageId)}</TableCell>}
          {!hiddenColumns.has("norm") && <TableCell>{bomPropertyOrDash(entry.properties, "norm")}</TableCell>}
          {!hiddenColumns.has("manufacturer") && <TableCell>{bomPropertyOrDash(entry.properties, "manufacturer")}</TableCell>}
          {!hiddenColumns.has("productType") && <TableCell>{bomPropertyOrDash(entry.properties, "productType")}</TableCell>}
          {!hiddenColumns.has("productSubtype") && <TableCell>{bomPropertyOrDash(entry.properties, "productSubtype")}</TableCell>}
          {!hiddenColumns.has("orderNumber") && <TableCell>{bomPropertyOrDash(entry.properties, "orderNumber")}</TableCell>}
          {!hiddenColumns.has("orderNumber2") && <TableCell>{bomPropertyOrDash(entry.properties, "orderNumber2")}</TableCell>}
          <TableCell>
            {onSelectChild && (
              // parentId=undefined (nie null!): prawdziwy bezpośredni rodzic tego zagłębionego
              // wpisu to jakieś POD-złożenie, nie to złożenie — z undefined "Usuń ze struktury"
              // po prostu się nie pokaże po przejściu tam, zamiast błędnie odpiąć element od
              // NIEWŁAŚCIWEGO rodzica albo błędnie schować go jako "korzeń".
              <Button
                type="button"
                size="icon-xs"
                onClick={() => onSelectChild(entry.itemId, undefined)}
                aria-label={t("item.goToItemAria")}
                title={t("item.goToItemAria")}
              >
                <ArrowUpRight />
              </Button>
            )}
          </TableCell>
        </TableRow>
      ))}
    </Fragment>
  )
}

// Podgląd przeciąganego wiersza — pokazywany przez DragOverlay poza tabelą (portal),
// więc to zwykły "chip", nie <tr> (wiersz tabeli poza <table> renderowałby się źle).
function BomDragPreview({ item }: { item: Item }) {
  return (
    <div className="flex items-center gap-1.5 rounded-md border bg-popover px-2.5 py-1.5 text-sm shadow-md">
      <GripVertical className="size-3.5 shrink-0 text-muted-foreground" />
      <span className="truncate">{itemDisplayLabel(item)}</span>
    </div>
  )
}

function BomQuantityCell({
  parentId,
  childId,
  quantity,
  onChanged,
  onError,
  disabled = false,
}: {
  parentId: string
  childId: string
  quantity: number
  onChanged: () => void | Promise<void>
  onError: (message: string | null) => void
  disabled?: boolean
}) {
  const { t } = useLanguage()
  const initial = String(quantity)
  const draft = useDraft(initial, `quantity:${parentId}:${childId}`, disabled)
  const value = draft.text
  useEffect(() => {
    if (draft.dropped !== undefined) onError(t("common.draftDropped", { text: draft.dropped }))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [draft.dropped])

  async function save() {
    const parsed = Number(value)
    if (!Number.isFinite(parsed) || parsed <= 0) {
      draft.reset()
      return
    }
    if (value === initial) return
    try {
      onError(null)
      await api.addChild(parentId, childId, parsed)
      await onChanged()
    } catch (err) {
      draft.failed(err)
      onError(err instanceof Error ? err.message : t("item.quantityFailed"))
    }
  }

  return (
    <Input
      type="text"
      inputMode="decimal"
      value={value}
      aria-invalid={draft.unconfirmed || undefined}
      disabled={disabled}
      onChange={(e) => draft.set(e.target.value)}
      onBlur={save}
      onKeyDown={(e) => {
        if (e.key === "Enter") (e.target as HTMLInputElement).blur()
      }}
      className="h-7 w-16 text-right text-[13px]"
    />
  )
}

// L.p. wpisywane wprost — musi być dodatnią liczbą całkowitą i unikalną w tym BOM-ie
// (walidację unikalności robi backend, tu tylko odsyłamy błąd wyżej przez onError).
function BomPositionCell({
  parentId,
  childId,
  position,
  onChanged,
  onError,
  disabled = false,
}: {
  parentId: string
  childId: string
  position: number
  onChanged: () => void | Promise<void>
  onError: (message: string | null) => void
  disabled?: boolean
}) {
  const { t } = useLanguage()
  const initial = String(position)
  const draft = useDraft(initial, `position:${parentId}:${childId}`, disabled)
  const value = draft.text
  useEffect(() => {
    if (draft.dropped !== undefined) onError(t("common.draftDropped", { text: draft.dropped }))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [draft.dropped])

  async function save() {
    if (value === initial) return
    const parsed = Number(value)
    if (!Number.isInteger(parsed) || parsed <= 0) {
      draft.reset()
      onError(t("item.positionInvalid"))
      return
    }
    try {
      onError(null)
      await api.setChildPosition(parentId, childId, parsed)
      await onChanged()
    } catch (err) {
      draft.failed(err)
      onError(err instanceof Error ? err.message : t("item.positionFailed"))
    }
  }

  return (
    <Input
      type="text"
      inputMode="numeric"
      value={value}
      aria-invalid={draft.unconfirmed || undefined}
      disabled={disabled}
      onChange={(e) => draft.set(e.target.value)}
      onBlur={save}
      onKeyDown={(e) => {
        if (e.key === "Enter") (e.target as HTMLInputElement).blur()
      }}
      className="h-7 w-12 text-center text-[13px]"
    />
  )
}

export { ItemDetailPanel }
