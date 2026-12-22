import { useState } from "react"
import { Languages } from "lucide-react"

import { ApiError, api } from "@/api/client"
import type { Item, NameTextsConflict, ProjectLanguage } from "@/api/types"
import { Button } from "@/components/ui/button"
import { ConfirmDialog } from "@/components/ui/confirm-dialog"
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui/dialog"
import { FormError } from "@/components/ui/form-error"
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
import { useDocumentationLanguages } from "@/features/project-languages/use-documentation-language-id"
import { readNameTexts } from "@/features/items/item-name-texts"
import { useLanguage } from "@/i18n/use-language"

// Przycisk tłumaczeń przy nazwie Części/Złożenia i okno na wzór tłumaczeń obróbki: na górze
// nazwa w głównym języku projektu, pod nią tłumaczenie na jeden wybrany z listy język.
// Zmiany w kilku językach zostają w szkicu do zapisu; pusta nazwa to brak tłumaczenia.
function ItemNameTranslationsDialog({
  item,
  disabled,
  onChanged,
}: {
  item: Item
  disabled: boolean
  onChanged: () => void | Promise<void>
}) {
  const { t } = useLanguage()
  const { main, others } = useDocumentationLanguages()
  const [open, setOpen] = useState(false)
  const [draft, setDraft] = useState<Record<number, string>>({})
  // What the draft started from: only what differs is saved, and the server refuses to write over
  // a translation that is another one by now.
  const [base, setBase] = useState<{ name: string; texts: Record<number, string> }>({ name: "", texts: {} })
  const [selectedId, setSelectedId] = useState<number | null>(null)
  const [error, setError] = useState("")
  const [pending, setPending] = useState(false)
  // After saving: how many namesakes (same project, kind and name) lack these translations.
  const [namesakes, setNamesakes] = useState(0)
  const [passing, setPassing] = useState(false)
  const [passError, setPassError] = useState("")

  const saved = readNameTexts(item.properties.nameTexts)
  const fromSaved = () => Object.fromEntries(saved.map((x) => [x.languageId, x.name])) as Record<number, string>
  const selected = others.find((l) => l.id === selectedId) ?? others[0]
  const hasText = (id: number) => !!draft[id]?.trim()

  async function save() {
    setPending(true)
    setError("")
    try {
      const textIn = (texts: Record<number, string>, id: number) => texts[id]?.trim() ?? ""
      const changes = others
        .filter((l) => textIn(draft, l.id) !== textIn(base.texts, l.id))
        .map((l) => ({ languageId: l.id, name: textIn(draft, l.id), was: textIn(base.texts, l.id) }))
      if (changes.length > 0) await api.updateNameTexts(item.id, base.name, changes)
      await onChanged()
      setOpen(false)
      // Translating one "Płyta" offers the same to its namesakes that lack it.
      if (others.some((l) => textIn(draft, l.id))) {
        const { count } = await api.getNamesakesWithoutTranslation(item.id).catch(() => ({ count: 0 }))
        setPassError("")
        setNamesakes(count)
      }
    } catch (err) {
      if (err instanceof ApiError && err.status === 409) await showConflict(JSON.parse(err.message))
      else setError(err instanceof Error ? err.message : t("item.translationsSaveFailed"))
    } finally {
      setPending(false)
    }
  }

  // The draft stays, and now starts from what is there: saving once more replaces it knowingly.
  async function showConflict({ name, conflicts }: NameTextsConflict) {
    const texts = { ...base.texts }
    for (const c of conflicts) texts[c.languageId] = c.name ?? ""
    setBase({ name, texts })
    const messages = conflicts.map((c) =>
      t("item.translationsConflict", {
        language: others.find((l) => l.id === c.languageId)?.code ?? "?",
        name: c.name ?? "—",
      })
    )
    if (name !== base.name) messages.unshift(t("item.translationsNameChanged", { name }))
    setError(messages.join(" ") + " " + t("item.translationsConflictHint"))
    await onChanged()
  }

  async function passOn() {
    setPassing(true)
    setPassError("")
    try {
      await api.passNameTranslationsToNamesakes(item.id)
      setNamesakes(0)
    } catch (err) {
      setPassError(err instanceof Error ? err.message : t("item.translationsSaveFailed"))
    } finally {
      setPassing(false)
    }
  }

  return (
    <>
      {namesakes > 0 && (
        <ConfirmDialog
          open
          title={t("item.namesakesTitle")}
          description={t("item.namesakesDescription", { name: item.fileName, count: namesakes })}
          confirmLabel={t("item.namesakesConfirm")}
          cancelLabel={t("item.namesakesSkip")}
          pending={passing}
          error={passError}
          onConfirm={passOn}
          onCancel={() => setNamesakes(0)}
        />
      )}
      <Dialog
        open={open}
        onOpenChange={(next) => {
          setOpen(next)
          if (next) {
            const initial = fromSaved()
            setDraft(initial)
            setBase({ name: item.fileName, texts: initial })
            setSelectedId((others.find((l) => !initial[l.id]) ?? others[0])?.id ?? null)
            setError("")
          }
        }}
      >
        <DialogTrigger
          render={
            <Button
              size="icon"
              variant="outline"
              className="shrink-0"
              aria-label={t("item.nameTranslations")}
              title={t("item.nameTranslations")}
            >
              <Languages className="size-4 text-muted-foreground" />
            </Button>
          }
        />
        <DialogContent className="sm:max-w-lg">
          <DialogHeader>
            <DialogTitle>{t("item.nameTranslationsTitle", { name: item.fileName })}</DialogTitle>
          </DialogHeader>

          {main && (
            <section className="rounded-lg bg-muted/50 p-3">
              <div className="mb-2 flex items-center gap-2 text-sm font-semibold">
                <span className="font-mono">{main.code}</span>
                <span>{main.name}</span>
                <span className="text-[12.5px] font-normal text-muted-foreground">{t("item.translationsMainNote")}</span>
              </div>
              <Input value={item.fileName} disabled aria-label={t("common.name")} />
            </section>
          )}

          {others.length > 0 && selected ? (
            <section className="flex flex-col gap-2">
              <Label htmlFor={`item-${item.id}-translation-language`}>{t("process.translationsLanguage")}</Label>
              <Select value={String(selected.id)} onValueChange={(v) => v && setSelectedId(Number(v))}>
                <SelectTrigger id={`item-${item.id}-translation-language`} className="w-full">
                  <SelectValue>
                    {(v: string) => {
                      const lang = others.find((l) => String(l.id) === v)
                      return lang ? <LanguageOption lang={lang} translated={hasText(lang.id)} /> : ""
                    }}
                  </SelectValue>
                </SelectTrigger>
                <SelectContent>
                  {others.map((lang) => (
                    <SelectItem key={lang.id} value={String(lang.id)}>
                      <LanguageOption lang={lang} translated={hasText(lang.id)} />
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
              <Label htmlFor={`item-${item.id}-translation-name`}>{t("common.name")}</Label>
              <Input
                key={selected.id}
                id={`item-${item.id}-translation-name`}
                value={draft[selected.id] ?? ""}
                disabled={disabled}
                onChange={(e) => setDraft((d) => ({ ...d, [selected.id]: e.target.value }))}
              />
            </section>
          ) : (
            <p className="text-sm text-muted-foreground">{t("process.translationsNoOtherLanguages")}</p>
          )}

          {disabled && <Hint>{t("item.translationsLockedHint")}</Hint>}
          <FormError>{error}</FormError>

          <DialogFooter>
            <Button variant="outline" onClick={() => setOpen(false)}>
              {disabled ? t("common.close") : t("common.cancel")}
            </Button>
            {!disabled && (
              <Button onClick={save} disabled={pending || others.length === 0}>
                {t("common.save")}
              </Button>
            )}
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  )
}

function LanguageOption({ lang, translated }: { lang: ProjectLanguage; translated: boolean }) {
  const { t } = useLanguage()
  return (
    <span className="flex items-center gap-2">
      <span className="w-9 font-mono text-[13px] font-semibold">{lang.code}</span>
      <span>{lang.name}</span>
      <span className={`text-[12px] ${translated ? "text-emerald-600 dark:text-emerald-400" : "text-muted-foreground"}`}>
        {translated ? t("process.translationsDone") : t("process.translationsMissing")}
      </span>
    </span>
  )
}

export { ItemNameTranslationsDialog }
