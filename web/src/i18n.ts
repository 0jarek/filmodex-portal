import i18next from 'i18next'
import { initReactI18next } from 'react-i18next'
import en from './locales/en.json'
import pl from './locales/pl.json'

export const languages = ['pl', 'en'] as const
const storageKey = 'language'

function initialLanguage(): string {
  const saved = localStorage.getItem(storageKey)
  if (languages.some((language) => language === saved)) return saved!
  return navigator.language.startsWith('pl') ? 'pl' : 'en'
}

void i18next.use(initReactI18next).init({
  resources: { pl: { translation: pl }, en: { translation: en } },
  lng: initialLanguage(),
  fallbackLng: 'en',
  interpolation: { escapeValue: false },
})

document.documentElement.lang = i18next.language
i18next.on('languageChanged', (language) => {
  localStorage.setItem(storageKey, language)
  document.documentElement.lang = language
})

export default i18next
