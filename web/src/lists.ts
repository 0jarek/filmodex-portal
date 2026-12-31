import type { MovieTile } from './components/MovieCard'

export const visibilities = ['me', 'friends', 'everyone'] as const
export type Visibility = (typeof visibilities)[number]

/** Lista z API. Bez nazwy: tekst ukrył moderator, a ja nie jestem autorem. */
export interface ListHead {
  listId: string
  name: string | null
  description: string | null
  visibility: Visibility
  isMine: boolean
  author: { personId: string; name: string }
  saved: boolean
  changedAt: string
  /** Decyzja moderatora z powodem. Widzi ją tylko autor i moderator. */
  hidden: { what: 'list' | 'text'; reason: string; at: string } | null
  titles: number
  saves: number
  covers: string[]
}

export interface ListLimits {
  lists: number
  titles: number
  name: number
  description: number
  note: number
}

export interface ListMenu {
  own: ListHead[]
  saved: ListHead[]
  limits: ListLimits
}

export interface ListRow {
  place: number
  note: string | null
  movie: MovieTile
}

export interface ListData {
  list: ListHead
  total: number
  page: number
  pageSize: number
  titles: ListRow[]
}

/** Te same limity sprawdza API. */
export const limits: ListLimits = { lists: 100, titles: 1000, name: 80, description: 1000, note: 300 }

/** Numer po # nie trafia do logów serwera WWW. */
export const listPath = (listId: string) => `/list#${listId}`

export const reasons = ['offensive', 'personal', 'spam', 'other'] as const
