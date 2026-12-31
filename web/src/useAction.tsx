import { useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api, ApiError } from './api'
import { Message } from './components/Message'

/** Treść błędu w języku interfejsu. Nieznany kod daje ogólny komunikat. */
function ErrorMessage({ error }: { error: unknown }) {
  const { t } = useTranslation()
  const code = error instanceof ApiError ? error.code : 'unknown'
  return <Message kind="error">{t([`errors.${code}`, 'errors.unknown'])}</Message>
}

/** Wykonuje akcję, blokuje przyciski w trakcie i pokazuje błąd. */
export function useAction() {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>()

  async function run(action: () => Promise<void>) {
    setBusy(true)
    setError(undefined)
    try {
      await action()
    } catch (caught) {
      setError(caught)
    } finally {
      setBusy(false)
    }
  }

  return { busy, run, alert: error !== undefined && <ErrorMessage error={error} /> }
}

/** Pobiera dane spod adresu. Po zmianie adresu nie pokazuje danych poprzedniego, chyba że keep: wtedy zostają do przyjścia nowych. */
export function useLoad<T>(path: string, keep = false) {
  const [result, setResult] = useState<{ path: string; data?: T; error?: unknown }>()
  // Wspólna numeracja obu sposobów pobierania: starsza odpowiedź nie może zastąpić nowszej ani widoku spod innego adresu.
  const sent = useRef(0)
  const shown = useRef(0)
  const latest = useRef(path)

  async function ask(): Promise<void> {
    const mine = ++sent.current
    const from = latest.current
    /** Czy na tę odpowiedź jeszcze ktoś czeka. */
    const isWanted = () => mine > shown.current && (shown.current = mine) > 0
    try {
      const data = await api<T>('GET', from)
      if (isWanted()) setResult({ path: from, data })
    } catch (error) {
      // Błąd pytania, na które nikt już nie czeka, nikogo nie dotyczy.
      if (isWanted()) throw error
    }
  }

  useEffect(() => {
    latest.current = path
    ask().catch((error) => setResult({ path, error }))
    return () => {
      shown.current = sent.current
    }
  }, [path])

  // Zawsze pyta o obecny adres, także gdy akcja zaczęła się jeszcze przy poprzednim.
  const reload = ask

  const current = keep || result?.path === path ? result : undefined
  return { data: current?.data, reload, alert: current?.error !== undefined && <ErrorMessage error={current.error} /> }
}

/**
 * Pobiera dane, o które pyta się treścią żądania, bo numerów osób i grup nie wpisujemy do adresu. Bez treści (null) nie pyta.
 * Do przyjścia nowych danych zostają poprzednie. Z every pyta co tyle milisekund, gdy karta jest widoczna.
 */
export function useAsk<T>(path: string, body: object | null, every?: (data: T) => number | null) {
  const text = body && JSON.stringify(body)
  const latest = useRef({ path, body, text })
  const [result, setResult] = useState<{ text: string; data?: T; error?: unknown }>()
  // Starsza odpowiedź nie może zastąpić nowszej.
  const sent = useRef(0)
  const shown = useRef(0)

  async function ask() {
    // Obecna treść, także gdy akcja zaczęła się jeszcze przy poprzedniej.
    const { path, body, text } = latest.current
    if (!text) return
    const mine = ++sent.current
    const show = (next: (before: typeof result) => typeof result) => {
      if (mine <= shown.current) return
      shown.current = mine
      setResult(next)
    }
    await api<T>('POST', path, body).then(
      (data) => show(() => ({ text, data })),
      // Chwilowa awaria nie zabiera tego, co już widać.
      (error) => show((before) => (before?.data && error instanceof ApiError && (error.status === 0 || error.status >= 500) ? { ...before, error } : { text, error })),
    )
  }

  const reload = () => {
    shown.current = sent.current
    return ask()
  }

  useEffect(() => {
    latest.current = { path, body, text }
    void reload()
    return () => {
      shown.current = sent.current
    }
  }, [path, text])

  const wait = (result?.data !== undefined && every?.(result.data)) || null
  useEffect(() => {
    if (!wait) return
    const again = () => document.hidden || void ask()
    const timer = setInterval(again, wait)
    document.addEventListener('visibilitychange', again)
    return () => {
      clearInterval(timer)
      document.removeEventListener('visibilitychange', again)
    }
  }, [path, text, wait])

  const current = text ? result : undefined
  return { data: current?.data, waiting: !!text && result?.text !== text, reload, alert: current?.error !== undefined && <ErrorMessage error={current.error} /> }
}
