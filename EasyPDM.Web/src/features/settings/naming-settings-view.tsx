import { useEffect, useState } from "react"

import { api, ApiError, isOutage } from "@/api/client"
import { revisionLabel } from "@/api/types"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import { FormError } from "@/components/ui/form-error"
import { Hint } from "@/components/ui/hint"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { SectionLabel } from "@/components/ui/section-label"
import type { TranslationKey } from "@/i18n/translations"
import { useLanguage } from "@/i18n/use-language"
import { useDraft } from "@/hooks/use-draft"
import { useReconnected } from "@/hooks/use-reconnected"

// Te same 4 wartości "rodzaj" co properties.rodzaj Części (part-property-form.tsx,
// add-node-dialog.tsx) — kolejność stała, dopasowana do kolejności w formularzu dodawania.
const PART_KINDS: { rodzaj: string; labelKey: TranslationKey }[] = [
  { rodzaj: "Wykonywana", labelKey: "part.kindManufactured" },
  { rodzaj: "Zakupowa", labelKey: "part.kindPurchased" },
  { rodzaj: "Normalia", labelKey: "part.kindStandard" },
  { rodzaj: "Klienta", labelKey: "part.kindClient" },
]

// Złożenia mają własne rodzaje (Wykonywane/Zakupowe/Klienta), ale osobny prefiks dostaje
// tylko WYKONYWANE — pod sztywnym kluczem "Zlozenie" (nie jest to wartość properties.rodzaj).
// Zakupowe i klienta numerują się prefiksem odpowiedniego rodzaju Części wyżej, zob.
// ItemEndpoints.AssemblyPrefixKind.
const ASSEMBLY_KIND = {
  rodzaj: "Zlozenie",
  labelKey: "naming.assemblyManufacturedLabel" as TranslationKey,
}

// The key of drawings that are items of their own (ItemEndpoints.DrawingPrefixKind).
const DRAWING_KIND = "Rysunek"

// Domyślna szerokość proponowana przy WŁĄCZANIU dopełniania — cztery cyfry to typowy
// wybór i dokładnie ten z przykładu w podpowiedzi.
const DEFAULT_DIGITS = 4

// Pole przyjmuje tylko 1-10: zero oznaczałoby "wyłączone", a od tego jest osobny włącznik.
// Klamrowanie dopiero przy opuszczeniu pola — przy każdym naciśnięciu klawisza kasowanie
// zawartości natychmiast wracało do wartości domyślnej, więc nie dało się wpisać nic nowego.
function clampDigits(raw: string): number {
  const parsed = Number.parseInt(raw, 10)
  return Number.isNaN(parsed) ? DEFAULT_DIGITS : Math.max(1, Math.min(10, parsed))
}

// Jak numer będzie wyglądał po zapisaniu ustawień: prefiks + numer dopełniony zerami do
// zadanej szerokości. Dokładnie to samo liczy serwer (ItemNumbering.Label) — tutaj jest to
// tylko podgląd na żywo, dla wartości jeszcze niezapisanych.
//
// Podgląd dotyczy elementów tworzonych PO zapisaniu ustawień: i prefiks, i dopełnienie są
// zamrażane na elemencie przy jego tworzeniu, bo numer elementu to jednocześnie nazwa jego
// pliku na dysku, a tej nie da się przeliczyć wstecz.
function formatNumberExample(
  prefix: string,
  digits: number,
  hex: boolean,
  sample: number,
  sampleName: string,
  withName: boolean
): string {
  const text = sample.toString(hex ? 16 : 10).toUpperCase()
  const number = `${prefix}${digits > 0 ? text.padStart(digits, "0") : text}`
  // Pełna postać, a nie sam numer: dokładnie to widać w drzewku i taką nazwę nadaje plikowi
  // makro CAD (tam dochodzi jeszcze rozszerzenie zależne od programu). Rewizja zawsze "A",
  // bo nowy element zaczyna od pierwszej — revisionLabel(1), żeby nie zaszywać litery.
  const name = withName ? `(${sampleName})` : ""
  return `${number}${name}.${revisionLabel(1)}`
}

