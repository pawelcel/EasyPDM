import { useEffect, useMemo, useState } from "react"
import { Info } from "lucide-react"

import { api } from "@/api/client"
import type { ClientDetail, ManufacturerDetail } from "@/api/types"
import { Button } from "@/components/ui/button"
import {
  Combobox,
  ComboboxContent,
  ComboboxEmpty,
  ComboboxInput,
  ComboboxItem,
  ComboboxList,
} from "@/components/ui/combobox"
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui/dialog"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { useClientName2s } from "@/features/clients/use-client-name2"
import { useClients } from "@/features/clients/use-clients"
import { useMaterials } from "@/features/materials/use-materials"
import {
  useManufacturerProductSubtypes,
  useManufacturerProductTypes,
} from "@/features/manufacturers/use-manufacturer-product-types"
import { useManufacturers } from "@/features/manufacturers/use-manufacturers"
import { useLanguage } from "@/i18n/use-language"
import { useDraft } from "@/hooks/use-draft"
import { DraftNote } from "@/components/draft-note"

// Pola współdzielone między PartPropertyForm (edycja już istniejącej Części/Złożenia —
// onSave od razu zapisuje przez API) i AddNodeDialog (tworzenie nowego elementu — onSave
// tylko aktualizuje lokalny stan, zapis dopiero przy właściwym POST /nodes). Dlatego
// przyjmują gołą "value"/"onSave" zamiast całego "item" — nie zakładają, że element już
// istnieje w bazie.

