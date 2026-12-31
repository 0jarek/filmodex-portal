import { useEffect, useRef, useState } from 'react'
import { api, ApiError } from './api'

export const letters = '/api/admin/newsletters'
export const writtenLanguages = ['pl', 'en'] as const
export type Written = (typeof writtenLanguages)[number]
export type LetterState = 'draft' | 'scheduled' | 'sending' | 'paused' | 'done' | 'stopped'

export interface LetterText {
  subject: string
  intro: string
  outro: string
  html: string
}

/** Co wypadło z własnego HTML i czego brakuje do wysłania. */
export interface Check {
  removed: { language: Written; kind: string; name: string; count: number }[]
  missing: string[]
  withList: boolean
}

/** To, co zmienia administrator. */
export interface Draft {
  kind: 'template' | 'html'
  content: Record<Written, LetterText>
  /** Wybrane tytuły w kolejności z maila. */
  titles: string[]
  since: string
  until: string
  showMax: number
  whenEmpty: 'text' | 'nothing'
}

export interface Letter extends Draft {
  newsletterId: string
  version: number
  state: LetterState
  scheduledAt: string | null
  /** Do kiedy sięgał poprzedni wysłany newsletter. */
  lastUntil: string | null
  check: Check
}

export interface LetterRow {
  newsletterId: string
  state: LetterState
  subject: string
  changedAt: string
  scheduledAt: string | null
  startedAt: string | null
  finishedAt: string | null
  people: number
  sent: number
  failed: number
  skipped: number
  error: string | null
}

export interface LetterList {
  canMail: boolean
  readers: number
  perMinute: number
  newsletters: LetterRow[]
}

/** Data do pola z datą i godziną, w czasie tego urządzenia. */
export function toLocal(value: string) {
  const date = new Date(value)
  return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 16)
}

const delay = 800

/** Szkic, który zapisuje się sam chwilę po zmianie. Zapisy idą po kolei, bo każdy podaje wersję poprzedniego. */
export function useDraft(letter: Letter) {
  const { kind, content, titles, since, until, showMax, whenEmpty } = letter
  const [draft, setDraft] = useState<Draft>({ kind, content, titles, since, until, showMax, whenEmpty })
  const [saved, setSaved] = useState({ version: letter.version, check: letter.check })
  const [state, setState] = useState<'saved' | 'saving' | 'failed'>('saved')
  const [error, setError] = useState<ApiError>()
  const work = useRef({ version: letter.version, draft, dirty: false, stale: false, timer: 0, queue: Promise.resolve() })

  /** Zapisuje to, co czeka. Zwraca, czy zapisany jest już najnowszy szkic. */
  const flush = () => {
    const now = work.current
    window.clearTimeout(now.timer)
    now.queue = now.queue.then(async () => {
      if (!now.dirty || now.stale) return
      now.dirty = false
      try {
        const result = await api<{ version: number; check: Check }>('PUT', `${letters}/${letter.newsletterId}`, { version: now.version, ...now.draft })
        now.version = result.version
        setSaved(result)
        setError(undefined)
        if (!now.dirty) setState('saved')
      } catch (caught) {
        now.dirty = true
        // Nowszą wersję z innej karty zastąpiłby stary tekst, więc dalej już nie zapisujemy.
        now.stale = caught instanceof ApiError && caught.code === 'newsletter_changed'
        setError(caught instanceof ApiError ? caught : new ApiError(0, 'unknown'))
        setState('failed')
      }
    })
    return now.queue.then(() => !now.dirty)
  }

  const change = (part: Partial<Draft>) => {
    const now = work.current
    now.draft = { ...now.draft, ...part }
    now.dirty = true
    setDraft(now.draft)
    setState('saving')
    window.clearTimeout(now.timer)
    now.timer = window.setTimeout(flush, delay)
  }

  useEffect(() => {
    const leave = (event: BeforeUnloadEvent) => work.current.dirty && event.preventDefault()
    window.addEventListener('beforeunload', leave)
    return () => {
      window.removeEventListener('beforeunload', leave)
      void flush()
    }
  }, [])

  return { draft, change, flush, state, error, ...saved }
}
