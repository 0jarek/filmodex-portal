import { useEffect, useState } from 'react'
import { api } from './api'
import { filterNames } from './components/Filters'

/** Jak portal zrozumiał wpisaną frazę. Nazwy filtrów są takie same jak w adresie. */
export interface Understood {
  filters: Record<string, string[]>
  /** Słowa do szukania w tytułach, osobach i opisach. */
  text: string
  ignored: string[]
  corrected: string[]
  /** Część frazy, która jest tytułem, choć brzmi jak filtr. */
  title: string | null
  /** To samo odczytane jako filtry, gdy wygrał tytuł. */
  other: { filters: Record<string, string[]>; text: string } | null
}

export interface MySearch {
  id: string
  name: string | null
  /** Adres wyników bez „/search?”. */
  query: string
  phrase: string
}

export interface MySearches {
  saved: MySearch[]
  recent: MySearch[]
}

export const phrasePath = (phrase: string) => `/api/movies/phrase?${new URLSearchParams({ q: phrase })}`
const many = ['genre', 'noGenre', 'country', 'noCountry', 'resolution', 'audio', 'subtitles', 'language', 'service', 'library', 'by']

/** Adres wyników: filtry z frazy razem z wybranymi ręcznie. Przy wartościach, które się wykluczają, ważniejsza jest fraza. */
export function resultsQuery(phrase: string, understood: Pick<Understood, 'filters' | 'text'> | undefined, manual = new URLSearchParams()) {
  const query = new URLSearchParams(manual)
  for (const name of ['q', 'phrase', 'page']) query.delete(name)
  for (const [name, values] of Object.entries(understood?.filters ?? {})) {
    const before = many.includes(name) ? query.getAll(name) : []
    query.delete(name)
    if (name === 'type' && values[0] === 'all') continue
    for (const value of new Set([...before, ...values])) query.append(name, value)
  }
  const text = understood ? understood.text : phrase
  if (text) query.set('q', text)
  // Bez tego dopisku strona szuka dokładnie wpisanych słów.
  if (text !== phrase || Object.keys(understood?.filters ?? {}).length > 0) query.set('phrase', phrase)
  return query.toString()
}

/** Filtry wybrane ręcznie. Te z poprzedniej frazy znikają razem z nią. */
export function manualFilters(params: URLSearchParams) {
  if (params.has('phrase')) return new URLSearchParams()
  return new URLSearchParams([...params].filter(([name]) => name !== 'q' && (name === 'type' || (filterNames as readonly string[]).includes(name)) && (name !== 'by' || params.has('byFrom') || params.get('sort') === 'source')))
}

/** Zapisany ranking otwiera się na swoim ekranie, a wszystko inne na ekranie wyników. */
export const searchPath = (query: string) => `${new URLSearchParams(query).has('ranking') ? '/ranking' : '/search'}?${query}`

/** Własne zapisane i ostatnie wyszukiwania. Bez nich portal działa dalej, więc błąd nic nie pokazuje. */
export function useMySearches(wanted: boolean) {
  const [found, setFound] = useState<MySearches>()
  const load = () => api<MySearches>('GET', '/api/searches').then(setFound, () => undefined)
  useEffect(() => {
    if (wanted) void load()
  }, [wanted])
  return { searches: found, reload: load }
}