// 1 looks the same both ways; 31 (001F) shows what the option does.
function exampleNumber(hex: boolean): number {
  return hex ? 31 : 1
}

function NamingSettingsView() {
  const { t } = useLanguage()
  const [prefixes, setPrefixes] = useState<Record<string, string> | null>(null)
  const [saving, setSaving] = useState<string | null>(null)
  const [error, setError] = useState("")
  const [loadError, setLoadError] = useState(false)
  // Dopełnienie zerami dotyczy WSZYSTKICH rodzajów naraz, więc siedzi tu, nad listą
  // prefiksów — i wchodzi do każdego podglądu niżej.
  //
  // Serwer zna JEDNĄ wartość (0 = bez dopełniania), ale w interfejsie rozdzielamy ją na
  // włącznik i liczbę cyfr: po wyłączeniu wpisana liczba zostaje w pamięci, więc ponowne
  // włączenie nie każe jej podawać od nowa. Wyłączone = dokładnie dotychczasowe zachowanie.
  const [paddingEnabled, setPaddingEnabled] = useState(false)
  // Trzymane jako TEKST, nie liczba: w trakcie pisania pole bywa puste albo niepełne
  // ("1" w drodze do "10"), a stan liczbowy wymuszałby podstawianie czegoś sensownego przy
  // każdym znaku i deptał to, co użytkownik właśnie wpisuje.
  const [savedDigits, setSavedDigits] = useState(String(DEFAULT_DIGITS))
  const digitsDraft = useDraft(savedDigits, "number-digits")
  const digitsText = digitsDraft.text
  const [savingDigits, setSavingDigits] = useState(false)
  const parsedDigits = Number.parseInt(digitsText, 10)
  // Podgląd liczymy z tego, co w polu stoi TERAZ — niedokończona wartość pokazuje numer bez
  // dopełnienia, zamiast udawać wartość, której nikt nie wpisał.
  const digits =
    paddingEnabled && !Number.isNaN(parsedDigits) ? Math.max(1, Math.min(10, parsedDigits)) : 0
  // Czy nazwa elementu wchodzi w nazwę rekordu — osobne ustawienie, osobna sekcja niżej.
  const [withName, setWithName] = useState(true)
  const [savingWithName, setSavingWithName] = useState(false)
  // New numbers written in hexadecimal; existing items keep theirs.
  const [hex, setHex] = useState(false)
  const [savingHex, setSavingHex] = useState(false)
  // Whether the CAD files of new items are called "C0001.A.SLDPRT" or "C0001.SLDPRT".
  const [inFileName, setInFileName] = useState(true)
  const [savingInFileName, setSavingInFileName] = useState(false)
  const sample = exampleNumber(hex)

  const load = () =>
    Promise.all([api.getItemNumberPrefixes(), api.getItemNumberFormat()])
      .then(([rows, format]) => {
        const map: Record<string, string> = {}
        for (const row of rows) map[row.rodzaj] = row.prefix ?? ""
        setPrefixes(map)
        setPaddingEnabled(format.digits > 0)
        if (format.digits > 0) setSavedDigits(String(format.digits))
        setWithName(format.withName)
        setHex(format.hex)
        setInFileName(format.revisionInFileName)
        setLoadError(false)
      })
  useEffect(() => {
    load().catch(() => setLoadError(true))
  }, [])
  useReconnected(load)

  // enabled/value podajemy jawnie, zamiast czytać ze stanu: oba zapisy (przestawienie
  // włącznika i zmiana liczby cyfr) wołają to zaraz po setState, kiedy stan jeszcze się nie
  // zaktualizował.
  async function saveDigits(enabled: boolean, value: number) {
    const previousEnabled = paddingEnabled
    setPaddingEnabled(enabled)
    // Po zapisie pole pokazuje wartość już sklamrowaną — wpisane "99" wraca jako "10".
    digitsDraft.set(String(value))
    setSavingDigits(true)
    setError("")
    try {
      await api.setItemNumberFormat({ digits: enabled ? value : 0 })
      setSavedDigits(String(value))
    } catch (err) {
      setPaddingEnabled(previousEnabled)
      if (isOutage(err)) digitsDraft.keep(String(value))
      else {
        digitsDraft.release()
        digitsDraft.set(digitsText)
      }
      setError(err instanceof Error ? err.message : t("naming.saveFailed"))
    } finally {
      setSavingDigits(false)
    }
  }

  // Resolves to the error, or null when it was saved.
  async function save(rodzaj: string, trimmed: string): Promise<unknown> {
    setSaving(rodzaj)
    setError("")
    try {
      await api.setItemNumberPrefix(rodzaj, trimmed || null)
      setPrefixes((p) => ({ ...p, [rodzaj]: trimmed }))
      return null
    } catch (err) {
      setError(err instanceof Error ? err.message : t("naming.saveFailed"))
      return err
    } finally {
      setSaving(null)
    }
  }

  async function saveWithName(next: boolean) {
    const previous = withName
    setWithName(next)
    setSavingWithName(true)
    setError("")
    try {
      await api.setItemNumberFormat({ withName: next })
    } catch (err) {
      setWithName(previous)
      setError(err instanceof Error ? err.message : t("naming.saveFailed"))
    } finally {
      setSavingWithName(false)
    }
  }

  async function saveHex(next: boolean) {
    setHex(next)
    setSavingHex(true)
    setError("")
    try {
      await api.setItemNumberFormat({ hex: next })
    } catch (err) {
      setHex(!next)
      setError(err instanceof Error ? err.message : t("naming.saveFailed"))
    } finally {
      setSavingHex(false)
    }
  }

  async function saveInFileName(next: boolean) {
    setInFileName(next)
    setSavingInFileName(true)
    setError("")
    try {
      await api.setItemNumberFormat({ revisionInFileName: next })
    } catch (err) {
      setInFileName(!next)
      setError(err instanceof Error ? err.message : t("naming.saveFailed"))
    } finally {
      setSavingInFileName(false)
    }
  }

  // The record name always ends with the revision; only the CAD file can go without it.
  const exampleRecord = formatNumberExample("", digits, hex, sample, t("naming.exampleName"), withName)
  const exampleFile = `${inFileName ? exampleRecord : exampleRecord.slice(0, -revisionLabel(1).length - 1)}.SLDPRT`

  if (loadError) {
    return (
      <div className="mx-auto max-w-2xl">
        <h2 className="mb-4 text-lg font-semibold tracking-tight">{t("settings.naming")}</h2>
        <Hint>{t("database.loadError")}</Hint>
      </div>
    )
  }

  return (
    <div className="mx-auto max-w-2xl">
      <h2 className="mb-4 text-lg font-semibold tracking-tight">{t("settings.naming")}</h2>

      <div className="rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <Hint>{t("naming.hint")}</Hint>

        <SectionLabel>{t("itemType.part")}</SectionLabel>
        <div className="flex flex-col gap-3">
          {PART_KINDS.map((kind) => (
            <PrefixRow
              key={kind.rodzaj}
              rodzaj={kind.rodzaj}
              label={t(kind.labelKey)}
              value={prefixes ? (prefixes[kind.rodzaj] ?? "") : undefined}
              digits={digits}
              hex={hex}
              withName={withName}
              disabled={saving === kind.rodzaj}
              placeholder={t("naming.prefixPlaceholder")}
              onSave={(value) => save(kind.rodzaj, value)}
            />
          ))}
        </div>

        <SectionLabel>{t("itemType.assembly")}</SectionLabel>
        <Hint>{t("naming.assemblyPrefixHint")}</Hint>
        <div className="flex flex-col gap-3">
          <PrefixRow
            rodzaj={ASSEMBLY_KIND.rodzaj}
            label={t(ASSEMBLY_KIND.labelKey)}
            value={prefixes ? (prefixes[ASSEMBLY_KIND.rodzaj] ?? "") : undefined}
            digits={digits}
            hex={hex}
            withName={withName}
            disabled={saving === ASSEMBLY_KIND.rodzaj}
            placeholder={t("naming.prefixPlaceholder")}
            onSave={(value) => save(ASSEMBLY_KIND.rodzaj, value)}
          />
        </div>

        <SectionLabel>{t("itemType.drawing")}</SectionLabel>
        <Hint>{t("naming.drawingHint")}</Hint>
        <div className="flex flex-col gap-3">
          <PrefixRow
            rodzaj={DRAWING_KIND}
            label={t("itemType.drawing")}
            value={prefixes ? (prefixes[DRAWING_KIND] ?? "") : undefined}
            digits={digits}
            hex={hex}
            withName={withName}
            disabled={saving === DRAWING_KIND}
            placeholder={t("naming.prefixPlaceholder")}
            onSave={(value) => save(DRAWING_KIND, value)}
          />
        </div>

        <FormError>{error}</FormError>
      </div>

      {/* Dopełnienie zerami w OSOBNEJ karcie: dotyczy wszystkich rodzajów naraz, więc wewnątrz
          listy prefiksów czytało się jak ustawienie jednego z nich. */}
      <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("naming.digitsTitle")}</SectionLabel>
        <Hint>{t("naming.digitsHint")}</Hint>
        <label className="mt-2 flex cursor-pointer items-center gap-2 text-sm">
          <input
            type="checkbox"
            checked={paddingEnabled}
            disabled={savingDigits}
            onChange={(e) => void saveDigits(e.target.checked, clampDigits(digitsText))}
            className="size-3.5 shrink-0 accent-primary"
          />
          {t("naming.digitsEnableLabel")}
        </label>
        {/* Pole zostaje widoczne także po wyłączeniu, tylko wyszarzone — żeby było wiadomo,
            co się włącza, zamiast kazać szukać zniknniętej opcji. */}
        <div className="mt-2 flex items-center gap-3">
          <Label htmlFor="naming-digits" className="w-32 shrink-0">
            {t("naming.digitsLabel")}
          </Label>
          <Input
            id="naming-digits"
            type="number"
            min={1}
            max={10}
            step={1}
            value={digitsText}
            aria-invalid={digitsDraft.unconfirmed || undefined}
            disabled={savingDigits || !paddingEnabled}
            className="w-24"
            // Same cyfry: wartość ma być liczbą całkowitą, więc odrzucamy minus, kropkę i
            // wykładnik, które pole typu number samo by przepuściło.
            onChange={(e) => digitsDraft.set(e.target.value.replace(/[^0-9]/g, ""))}
            onBlur={(e) => void saveDigits(paddingEnabled, clampDigits(e.target.value))}
          />
          <span className="flex-1 truncate text-right font-mono text-[13px] text-muted-foreground">
            {t("naming.examplePrefix")} {formatNumberExample("", digits, hex, sample, t("naming.exampleName"), withName)}
          </span>
        </div>
      </div>

      <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("naming.hexTitle")}</SectionLabel>
        <Hint>{t("naming.hexHint")}</Hint>
        <label className="mt-2 flex cursor-pointer items-center gap-2 text-sm">
          <input
            type="checkbox"
            checked={hex}
            disabled={savingHex}
            onChange={(e) => void saveHex(e.target.checked)}
            className="size-3.5 shrink-0 accent-primary"
          />
          {t("naming.hexLabel")}
          <span className="flex-1 truncate text-right font-mono text-[13px] text-muted-foreground">
            {t("naming.examplePrefix")} {formatNumberExample("", digits, hex, sample, t("naming.exampleName"), withName)}
          </span>
        </label>
      </div>

      {/* Nazwa elementu w nazwie rekordu — osobna karta, bo to ustawienie innego rodzaju niż
          prefiks (per rodzaj) i dopełnienie (szerokość liczby). */}
      <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("naming.withNameTitle")}</SectionLabel>
        <Hint>{t("naming.withNameHint")}</Hint>
        <label className="mt-2 flex cursor-pointer items-center gap-2 text-sm">
          <input
            type="checkbox"
            checked={withName}
            disabled={savingWithName}
            onChange={(e) => void saveWithName(e.target.checked)}
            className="size-3.5 shrink-0 accent-primary"
          />
          {t("naming.withNameLabel")}
        </label>
        <div className="mt-2 flex items-center gap-3">
          <span className="w-32 shrink-0" />
          <span className="flex-1 truncate text-right font-mono text-[13px] text-muted-foreground">
            {t("naming.examplePrefix")}{" "}
            {formatNumberExample("", digits, hex, sample, t("naming.exampleName"), withName)}
          </span>
        </div>
      </div>

      <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
        <SectionLabel>{t("naming.revisionInFileTitle")}</SectionLabel>
        <Hint>{t("naming.revisionInFileHint")}</Hint>
        <label className="mt-2 flex cursor-pointer items-center gap-2 text-sm">
          <input
            type="checkbox"
            checked={inFileName}
            disabled={savingInFileName}
            onChange={(e) => void saveInFileName(e.target.checked)}
            className="size-3.5 shrink-0 accent-primary"
          />
          {t("naming.revisionInFileLabel")}
        </label>
        <div className="mt-2 flex items-center gap-3">
          <span className="w-32 shrink-0" />
          <span className="flex-1 truncate text-right font-mono text-[13px] text-muted-foreground">
            {t("naming.examplePrefix")} {exampleFile}
          </span>
        </div>
      </div>

      <ResetSequenceSection hex={hex} />
    </div>
  )
}

