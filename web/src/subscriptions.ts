import { useEffect, useSyncExternalStore } from 'react'
import { api } from './api'

/** Serwis z logo. service to klucz wspólny dla odmian tej samej platformy. */
export interface ShownService {
  service: string
  name: string
  logoUrl: string | null
}

/** Odpowiedź /api/account/subscriptions. */
export interface SubscriptionState {
  /** Czy portal pobiera dane o VOD. */
  enabled: boolean
  country: string
  visibility: 'me' | 'friends' | 'everyone'
  /** Liczą się też serwisy bezpłatne i z reklamami. */
  free: boolean
  /** Od najczęstszych. names to wszystkie odmiany, np. z reklamami. */
  services: (ShownService & { names: string[]; titles: number })[]
  own: string[]
  /** Wybrane, których TMDB już nie podaje. */
  gone: { service: string; name: string }[]
}

// Tylko w pamięci karty, tak samo jak obrazki osób.
let known = new Map<string, ShownService[]>()
const listeners = new Set<() => void>()
const waiting = new Set<string>()
const atOnce = 200

const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => void listeners.delete(listener)
}

/** Jedno zapytanie o wszystkie osoby, które właśnie pojawiły się na ekranie. */
async function askAll() {
  const people = [...waiting]
  waiting.clear()
  for (let from = 0; from < people.length; from += atOnce) {
    const part = people.slice(from, from + atOnce)
    try {
      const { subscriptions } = await api<{ subscriptions: { personId: string; services: ShownService[] }[] }>('POST', '/api/subscriptions', { people: part })
      known = new Map(known)
      // Kogo nie ma w odpowiedzi, ten nic nie pokazuje, także gdy przed chwilą było coś widać.
      part.forEach((person) => known.delete(person))
      subscriptions.forEach(({ personId, services }) => known.set(personId, services))
      listeners.forEach((listener) => listener())
    } catch {
      return // To dodatek przy nazwie, więc bez niego nic się nie dzieje.
    }
  }
}

/** Serwisy innej osoby, jeżeli wolno mi je zobaczyć. */
export function useServices(person: string) {
  useEffect(() => {
    if (waiting.size === 0) queueMicrotask(() => void askAll())
    waiting.add(person)
  }, [person])
  return useSyncExternalStore(subscribe, () => known.get(person))
}
