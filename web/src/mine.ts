import type { Asking } from './components/AskTitle'

/** Ile z tytułu ktoś obejrzał. Przy filmie bez liczb odcinków. */
export interface TitleHistory {
  watched: boolean
  inProgress: boolean
  /** Obejrzane odcinki. */
  episodes: number
  /** Ile odcinków trzeba obejrzeć. Null przy filmie i gdy portal nie może tego podać. */
  total: number | null
  /** Liczba pochodzi z listy TVDB, a nie z plików na serwerach. */
  listed: boolean
  percent: number | null
  playedAt: string | null
  lastAt: string | null
}

/** Film albo jeden odcinek. */
export interface PartHistory {
  part: string
  watched: boolean
  playedAt: string | null
  /** Serwery, na których jest teraz obejrzany. */
  servers: string[]
  percent: number | null
}

export interface ServerHeart {
  instanceId: string
  favorite: boolean
  request: 'waiting' | 'unavailable' | 'not_available' | 'failed' | 'expired' | null
  wanted: boolean | null
}

/** Odpowiedź /api/movies/{id}/mine: wszystko, co przy tytule zależy od oglądającej go osoby. */
export interface Mine extends Asking {
  history: TitleHistory | null
  parts: PartHistory[]
  linkedServers: string[]
  hearts: ServerHeart[]
  rating: number | null
  community: Community | null
  people: { count: number; names: string[]; ids: string[] }
}

export interface Community {
  value: number
  votes: number
}

/** Odpowiedź /api/account/links. */
export interface LinkedServer {
  instanceId: string
  /** Null, gdy ta osoba nie ma już tego serwera. */
  name: string | null
  link: { linkId: string; linkedAt: string; byServer: boolean; notice: boolean } | null
  past: { linkId: string; linkedAt: string }[]
}
