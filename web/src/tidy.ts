import type { TFunction } from 'i18next'
import type { AudioTrack, SubtitleTrack } from './components/Tracks'

export const areas = ['gaps', 'duplicates'] as const
export type Area = (typeof areas)[number]

/** Widoki każdego działu. Pierwszy jest domyślny. */
export const kinds: Record<Area, readonly string[]> = {
  gaps: ['missing', 'gap', 'whole', 'latest', 'different', 'unknown', 'complete'],
  duplicates: ['plain', 'versions'],
}

/** Zakresy numerów, np. [[3, 3], [7, 9]]. */
type Ranges = [number, number][]

export interface SeasonGap {
  season: number
  kind: 'gap' | 'whole' | 'latest' | 'specials'
  aired: number
  count: number
  /** Puste, gdy TMDB podaje tylko liczbę. */
  missing: Ranges
  first: number
  last: number
}

export interface SeriesGaps {
  state: 'missing' | 'complete' | 'different' | 'unknown'
  basis: 'tvdb' | 'tmdb' | null
  seasons: SeasonGap[]
  /** Pliki, których nie da się przypisać do odcinka. */
  unplaced: number
  owned: number
  total: number | null
}

export interface TidyFile {
  role: 'best' | 'extra' | 'version'
  differences: string[]
  libraryId: string
  number: number | null
  numberEnd: number | null
  width: number | null
  height: number | null
  videoRange: string | null
  videoCodec: string | null
  edition: string | null
  runtimeMinutes: number | null
  /** W bajtach. */
  size: number | null
  audio: AudioTrack[]
  subtitles: SubtitleTrack[]
}

export interface DuplicateGroup {
  season: number | null
  number: number | null
  numberEnd: number | null
  airDate: string | null
  title: string | null
  reasons: string[]
  files: TidyFile[]
}

export interface TidyRow {
  instanceId: string
  mediaId: string
  type: 'movie' | 'series'
  title: string
  year: number | null
  coverUrl: string | null
  count: number
  /** Ile zajmują nadmiarowe pliki o znanym rozmiarze. */
  bytes: number
  gaps: SeriesGaps | null
  /** Sezony pominięte osobno. Null: cały tytuł albo zwykła lista. */
  skippedSeasons: number[] | null
  duplicates: { episodes: number; files: number; seasons: (number | null)[]; groups: DuplicateGroup[] | null } | null
}

export interface TidyServer {
  instanceId: string
  name: string
  importing: boolean
  lowBelow: number
  libraries: { libraryId: string; name: string }[]
}

export interface TidyList {
  area: Area
  skipped: boolean
  servers: TidyServer[]
  counts: Record<Area | 'files', Record<string, number>>
  /** Miejsce wszystkich nadmiarowych plików. */
  extraBytes: number
  total: number
  page: number
  pageSize: number
  rows: TidyRow[]
}

export const rangesText = (ranges: Ranges) => ranges.map(([from, to]) => (from === to ? `${from}` : to === from + 1 ? `${from}, ${to}` : `${from}–${to}`)).join(', ')

export const seasonName = (t: TFunction, season: number | null) => (season === null ? t('series.unknownSeason') : season === 0 ? t('series.specials') : t('series.season', { number: season }))