function MaterialField({
  value,
  onSave,
  disabled,
  locked,
  onError,
}: {
  value: string
  onSave: (key: string, value: string) => void | Promise<void>
  disabled: boolean
  // Materiał przyszedł z dokumentu CAD (makro dokleiło go do biletu) — pokazujemy go, ale bez
  // możliwości zmiany. Po wysyłce makro i tak zapisuje go w elemencie z właściwości
  // EasyPDM_Material, więc wybór zrobiony tutaj zostałby po chwili zdeptany; dawanie wyboru,
  // który za moment zniknie, było właśnie tym, co myliło. Świadomą zmianę robi się na JUŻ
  // utworzonym elemencie, gdzie to pole jest normalnie edytowalne.
  locked?: boolean
  onError?: (message: string | null) => void
}) {
  const { t } = useLanguage()
  const { materials } = useMaterials()

  async function save(next: string) {
    try {
      onError?.(null)
      await onSave("material", next)
    } catch (err) {
      onError?.(err instanceof Error ? err.message : t("part.saveFieldFailed"))
    }
  }

  // Grupa/podgrupa tu to wyłącznie pomoc przy zawężaniu wyboru materiału poniżej — nie są
  // same w sobie zapisywane we właściwościach Części (ta zapisuje tylko nazwę materiału).
  const [groupFilter, setGroupFilter] = useState("")
  const [subgroupFilter, setSubgroupFilter] = useState("")

  // Materiał ma z definicji jedną, konkretną grupę/podgrupę w katalogu — jeśli materiał
  // wybrano wprost z wyszukiwarki (z pominięciem filtrów wyżej, np. przez wpisanie nazwy),
  // te dwa Selecty muszą dogonić rzeczywistą grupę/podgrupę TEGO materiału, zamiast zostać
  // na "Wszystkie grupy"/"Wszystkie podgrupy" — inaczej wyglądałoby, jakby wybór materiału
  // nie ustawiał w ogóle grupy/podgrupy.
  useEffect(() => {
    if (!value) return
    const selected = materials.find((m) => m.name === value)
    if (!selected) return
    setGroupFilter(selected.group ?? "")
    setSubgroupFilter(selected.subgroup ?? "")
  }, [value, materials])

  const existingGroups = useMemo(
    () => Array.from(new Set(materials.map((m) => m.group).filter((g): g is string => !!g))).sort(),
    [materials]
  )
  const filterableSubgroups = useMemo(
    () =>
      Array.from(
        new Set(
          materials
            .filter((m) => !groupFilter || m.group === groupFilter)
            .map((m) => m.subgroup)
            .filter((s): s is string => !!s)
        )
      ).sort(),
    [materials, groupFilter]
  )
  const filteredMaterialNames = materials
    .filter(
      (m) => (!groupFilter || m.group === groupFilter) && (!subgroupFilter || m.subgroup === subgroupFilter)
    )
    .map((m) => m.name)

  // Celowo NIE jest to wyłączony Combobox: materiału z CAD-a może jeszcze nie być w katalogu w
  // chwili otwarcia okna (serwer zakłada go dopiero przy zapisie — zob. MaterialCatalog), a
  // Combobox nie pokazuje wartości, której nie ma na swojej liście, więc pole wyglądałoby na
  // puste. Zwykły wyłączony Input pokazuje nazwę niezależnie od stanu katalogu.
  if (locked)
    return (
      <>
        <Label>{t("part.material")}</Label>
        <Input value={value} disabled readOnly />
        <Hint>{t("part.materialFromCad")}</Hint>
      </>
    )

  return (
    <>
      <Label>{t("part.material")}</Label>
      {materials.length > 0 ? (
        <div className="flex flex-col gap-1.5">
          <Combobox
            items={filteredMaterialNames}
            value={value || null}
            onValueChange={(v) => save((v as string | null) ?? "")}
            itemToStringLabel={(name: string) => name}
            disabled={disabled}
          >
            <ComboboxInput placeholder={t("part.searchPlaceholder")} showClear />
            <ComboboxContent>
              <ComboboxEmpty>{t("part.noMatchingMaterials")}</ComboboxEmpty>
              <ComboboxList>
                {(name: string) => <ComboboxItem key={name} value={name}>{name}</ComboboxItem>}
              </ComboboxList>
            </ComboboxContent>
          </Combobox>

          {existingGroups.length > 0 && (
            <div className="flex min-w-0 gap-1.5">
              <div className="min-w-0 flex-1">
                <Select
                  value={groupFilter || "all"}
                  onValueChange={(v) => {
                    setGroupFilter(v === "all" ? "" : (v as string))
                    setSubgroupFilter("")
                  }}
                  disabled={disabled}
                >
                  <SelectTrigger className="w-full">
                    <SelectValue>
                      {(v: string) => (v === "all" || !v ? t("material.allGroups") : v)}
                    </SelectValue>
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="all">{t("material.allGroups")}</SelectItem>
                    {existingGroups.map((g) => (
                      <SelectItem key={g} value={g}>
                        {g}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </div>

              <div className="min-w-0 flex-1">
                <Select
                  value={subgroupFilter || "all"}
                  onValueChange={(v) => setSubgroupFilter(v === "all" ? "" : (v as string))}
                  disabled={disabled || filterableSubgroups.length === 0}
                >
                  <SelectTrigger className="w-full">
                    <SelectValue>
                      {(v: string) => (v === "all" || !v ? t("material.allSubgroups") : v)}
                    </SelectValue>
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="all">{t("material.allSubgroups")}</SelectItem>
                    {filterableSubgroups.map((s) => (
                      <SelectItem key={s} value={s}>
                        {s}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </div>
            </div>
          )}
        </div>
      ) : (
        <Hint>{t("part.noMaterialsHint")}</Hint>
      )}
    </>
  )
}

function ManufacturerField({
  value,
  onSave,
  disabled,
  onError,
}: {
  value: string
  onSave: (key: string, value: string) => void | Promise<void>
  disabled: boolean
  onError?: (message: string | null) => void
}) {
  const { t } = useLanguage()
  const { manufacturers } = useManufacturers("")
  const manufacturerNames = manufacturers.map((m) => m.name)
  const matched = manufacturers.find((m) => m.name === value)

  async function save(next: string) {
    try {
      onError?.(null)
      await onSave("manufacturer", next)
    } catch (err) {
      onError?.(err instanceof Error ? err.message : t("part.saveFieldFailed"))
    }
  }

  return (
    <>
      <Label>{t("part.manufacturer")}</Label>
      {manufacturers.length > 0 ? (
        <div className="flex gap-1.5">
          <div className="flex-1">
            <Combobox
              items={manufacturerNames}
              value={value || null}
              onValueChange={(v) => save((v as string | null) ?? "")}
              itemToStringLabel={(name: string) => name}
              disabled={disabled}
            >
              <ComboboxInput placeholder={t("part.searchPlaceholder")} showClear />
              <ComboboxContent>
                <ComboboxEmpty>{t("part.noMatchingManufacturers")}</ComboboxEmpty>
                <ComboboxList>
                  {(name: string) => (
                    <ComboboxItem key={name} value={name}>
                      {name}
                    </ComboboxItem>
                  )}
                </ComboboxList>
              </ComboboxContent>
            </Combobox>
          </div>
          <ManufacturerInfoButton manufacturerId={matched?.id ?? null} />
        </div>
      ) : (
        <Hint>{t("part.noManufacturersHint")}</Hint>
      )}
    </>
  )
}

// Klient z katalogu (zakładka Klienci) i jego Nazwa 2, jedna obok drugiej — tym samym
// wzorcem co ProductTypeAndSubtypeFields: Nazwa 2 zablokowana, dopóki nie wybrano Klienta,
// a jej lista opcji to WYŁĄCZNIE nazwa2 WYBRANEGO klienta (ten sam klient ma jedną,
// konkretną nazwę2 w katalogu — zob. clients.name2 w schema.sql — więc lista ma co najwyżej
// jedną pozycję; pusta, jeśli klient nie ma ustawionej nazwy2). Obie wartości zapisują samą
// nazwę, tak jak ManufacturerField.
function ClientAndName2Fields({
  clientName,
  clientName2,
  onSave,
  disabled,
  onError,
}: {
  clientName: string
  clientName2: string
  onSave: (key: string, value: string) => void | Promise<void>
  disabled: boolean
  onError?: (message: string | null) => void
}) {
  const { t } = useLanguage()
  const { clients } = useClients("")
  const clientNames = clients.map((c) => c.name)
  const matched = clients.find((c) => c.name === clientName)
  const { name2s } = useClientName2s(clientName)
  const name2Options = name2s.map((n) => n.name2)
  const name2Disabled = disabled || !clientName

  async function save(key: "client" | "clientName2", next: string) {
    try {
      onError?.(null)
      await onSave(key, next)
    } catch (err) {
      onError?.(err instanceof Error ? err.message : t("part.saveFieldFailed"))
    }
  }

  if (clients.length === 0) {
    return (
      <>
        <Label>{t("part.client")}</Label>
        <Hint>{t("part.noClientsHint")}</Hint>
      </>
    )
  }

  return (
    <div className="flex items-end gap-1.5">
      <div className="min-w-0 flex-1">
        <Label>{t("part.client")}</Label>
        <Combobox
          items={clientNames}
          value={clientName || null}
          onValueChange={(v) => save("client", (v as string | null) ?? "")}
          itemToStringLabel={(name: string) => name}
          disabled={disabled}
        >
          <ComboboxInput placeholder={t("part.searchPlaceholder")} showClear />
          <ComboboxContent>
            <ComboboxEmpty>{t("part.noMatchingClients")}</ComboboxEmpty>
            <ComboboxList>
              {(name: string) => (
                <ComboboxItem key={name} value={name}>
                  {name}
                </ComboboxItem>
              )}
            </ComboboxList>
          </ComboboxContent>
        </Combobox>
      </div>

      <div className="min-w-0 flex-1">
        <Label>{t("part.clientName2")}</Label>
        <Combobox
          items={name2Options}
          value={clientName2 || null}
          onValueChange={(v) => save("clientName2", (v as string | null) ?? "")}
          itemToStringLabel={(name: string) => name}
          disabled={name2Disabled}
        >
          <ComboboxInput placeholder={t("part.searchPlaceholder")} showClear disabled={name2Disabled} />
          <ComboboxContent>
            <ComboboxEmpty>{t("part.noMatchingClientName2")}</ComboboxEmpty>
            <ComboboxList>
              {(name: string) => (
                <ComboboxItem key={name} value={name}>
                  {name}
                </ComboboxItem>
              )}
            </ComboboxList>
          </ComboboxContent>
        </Combobox>
      </div>

      <ClientInfoButton clientId={matched?.id ?? null} />
    </div>
  )
}

// Seria/Typ i Podtyp, jedna obok drugiej — łańcuch zależny od producenta (zob. zakładka
// Producenci) pokazany OD RAZU, w odróżnieniu od wcześniejszej wersji, która chowała te
// pola całkowicie, dopóki poprzedni poziom nie był wybrany (myliło to, sprawiając wrażenie,
// że coś zniknęło). Zamiast tego pole jest po prostu zablokowane: Seria/Typ dopóki nie ma
// producenta, Podtyp dopóki nie ma serii/typu — a sama pusta lista po otwarciu tłumaczy się
// komunikatem ComboboxEmpty. Obie wartości zapisują samą NAZWĘ, tak jak ManufacturerField.
function ProductTypeAndSubtypeFields({
  manufacturerName,
  productType,
  productSubtype,
  onSave,
  disabled,
  onError,
}: {
  manufacturerName: string
  productType: string
  productSubtype: string
  onSave: (key: string, value: string) => void | Promise<void>
  disabled: boolean
  onError?: (message: string | null) => void
}) {
  const { t } = useLanguage()
  const { productTypes } = useManufacturerProductTypes(manufacturerName)
  const typeNames = productTypes.map((p) => p.name)
  const { subtypes } = useManufacturerProductSubtypes(manufacturerName, productType)
  const subtypeNames = subtypes.map((s) => s.name)

  const typeDisabled = disabled || !manufacturerName
  const subtypeDisabled = disabled || !productType

  async function save(key: "productType" | "productSubtype", next: string) {
    try {
      onError?.(null)
      await onSave(key, next)
    } catch (err) {
      onError?.(err instanceof Error ? err.message : t("part.saveFieldFailed"))
    }
  }

  return (
    <div className="flex gap-1.5">
      <div className="min-w-0 flex-1">
        <Label>{t("part.productType")}</Label>
        <Combobox
          items={typeNames}
          value={productType || null}
          onValueChange={(v) => save("productType", (v as string | null) ?? "")}
          itemToStringLabel={(name: string) => name}
          disabled={typeDisabled}
        >
          <ComboboxInput placeholder={t("part.searchPlaceholder")} showClear disabled={typeDisabled} />
          <ComboboxContent>
            <ComboboxEmpty>{t("part.noMatchingProductTypes")}</ComboboxEmpty>
            <ComboboxList>
              {(name: string) => (
                <ComboboxItem key={name} value={name}>
                  {name}
                </ComboboxItem>
              )}
            </ComboboxList>
          </ComboboxContent>
        </Combobox>
      </div>

      <div className="min-w-0 flex-1">
        <Label>{t("part.productSubtype")}</Label>
        <Combobox
          items={subtypeNames}
          value={productSubtype || null}
          onValueChange={(v) => save("productSubtype", (v as string | null) ?? "")}
          itemToStringLabel={(name: string) => name}
          disabled={subtypeDisabled}
        >
          <ComboboxInput placeholder={t("part.searchPlaceholder")} showClear disabled={subtypeDisabled} />
          <ComboboxContent>
            <ComboboxEmpty>{t("part.noMatchingProductSubtypes")}</ComboboxEmpty>
            <ComboboxList>
              {(name: string) => (
                <ComboboxItem key={name} value={name}>
                  {name}
                </ComboboxItem>
              )}
            </ComboboxList>
          </ComboboxContent>
        </Combobox>
      </div>
    </div>
  )
}

function ManufacturerInfoButton({ manufacturerId }: { manufacturerId: number | null }) {
  const { t } = useLanguage()
  const [open, setOpen] = useState(false)
  const [detail, setDetail] = useState<ManufacturerDetail | null>(null)

  useEffect(() => {
    if (!open || manufacturerId === null) return
    api
      .getManufacturer(manufacturerId)
      .then(setDetail)
      .catch(() => setDetail(null))
  }, [open, manufacturerId])

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        setOpen(next)
        if (!next) setDetail(null)
      }}
    >
      <DialogTrigger
        render={
          <Button
            size="icon"
            variant="outline"
            disabled={manufacturerId === null}
            aria-label={t("part.viewManufacturerAria")}
          >
            <Info className="size-4" />
          </Button>
        }
      />
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{detail?.name ?? t("part.manufacturer")}</DialogTitle>
        </DialogHeader>
        {detail ? (
          detail.contacts.length > 0 ? (
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{t("common.fullName")}</TableHead>
                  <TableHead>{t("common.position")}</TableHead>
                  <TableHead>{t("common.phone")}</TableHead>
                  <TableHead>{t("common.email")}</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {detail.contacts.map((c) => (
                  <TableRow key={c.id}>
                    <TableCell>{[c.firstName, c.lastName].filter(Boolean).join(" ") || "-"}</TableCell>
                    <TableCell>{c.position || "-"}</TableCell>
                    <TableCell>{c.phone || "-"}</TableCell>
                    <TableCell>{c.email || "-"}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          ) : (
            <Hint>{t("common.noContacts")}</Hint>
          )
        ) : (
          <Hint>{t("common.loading")}</Hint>
        )}
      </DialogContent>
    </Dialog>
  )
}

function ClientInfoButton({ clientId }: { clientId: number | null }) {
  const { t } = useLanguage()
  const [open, setOpen] = useState(false)
  const [detail, setDetail] = useState<ClientDetail | null>(null)

  useEffect(() => {
    if (!open || clientId === null) return
    api
      .getClient(clientId)
      .then(setDetail)
      .catch(() => setDetail(null))
  }, [open, clientId])

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        setOpen(next)
        if (!next) setDetail(null)
      }}
    >
      <DialogTrigger
        render={
          <Button
            size="icon"
            variant="outline"
            disabled={clientId === null}
            aria-label={t("part.viewClientAria")}
          >
            <Info className="size-4" />
          </Button>
        }
      />
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{detail?.name ?? t("part.client")}</DialogTitle>
        </DialogHeader>
        {detail ? (
          detail.contacts.length > 0 ? (
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{t("common.fullName")}</TableHead>
                  <TableHead>{t("common.position")}</TableHead>
                  <TableHead>{t("common.phone")}</TableHead>
                  <TableHead>{t("common.email")}</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {detail.contacts.map((c) => (
                  <TableRow key={c.id}>
                    <TableCell>{[c.firstName, c.lastName].filter(Boolean).join(" ") || "-"}</TableCell>
                    <TableCell>{c.position || "-"}</TableCell>
                    <TableCell>{c.phone || "-"}</TableCell>
                    <TableCell>{c.email || "-"}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          ) : (
            <Hint>{t("common.noContacts")}</Hint>
          )
        ) : (
          <Hint>{t("common.loading")}</Hint>
        )}
      </DialogContent>
    </Dialog>
  )
}

function PropField({
  itemId,
  label,
  propKey,
  value,
  onSave,
  type = "text",
  disabled = false,
  onError,
}: {
  // The item the property is saved to; none while a new one is being filled in.
  itemId?: string
  label: string
  propKey: string
  value: string
  onSave: (key: string, value: string) => void | Promise<void>
  type?: "text" | "number"
  disabled?: boolean
  onError?: (message: string | null) => void
}) {
  const { t } = useLanguage()
  const draft = useDraft(value, itemId && `prop:${itemId}:${propKey}`)

  async function save() {
    if (draft.text === value) return
    try {
      onError?.(null)
      await onSave(propKey, draft.text)
    } catch (err) {
      if (!draft.failed(err)) onError?.(err instanceof Error ? err.message : t("part.saveFieldFailed"))
    }
  }

  return (
    <>
      <Label htmlFor={`part-prop-${propKey}`}>{label}</Label>
      <Input
        id={`part-prop-${propKey}`}
        type={type}
        step={type === "number" ? "any" : undefined}
        value={draft.text}
        aria-invalid={draft.unconfirmed || undefined}
        disabled={disabled}
        onChange={(e) => draft.set(e.target.value)}
        onBlur={save}
        onKeyDown={(e) => {
          if (e.key === "Enter") (e.target as HTMLInputElement).blur()
        }}
        className={
          type === "number"
            ? "[appearance:textfield] [&::-webkit-inner-spin-button]:appearance-none [&::-webkit-outer-spin-button]:appearance-none"
            : undefined
        }
      />
      <DraftNote show={draft.unconfirmed} />
    </>
  )
}

export { ClientAndName2Fields, ManufacturerField, MaterialField, ProductTypeAndSubtypeFields, PropField }
