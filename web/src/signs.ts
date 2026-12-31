import { useEffect, useSyncExternalStore } from 'react'
import { api } from './api'
import { circle, rect } from './avatars'

export interface Sign {
  /** Kolor oznacza serwis, a rysunek to, kto ocenia. Kolory są w variables.css. */
  color: string
  shapes: string[]
}

/**
 * Znaki narysowane dla Filmodexu na siatce 32. To nie są logo tych usług i nie mogą ich przypominać: bez ich liter, kształtów i układu.
 * Dwie oceny z jednego serwisu mają ten sam kolor i inny rysunek.
 */
export const signs: Record<string, Sign> = {
  // Klatka filmu.
  imdb: { color: 'var(--server-green)', shapes: [`M7 6h18a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2Z${[8.5, 14.5, 20.5].map((y) => rect(7, y, 2.6, 3) + rect(22.4, y, 2.6, 3)).join('')}${rect(12, 8.5, 8, 6.5)}${rect(12, 17, 8, 6.5)}`] },
  // Dymek z sercem.
  community: { color: 'var(--color-rating-community)', shapes: ['M16 5c6.600 0 11.500 4.200 11.500 9.800S22.600 24.600 16 24.600c-1.200 0-2.400-.1-3.500-.4L6.500 27.500l1.300-5.700c-2-1.700-3.300-4.200-3.300-7C4.500 9.200 9.400 5 16 5ZM16 20.500s5.500-3.200 5.500-6.900a2.900 2.900 0 0 0-5.500-1.400 2.900 2.900 0 0 0-5.500 1.400c0 3.700 5.500 6.900 5.500 6.900Z'] },
  // Oko.
  trakt: { color: 'var(--server-blue)', shapes: [`M16 8c6 0 10.500 4 12.500 8-2 4-6.500 8-12.500 8S5.500 20 3.500 16C5.500 12 10 8 16 8Z${circle(16, 16, 5.2)}`, circle(16, 16, 2.8)] },
  // Otwarty dziennik.
  letterboxd: { color: 'var(--server-pink)', shapes: [`M15 9.500V26c-3-2-7-2.500-11-2V7.500c4-.5 8 0 11 2Z${rect(6.5, 12, 6, 1.6)}${rect(6.5, 15.7, 6, 1.6)}`, `M17 9.500V26c3-2 7-2.500 11-2V7.500c-4-.5-8 0-11 2Z${rect(19.5, 12, 6, 1.6)}${rect(19.5, 15.7, 6, 1.6)}`] },
  // Ołówek recenzenta.
  tomatoes: { color: 'var(--server-orange)', shapes: ['M21 4.500 27.500 11 24.700 13.800 18.200 7.300Z', 'M16.800 8.700 23.300 15.200 12.500 26 4.500 27.500 6 19.500Z'] },
  // Widownia od tyłu.
  popcorn: { color: 'var(--server-orange)', shapes: [circle(16, 10, 4), circle(7.5, 12.5, 3), circle(24.5, 12.5, 3), 'M9.500 26v-5a6.500 6.500 0 0 1 13 0v5Z', 'M3 26v-4.500A4.500 4.500 0 0 1 7.500 17q.8 0 1.500.25A8.500 8.500 0 0 0 7.500 22v4Z', 'M29 26v-4.500A4.500 4.500 0 0 0 24.500 17q-.8 0-1.500.25A8.500 8.500 0 0 1 24.500 22v4Z'] },
  // Słupki średniej.
  metacritic: { color: 'var(--server-teal)', shapes: [rect(5.5, 17, 5, 8), rect(13.5, 11.5, 5, 13.5), rect(21.5, 6, 5, 19)] },
  // Te same słupki w dymku.
  metacriticuser: { color: 'var(--server-teal)', shapes: [`M7 5h18a2.500 2.500 0 0 1 2.500 2.500V20a2.500 2.500 0 0 1-2.500 2.500H15l-6.500 5v-5H7A2.500 2.500 0 0 1 4.500 20V7.500A2.500 2.500 0 0 1 7 5Z${rect(9.5, 14.5, 3, 4.5)}${rect(14.5, 11.5, 3, 7.5)}${rect(19.5, 8.5, 3, 10.5)}`] },
  // Szpalta w gazecie.
  rogerebert: { color: 'var(--server-gray)', shapes: [`M7 5h18a2 2 0 0 1 2 2v18a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2Z${rect(8, 8.5, 16, 3.5)}${rect(8, 14.5, 7, 6)}${rect(17, 14.5, 7, 1.7)}${rect(17, 18.8, 7, 1.7)}${rect(8, 22.8, 16, 1.7)}`] },
  // Błysk z kreskówki.
  myanimelist: { color: 'var(--server-olive)', shapes: ['M13 6q1.500 8.500 10 10-8.500 1.500-10 10-1.500-8.500-10-10 8.500-1.500 10-10Z', 'M24 4.500q.7 4 4.500 4.700-3.800.7-4.500 4.700-.7-4-4.500-4.700 3.800-.7 4.500-4.700Z', 'M24.500 20q.5 3 3.500 3.500-3 .5-3.500 3.500-.5-3-3.500-3.500 3-.5 3.500-3.500Z'] },
}

interface Signs {
  maxBytes: number
  /** Obrazki administratora, które zastępują nasze znaki. */
  signs: { source: string; image: string }[]
}

// Jedna odpowiedź na całą kartę. Do tego czasu i po błędzie widać nasze znaki.
let known: Signs = { maxBytes: 0, signs: [] }
let wanted = false
const listeners = new Set<() => void>()

const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => void listeners.delete(listener)
}

export async function refreshSigns() {
  wanted = true
  try {
    known = await api<Signs>('GET', '/api/ratings/signs')
    listeners.forEach((listener) => listener())
  } catch {
    // Znak nie jest wart komunikatu o błędzie. Następny ekran z ocenami zapyta jeszcze raz.
    wanted = false
  }
}

export function useSigns(): Signs {
  useEffect(() => {
    if (!wanted) void refreshSigns()
  }, [])
  return useSyncExternalStore(subscribe, () => known)
}
