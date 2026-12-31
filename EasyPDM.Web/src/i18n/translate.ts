import { translations, type Language, type TranslationKey } from "@/i18n/translations"

export const LANGUAGE_STORAGE_KEY = "pdm_language"

export function readStoredLanguage(): Language {
  const stored = localStorage.getItem(LANGUAGE_STORAGE_KEY)
  return stored !== null && stored in translations ? (stored as Language) : "pl"
}

export function translate(language: Language, key: TranslationKey, params?: Record<string, string | number>): string {
  return Object.entries(params ?? {}).reduce(
    (text, [name, value]) => text.replaceAll(`{${name}}`, String(value)),
    translations[language][key] as string
  )
}