// Cofa numerację elementów (item_number_seq) tak, żeby KOLEJNY nowo utworzony element
// dostał wskazany numer -- tylko gdy żaden już istniejący element nie ma numeru równego
// lub wyższego (backend to sprawdza i odmawia, jeśli nie). Elementy z numerem NIŻSZYM
// zostają nietknięte, więc to pozwala odzyskać sam "ogon" numeracji po usuniętych
// elementach testowych (np. istnieją #1-#3, usunięto #4-#10 -> cofnięcie do 4 sprawia, że
// kolejny element znów dostanie #4) -- pełny reset do 1 to tylko szczególny przypadek tej
// samej reguły, wymagający pustej bazy.
function ResetSequenceSection({ hex }: { hex: boolean }) {
  const { t } = useLanguage()
  const [nextNumber, setNextNumber] = useState<number | null>(null)
  const [maxAssigned, setMaxAssigned] = useState<number | null>(null)
  const [target, setTarget] = useState("")
  const [loadError, setLoadError] = useState(false)
  const [confirmOpen, setConfirmOpen] = useState(false)
  const [resetting, setResetting] = useState(false)
  const [error, setError] = useState("")
  const [success, setSuccess] = useState(false)

  function refresh() {
    api
      .getItemNumberSequence()
      .then((data) => {
        setNextNumber(data.nextNumber)
        setMaxAssigned(data.maxAssignedNumber)
        setTarget(String(data.nextNumber))
        setLoadError(false)
      })
      .catch(() => setLoadError(true))
  }

  useEffect(refresh, [])

  const targetValue = Number(target)
  const targetValid = target.trim() !== "" && Number.isInteger(targetValue) && targetValue >= 1

  async function performReset() {
    setResetting(true)
    setError("")
    setSuccess(false)
    try {
      await api.resetItemNumberSequence(targetValue)
      setConfirmOpen(false)
      setSuccess(true)
      refresh()
    } catch (err) {
      // The server's refusal (a number still taken, possibly by an item in the recycle bin)
      // comes as English text; say it in the UI's language instead.
      setError(
        err instanceof ApiError && err.status === 400
          ? t("naming.resetSequenceTaken", { number: targetValue })
          : t("naming.resetSequenceFailed")
      )
      refresh()
    } finally {
      setResetting(false)
    }
  }

  return (
    <div className="mt-4 rounded-xl bg-card p-4 ring-1 ring-foreground/10">
      <SectionLabel>{t("naming.resetSequenceTitle")}</SectionLabel>
      <Hint>{t("naming.resetSequenceHint")}</Hint>

      {loadError ? (
        <Hint>{t("database.loadError")}</Hint>
      ) : (
        <>
          <div className="mt-2 text-[13px] text-muted-foreground">
            {t("naming.resetSequenceCurrentNext", {
              // The field takes the plain number; in hexadecimal it will look different.
              number: nextNumber === null ? "…" : hex ? `${nextNumber} (${nextNumber.toString(16).toUpperCase()})` : nextNumber,
            })}
            {" · "}
            {maxAssigned === null
              ? t("naming.resetSequenceNoneAssigned")
              : t("naming.resetSequenceMaxAssigned", { number: maxAssigned })}
          </div>

          <div className="mt-2 flex flex-wrap items-end gap-3">
            <div className="flex flex-col gap-1.5">
              <Label htmlFor="reset-sequence-target">{t("naming.resetSequenceTargetLabel")}</Label>
              <Input
                id="reset-sequence-target"
                type="number"
                min={1}
                step={1}
                value={target}
                disabled={resetting}
                className="w-28 [appearance:textfield] [&::-webkit-inner-spin-button]:appearance-none [&::-webkit-outer-spin-button]:appearance-none"
                onChange={(e) => setTarget(e.target.value)}
              />
            </div>
            <Button
              variant="destructive"
              onClick={() => {
                setError("")
                setConfirmOpen(true)
              }}
              disabled={resetting || !targetValid}
            >
              {t("naming.resetSequenceButton")}
            </Button>
          </div>
        </>
      )}

      {success && (
        <div className="mt-2">
          <Hint>{t("naming.resetSequenceSuccess", { number: targetValue })}</Hint>
        </div>
      )}
      <FormError>{error}</FormError>

      <ConfirmDialog
        open={confirmOpen}
        title={t("naming.resetSequenceConfirmTitle")}
        description={t("naming.resetSequenceConfirmDescription", { number: targetValue })}
        confirmLabel={t("naming.resetSequenceButton")}
        variant="destructive"
        onConfirm={performReset}
        onCancel={() => setConfirmOpen(false)}
        pending={resetting}
        error={error}
      />
    </div>
  )
}

