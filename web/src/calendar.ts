import type { TFunction } from 'i18next'
import type { ShownService } from './subscriptions'
import { countryName, formatDay } from './format'

/** Dzień jako „2031-03-05”. Premiera nie ma godziny, więc nigdzie nie robimy z niej chwili w jakiejś strefie. */
export type Day = string

export interface Premiere {
  mediaId: string
  /** release: rodzaj nieznany. air: odcinki. */
  kind: 'cinema' | 'digital' | 'tv' | 'release' | 'air'
  /** Null: data światowa. */
  country: string | null
  season: number
  day: Day
  first: number
  last: number
  count: number
  here: number
  source: 'tmdb' | 'tvdb' | 'portal'
}

/**
 * Wpis kalendarza: jeden tytuł jednego dnia. Ta sama premiera w kilku krajach albo w kinie i na platformie to jeden wpis.
 * Role: premiere, unsure (nie wiadomo, co było pierwsze), later (np. VOD po kinie), again (wznowienie), episode (odcinek w trakcie sezonu).
 */
export interface CalendarEntry extends Omit<Premiere, 'kind' | 'country'> {
  role: 'premiere' | 'unsure' | 'later' | 'again' | 'episode'
  kinds: Premiere['kind'][]
  /** Wybrane kraje, a „world” to najwcześniejsza data na świecie. Puste przy odcinkach. */
  places: string[]
  /** Wybrane kraje bez żadnej daty. */
  missing: string[]
  services: ShownService[]
  /** Na platformie, którą ta osoba opłaca. */
  subscribed: boolean
  /** Mało ważny tytuł, który ma tylko datę światową. Na dzień widać kilka, a resztę po kliknięciu. Brak w starszym API. */
  worldOnly?: boolean
}

/** Data bez dnia: sam rok albo rok z miesiącem. */
export interface Undated {
  kind: Premiere['kind']
  month: number | null
  year: number
  source: Premiere['source']
}

export interface CalendarTitle {
  mediaId: string
  type: 'movie' | 'series'
  title: string
  year: number | null
  coverUrl: string | null
  countries: string[]
  genres: string[]
  genreKeys: string[]
  /** Coś z tego tytułu jest na serwerach tej osoby. */
  mine: boolean
}

export interface CalendarData {
  today: Day
  /** Kraje, których premiery pokazujemy. */
  countries: string[]
  tmdb: boolean
  /** Czy ta osoba wybrała jakieś platformy. */
  subscriptions: boolean
  entries: (CalendarEntry & { tracked: boolean })[]
  more: boolean
  undated: (Undated & { mediaId: string; tracked: boolean })[]
  titles: CalendarTitle[]
}

export interface TrackChoice {
  kinds: string[]
  server: boolean
  whole: boolean
  /** Pojawienie się w moich subskrypcjach. Brak w starszym API. */
  subscribed?: boolean
}

/** Co śledzimy: tytuł, sezon albo kolekcję. */
export interface TrackTarget {
  mediaId?: string | null
  collectionId?: number | null
  /** Tytuł spoza katalogu z kolekcji „na podstawie”. Śledzenie doda go do katalogu. */
  workItem?: number | null
  season?: number
}

export interface TrackedData {
  today: Day
  tracks: {
    mediaId: string | null
    season: number
    collectionId: number | null
    choice: TrackChoice
    title: CalendarTitle | null
    name: string | null
    next: (Omit<Premiere, 'mediaId' | 'here'> & { title: string | null }) | null
    someday: { year: number; month: number | null } | null
  }[]
  worth: CalendarTitle[]
  defaults: TrackChoice
  link: { since: string } | null
  isLocal: boolean
}

export const premiereKinds = ['cinema', 'digital', 'tv', 'release', 'air'] as const
export const kindsOf = (type: 'movie' | 'series') => (type === 'series' ? ['air'] : ['cinema', 'digital', 'tv'])

const pad = (value: number) => String(value).padStart(2, '0')
/** Rachunek na dniach w UTC, więc zmiana czasu niczego nie przesuwa. */
export const addDays = (day: Day, days: number): Day => new Date(Date.parse(`${day}T00:00:00Z`) + days * 86_400_000).toISOString().slice(0, 10)
export const addMonths = (month: string, months: number) => {
  const [year, number] = month.split('-').map(Number)
  const total = year * 12 + number - 1 + months
  return `${Math.floor(total / 12)}-${pad((total % 12) + 1)}`
}

/** Pełne tygodnie miesiąca, od poniedziałku. */
export function weeksOf(month: string): Day[][] {
  const first = `${month}-01`
  const start = addDays(first, -((new Date(`${first}T00:00:00Z`).getUTCDay() + 6) % 7))
  const weeks: Day[][] = []
  for (let day = start; day < `${addMonths(month, 1)}-01`; day = addDays(day, 7)) weeks.push(Array.from({ length: 7 }, (_, index) => addDays(day, index)))
  return weeks
}

const inUtc = (day: Day, language: string, options: Intl.DateTimeFormatOptions) => new Date(`${day}T00:00:00Z`).toLocaleDateString(language, { ...options, timeZone: 'UTC' })
export const monthName = (month: string, language: string) => inUtc(`${month}-01`, language, { month: 'long', year: 'numeric' })
export const weekday = (day: Day, language: string, style: 'short' | 'long' = 'short') => inUtc(day, language, { weekday: style })
export const longDay = (day: Day, language: string) => inUtc(day, language, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })

/** Sam rok albo miesiąc z rokiem. Brakującego dnia nie zgadujemy. */
export const someday = ({ year, month }: { year: number; month: number | null }, language: string) => (month ? monthName(`${year}-${pad(month)}`, language) : String(year))

/** Sezon i odcinki, np. „Sezon 2, odcinki 3–5”. Bez numerów to cały sezon. */
export const episodesText = (t: TFunction, season: number, first?: number | null, last?: number | null) =>
  t(first == null ? 'calendar.wholeSeason' : last != null && last > first ? 'calendar.episodes' : 'calendar.episode', { season, first, last })

/** Co się dzieje tego dnia, np. „w kinach” albo „Sezon 2, odcinek 3”. */
export const premiereText = (t: TFunction, entry: Pick<Premiere, 'kind' | 'season' | 'first' | 'last'>) =>
  entry.kind === 'air' ? episodesText(t, entry.season, entry.first, entry.last) : t(`calendar.kinds.${entry.kind}`)

/** Czyja to data: kraj albo „data światowa”. Odcinki i data bez rodzaju nie mają kraju. */
export const placeText = (t: TFunction, language: string, { kind, country }: Pick<Premiere, 'kind' | 'country'>) =>
  country ? countryName(country, language) : kind === 'air' || kind === 'release' ? null : t('calendar.world')

/** Miejsca wpisu, np. „świat i Polska”. Pusty tekst przy odcinkach. */
export const placesText = (t: TFunction, language: string, places: string[]) =>
  new Intl.ListFormat(language).format([...(places.includes('world') ? [t('calendar.worldPlace')] : []), ...places.filter((place) => place !== 'world').map((place) => countryName(place, language)).sort((a, b) => a.localeCompare(b, language))])

/** Co, gdzie i skąd to wiemy, np. „w kinach · świat i Polska · źródło: TMDB”. */
export function entryText(t: TFunction, language: string, entry: Omit<CalendarEntry, 'mediaId' | 'subscribed'>) {
  const air = entry.kinds[0] === 'air'
  return [
    entry.role !== 'premiere' && entry.role !== 'episode' && t(`calendar.roles.${entry.role}`),
    air ? episodesText(t, entry.season, entry.first, entry.last) : new Intl.ListFormat(language).format(entry.kinds.map((kind) => t(`calendar.kinds.${kind}`))),
    air && entry.role === 'premiere' && t(entry.season === 1 ? 'calendar.newSeries' : 'calendar.newSeason'),
    [placesText(t, language, entry.places), entry.missing.length > 0 && (entry.missing.join() === 'PL' ? t('calendar.noPolishDate') : t('calendar.missing', { countries: placesText(t, language, entry.missing) }))].filter(Boolean).join(', '),
  ].filter((part): part is string => !!part)
}

export const quickChoices = ['all', 'cinema', 'netflix', 'platforms', 'mine', 'later', 'here', 'tracked'] as const
export type QuickChoice = (typeof quickChoices)[number]

/** Szybki wybór nad kalendarzem. Późniejsze wydania i wznowienia widać tylko pod własnym przyciskiem i przy śledzonych. */
export function fits(choice: QuickChoice, entry: CalendarEntry & { tracked: boolean }, isHere: boolean) {
  const later = entry.role === 'later' || entry.role === 'again'
  if (choice === 'later') return later
  if (choice === 'tracked') return entry.tracked
  if (later) return false
  if (choice === 'cinema') return entry.kinds.includes('cinema')
  if (choice === 'netflix') return entry.services.some(({ service }) => service === 'netflix')
  if (choice === 'platforms') return entry.services.some(({ service }) => service !== 'netflix') || (entry.services.length === 0 && atHome(entry))
  if (choice === 'mine') return entry.subscribed
  return choice === 'all' || isHere
}

/** Premiera do obejrzenia w domu, czyli taka, przy której liczy się platforma. */
export const atHome = ({ kinds }: Pick<CalendarEntry, 'kinds'>) => kinds.some((kind) => kind === 'digital' || kind === 'tv' || kind === 'air')

export const sourceText = (t: TFunction, source: Premiere['source']) => t(`calendar.sources.${source}`)

/** Najbliższa data w jednym wierszu. */
export const nextText = (t: TFunction, language: string, next: Pick<Premiere, 'kind' | 'season' | 'first' | 'last' | 'country' | 'day' | 'source'>) =>
  [formatDay(next.day, language), premiereText(t, next), placeText(t, language, next), sourceText(t, next.source)].filter(Boolean).join(' · ')

/** Jednym zdaniem, o czym portal powie. */
export function choiceText(t: TFunction, language: string, choice: TrackChoice, type: 'movie' | 'series') {
  const parts = [...choice.kinds.map((kind) => t(`tracking.about.${kind}`)), choice.server && t('tracking.about.server'), choice.subscribed && t('tracking.about.subscribed')].filter((part) => typeof part === 'string')
  return [parts.length > 0 && new Intl.ListFormat(language).format(parts), type === 'series' && t(choice.whole ? 'tracking.whole' : 'tracking.each')].filter(Boolean).join(' · ')
}
