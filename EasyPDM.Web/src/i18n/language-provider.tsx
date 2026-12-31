import { useCallback, useEffect, useState, type ReactNode } from "react"

import { LanguageContext } from "@/i18n/language-context"
import { LANGUAGE_STORAGE_KEY, readStoredLanguage, translate } from "@/i18n/translate"
import type { Language, TranslationKey } from "@/i18n/translations"

function LanguageProvider({ children }: { children: ReactNode }) {
  const [language, setLanguageState] = useState<Language>(readStoredLanguage)

  // For screen readers, and for browsers that offer to translate a page in another language.
  useEffect(() => {
    document.documentElement.lang = language
  }, [language])

  const setLanguage = useCallback((next: Language) => {
    setLanguageState(next)
    localStorage.setItem(LANGUAGE_STORAGE_KEY, next)
  }, [])

  const t = useCallback(
    (key: TranslationKey, params?: Record<string, string | number>) => translate(language, key, params),
    [language]
  )

  return (
    <LanguageContext.Provider value={{ language, setLanguage, t }}>
      {children}
    </LanguageContext.Provider>
  )
}

export { LanguageProvider }
