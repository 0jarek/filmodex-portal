import type { TFunction } from 'i18next'
import type { MovieTile } from './components/MovieCard'
import type { PersonRef } from './components/PersonLink'
import { countryName, languageName } from './format'
import { genreName } from './genres'

/** Cecha tytułu: osoba, gatunek, kraj i tak dalej. */
export interface Feature {
  kind: string
  key: string
  /** Kraj przy połączeniu gatunku z krajem. */
  second: string | null
  person: PersonRef | null
}

/** Jeden składnik podpowiedzi. */
export interface SuggestionPart {
  kind: string
  /** Czy pomógł, czy zaszkodził. */
  up: boolean
  feature: Feature | null
  /** Tytuły tej osoby, z których to wynika. */
  titles: { mediaId: string; title: string; signal: string; rating: number | null }[]
  count: number
  watched: number
  season: number | null
  seenSeason: number | null
  /** Co łączy podpowiedź z tytułem z powodu. */
  links: Feature[]
}

export interface Suggestion {
  movie: MovieTile
  reason: SuggestionPart
  parts: SuggestionPart[]
}

/** off: wyłączone, new: portal nic jeszcze nie wie o tej osobie, few: wie za mało na pewne podpowiedzi, error: nie udało się ich policzyć (tylko strona główna). */
export type SuggestionState = 'off' | 'new' | 'few' | 'ready' | 'error'

export interface SuggestionPage {
  state: SuggestionState
  here?: Suggestion[]
  outside?: Suggestion[]
  best?: MovieTile[]
  fresh?: MovieTile[]
}

/** Od tylu obejrzanych tytułów wolno napisać „często oglądasz”. */
const often = 3

const list = (language: string, items: string[]) => new Intl.ListFormat(language, { type: 'conjunction' }).format(items)

/** Nazwa cechy w języku strony, np. „komedia, Francja”. */
export function featureName(t: TFunction, language: string, { kind, key, second, person }: Feature): string {
  if (person) return person.name
  if (kind === 'genre') return genreName(t, key, key)
  if (kind === 'mix') return `${genreName(t, key, key)}, ${countryName(second ?? '', language)}`
  if (kind === 'country') return countryName(key, language)
  if (kind === 'language') return t('suggestions.language', { name: languageName(key, language) })
  if (kind === 'decade') return t('suggestions.decade', { from: key, to: Number(key) + 9 })
  if (kind === 'type') return t(`kinds.${key}`)
  return key
}

/** Składnik jednym zdaniem. Każde mówi tylko to, co naprawdę zmieniło wynik. */
export function partText(t: TFunction, language: string, part: SuggestionPart): string {
  const [first] = part.titles
  const quoted = part.titles.map(({ title }) => t('suggestions.quoted', { title }))
  const titles = list(language, quoted)
  const name = part.feature ? featureName(t, language, part.feature) : ''
  if (part.kind === 'season') return t('suggestions.reasons.season', { season: part.season, seen: part.seenSeason })
  if (part.kind === 'quality') return t(part.up ? 'suggestions.reasons.goodRatings' : 'suggestions.reasons.badRatings')
  // Tytuł mógł w międzyczasie zniknąć z katalogu.
  if (part.kind === 'next' || part.kind === 'because' || part.kind === 'own') {
    if (!first) return t('suggestions.reasons.gone')
    return part.kind === 'next' ? t('suggestions.reasons.next', { title: first.title }) : t(`suggestions.${part.kind === 'own' ? 'own' : 'because'}.${first.signal}`, { title: first.title, rating: first.rating })
  }
  if (!part.up) return t('suggestions.reasons.against', { name: part.kind === 'director' ? t('suggestions.reasons.directing', { name }) : part.kind === 'collection' ? t('suggestions.reasons.sameCollection') : name, titles })
  if (part.kind === 'director' || part.kind === 'creator' || part.kind === 'actor' || part.kind === 'collection') return t(`suggestions.reasons.${part.kind}`, { name, titles })
  return part.watched >= often ? t('suggestions.reasons.often', { name, count: part.watched }) : t('suggestions.reasons.fits', { name, titles })
}

/** Co łączy oba tytuły, np. „Nowak, dramat i Polska”. */
export const linksText = (t: TFunction, language: string, part: SuggestionPart) =>
  part.links.length > 0 ? t('suggestions.links', { names: list(language, part.links.map((feature) => featureName(t, language, feature))) }) : null
