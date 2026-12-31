import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from './api'

interface NoticeSummary {
  unread: number
  /** Nowe prośby na serwerach, którymi ta osoba zarządza. */
  newRequests: number
  /** Język maili. Pusty, dopóki portal go nie zna. */
  language: string
}

const changed = 'filmodex:notices'
const every = 60_000

/** Mówi liczbom w menu, że coś się właśnie zmieniło. */
export const refreshNotices = () => window.dispatchEvent(new Event(changed))

/** Liczby do menu. Odświeżają się po zmianie ekranu, po decyzji i co minutę, gdy karta jest widoczna. */
export function useNotices(signedIn: boolean, screen: string) {
  const { i18n } = useTranslation()
  const [summary, setSummary] = useState<NoticeSummary>()
  const language = i18n.language

  useEffect(() => {
    if (!signedIn) return setSummary(undefined)
    let current = true
    const load = () =>
      void api<NoticeSummary>('GET', '/api/notices/summary').then(
        (data) => current && setSummary(data),
        () => undefined,
      )
    load()
    const timer = setInterval(() => document.hidden || load(), every)
    window.addEventListener(changed, load)
    return () => {
      current = false
      clearInterval(timer)
      window.removeEventListener(changed, load)
    }
  }, [signedIn, screen])

  // Maile przychodzą w języku strony.
  const saved = summary?.language
  useEffect(() => {
    if (saved === undefined || saved === language) return
    api('PUT', '/api/account/language', { language }).then(
      () => setSummary((current) => current && { ...current, language }),
      () => undefined,
    )
  }, [saved, language])

  return summary
}
