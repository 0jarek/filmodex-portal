import type { ReactNode } from 'react'
import type { IconName } from './components/Icon'
import type { BestCopy, MovieTile } from './components/MovieCard'
import type { CalendarEntry } from './calendar'
import type { MovieDetails } from './components/MovieLine'
import type { Suggestion, SuggestionState } from './suggestions'

/** Odpowiedź /api/home. Kolejność części ustala API. */
export interface HomeData {
  hasTitles: boolean
  hasServer: boolean
  featured: MovieDetails | null
  featuredBest?: BestCopy | null
  /** Brak w starszym API. */
  suggestions?: { state: SuggestionState; items: Suggestion[]; best?: MovieTile[] }
  sections: { id: string; items: { movie: MovieTile; addedAt: string | null; episodes: NewEpisodes | null; premiere?: CalendarEntry | null }[] }[]
}

export interface NewEpisodes {
  count: number
  all: boolean
  season: number | null
  number: number | null
}

/** Części strony głównej. Nową trzeba dopisać tutaj, w API (HomeSections.cs) i w tekstach home.sections. */
export const homeSections: Record<string, { icon: IconName; more?: string }> = {
  newMovies: { icon: 'movie', more: '/movies?sort=added&available=true' },
  newSeries: { icon: 'series', more: '/series?sort=added&available=true' },
  thisWeek: { icon: 'announcement', more: '/calendar' },
  comingSoon: { icon: 'announcement', more: '/calendar' },
  suggestions: { icon: 'suggestion', more: '/suggestions' },
  best: { icon: 'ranking', more: '/ranking' },
  watchlist: { icon: 'bookmark', more: '/watchlist?available=true' },
  elsewhere: { icon: 'elsewhere' },
  announcements: { icon: 'announcement', more: '/search?announcements=true' },
}

export interface HomeItem {
  movie: MovieTile
  /** Kiedy dodano, np. „wczoraj”. */
  when: string | null
  /** Co jest nowe w serialu, np. „Sezon 2, odcinek 1”. */
  what: string | null
}

export interface HomeSection {
  id: string
  icon: IconName
  title: string
  /** Krótkie wyjaśnienie pod tytułem. */
  hint: string | null
  items: HomeItem[]
  more: string | null
}

/** Dane i gotowe części strony głównej. Skórka tylko je układa. */
export interface HomeView {
  featured: MovieDetails | null
  featuredBest: BestCopy | null
  /** Kiedy dodano wyróżniony tytuł. Null, gdy nie jest nowy. */
  featuredWhen: string | null
  sections: HomeSection[]
  /** Pusty portal, brak serwera albo błąd. */
  notice: ReactNode
  /** Podpis wymagany przy danych o VOD. */
  source: ReactNode
  onChanged: () => Promise<void>
}

/** Części bez wyróżnionego tytułu w nowościach, dla skórek, które pokazują go na dużej karcie nad nimi. */
export const withoutFeatured = ({ featured, sections }: Pick<HomeView, 'featured' | 'sections'>) =>
  sections
    .map((section) => (section.id === 'newMovies' || section.id === 'newSeries' ? { ...section, items: section.items.filter(({ movie }) => movie.mediaId !== featured?.mediaId) } : section))
    .filter(({ items }) => items.length > 0)