function PrefixRow({
  rodzaj,
  label,
  value,
  digits,
  hex,
  withName,
  disabled,
  placeholder,
  onSave,
}: {
  rodzaj: string
  label: string
  // Undefined while it is loading.
  value: string | undefined
  digits: number
  hex: boolean
  withName: boolean
  disabled: boolean
  placeholder: string
  onSave: (value: string) => Promise<unknown>
}) {
  const { t } = useLanguage()
  const sample = exampleNumber(hex)
  const draft = useDraft(value, `number-prefix:${rodzaj}`)
  return (
    <div className="flex items-center gap-3">
      <Label htmlFor={`naming-prefix-${rodzaj}`} className="w-32 shrink-0">
        {label}
      </Label>
      <Input
        id={`naming-prefix-${rodzaj}`}
        value={draft.text}
        aria-invalid={draft.unconfirmed || undefined}
        maxLength={4}
        placeholder={placeholder}
        disabled={disabled}
        className="w-24"
        onChange={(e) => draft.set(e.target.value)}
        onBlur={() => {
          const trimmed = draft.text.trim()
          if (trimmed === value) draft.reset()
          else void onSave(trimmed).then((err) => err && draft.failed(err, trimmed))
        }}
      />
      {/* Podgląd po prawej: od razu widać, jak będzie wyglądał numer po wpisaniu prefiksu,
          zamiast zgadywać, czy "C" skleja się z numerem, czy dostaje separator. Aktualizuje
          się przy pisaniu, zanim cokolwiek zostanie zapisane. */}
      <span className="flex-1 truncate text-right font-mono text-[13px] text-muted-foreground">
        {t("naming.examplePrefix")} {formatNumberExample(draft.text.trim(), digits, hex, sample, t("naming.exampleName"), withName)}
      </span>
    </div>
  )
}

export { NamingSettingsView }
