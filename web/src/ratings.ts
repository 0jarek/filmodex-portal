import type { TFunction } from 'i18next'

/** Ocena z jednego źródła, we własnej skali. */
export interface SourceRating {
  source: string
  value: number
  scale: number
  /** Null, gdy źródło nie podaje liczby głosów. */
  votes: number | null
}

export interface OutsideRating extends SourceRating {
  url: string | null
  /** Skąd ma ją portal. Od tego zależy podpis pod ocenami. */
  origin: 'imdb' | 'mdblist'
}

/** Oceny tytułu z wybranych źródeł i wynik w skali 0-10, gdy lista jest według niego ułożona. */
export interface Score {
  score: number | null
  ratings: (SourceRating & { origin: string })[]
}

export interface RankingChoice {
  /** Źródła, które mają jakieś oceny, i ile tytułów je ma. */
  sources: { source: string; movie: number; series: number; fromMdblist: { movie: boolean; series: boolean } }[]
  total: { movie: number; series: number }
  by: string[]
  /** Null: zwykła liczba dla wybranych źródeł. */
  minVotes: number | null
  communityVotes: number
}

const percents = ['trakt', 'tomatoes', 'popcorn']

/** Ocena tak, jak podaje ją źródło: „8,7/10”, „93%” albo „4,2/5”. */
export function nativeRating({ source, value, scale }: SourceRating, language: string) {
  if (percents.includes(source)) return (value / scale).toLocaleString(language, { style: 'percent', maximumFractionDigits: 0 })
  return `${value.toLocaleString(language, { minimumFractionDigits: scale === 10 ? 1 : 0, maximumFractionDigits: scale === 100 ? 0 : 1 })}/${scale}`
}

export const sourceName = (t: TFunction, source: string) => t(`ratingSources.${source}`, { defaultValue: source })

/** Nazwa usługi w zdaniach i na przyciskach. */
export const serviceName = (service: string) => (service === 'mdblist' ? 'MDBList' : service === 'imdb' ? 'IMDb' : service.toUpperCase())
