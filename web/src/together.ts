import { useSyncExternalStore } from 'react'
import type { TFunction } from 'i18next'
import type { Kind } from './components/Filters'
import type { MovieTile } from './components/MovieCard'
import { featureName, type Feature } from './suggestions'

export interface PersonName {
  personId: string
  name: string
}

export interface Friend extends PersonName {
  /** Czy pozwalam tej osobie uwzględniać moją historię i czy ona pozwala mnie. */
  iShare: boolean
  shares: boolean
}

/** Odpowiedź /api/together. */
export interface TogetherData {
  people: { name: string; findable: boolean; codes: number; friends: Friend[]; received: PersonName[]; sent: PersonName[]; blocked: PersonName[] }
  groups: { groupId: string; name: string; isOwner: boolean; people: number; voting: boolean }[]
  invitations: { groupId: string; name: string; people: number; from: string | null; fromId: string | null }[]
}

export interface Member extends PersonName {
  isOwner: boolean
  isMe: boolean
  shares: boolean
}

export interface GroupData {
  groupId: string
  name: string
  isOwner: boolean
  members: Member[]
  /** Tylko dla właściciela. */
  invited: PersonName[]
  /** some: po mojej zgodzie ktoś dołączył i ona go nie obejmuje. */
  sharing: 'none' | 'some' | 'all'
  voteId: string | null
}

export interface Pick {
  movie: MovieTile
  features: Feature[]
  wellRated: boolean
  runtime: number | null
}

export interface Found {
  state: 'ready' | 'no_server'
  /** Osoby, o których nie wiemy, co widziały. */
  unknown: string[]
  titles: Pick[]
}

export const choices = ['yes', 'maybe', 'no'] as const
export type VoteChoice = (typeof choices)[number]

export interface VoteData {
  voteId: string
  startedBy: string | null
  startedById: string | null
  endsAt: string
  endedAt: string | null
  canEnd: boolean
  people: number
  done: number
  /** Null: ta osoba nie głosuje, tylko się przygląda. */
  isDone: boolean | null
  winner: string | null
  titles: { movie: MovieTile; choice: VoteChoice | null; result: Record<VoteChoice, number> | null }[]
}

export const maxVoteTitles = 20
export const groupPath = (groupId: string) => `/together/group#${groupId}`

/** Konto bez nazwy też trzeba jakoś podpisać. */
export const nameOf = (t: TFunction, name: string | null) => name || t('together.noName')

/** Powód dla całej grupy, np. „Pasuje Wam: komedia, 90 minut”. Nigdy nie mówi o jednej osobie. */
export function pickText(t: TFunction, language: string, { features, wellRated, runtime }: Pick) {
  const names = [...features.map((feature) => featureName(t, language, feature)), runtime && t('movie.minutes', { count: runtime })].filter(Boolean).join(', ')
  if (features.length > 0) return t('together.suits', { names })
  return [t(wellRated ? 'together.wellRated' : 'together.available'), names].filter(Boolean).join(', ')
}

export interface ChoiceFilters {
  people: string[] | null
  kind: Kind
  genres: string[]
  qualities: string[]
  from: string
  to: string
  runtime: string
}

export const noFilters: ChoiceFilters = { people: null, kind: 'movie', genres: [], qualities: [], from: '', to: '', runtime: '' }

interface Memory {
  /** Tytuły zbierane do głosowania. Naraz tylko dla jednej grupy. */
  draft: { groupId: string; groupName: string; titles: { mediaId: string; title: string }[] } | null
  /** Wybór w każdej grupie, żeby powrót ze strony tytułu niczego nie zgubił. */
  filters: Record<string, ChoiceFilters>
}

// Tylko w pamięci karty: znika po odświeżeniu i po wylogowaniu, więc nic nie zostaje w przeglądarce.
let memory: Memory = { draft: null, filters: {} }
const listeners = new Set<() => void>()
const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => void listeners.delete(listener)
}

export function remember(next: Partial<Memory>) {
  memory = { ...memory, ...next }
  listeners.forEach((listener) => listener())
}

export const useMemory = () => useSyncExternalStore(subscribe, () => memory)

/** Zaczyna zbieranie dla tej grupy. Tytuły zebrane dla innej przepadają. */
export const openDraft = (groupId: string, groupName: string) => memory.draft?.groupId === groupId || remember({ draft: { groupId, groupName, titles: [] } })

/** Dodaje tytuł do zbieranych albo go usuwa. */
export function toggleDraft(movie: { mediaId: string; title: string }) {
  const { draft } = memory
  if (!draft) return
  const rest = draft.titles.filter(({ mediaId }) => mediaId !== movie.mediaId)
  if (rest.length === draft.titles.length && rest.length >= maxVoteTitles) return
  remember({ draft: { ...draft, titles: rest.length < draft.titles.length ? rest : [...rest, { mediaId: movie.mediaId, title: movie.title }] } })
}
