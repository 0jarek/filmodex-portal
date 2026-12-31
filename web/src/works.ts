import type { TFunction } from 'i18next'
import type { Part } from './components/CollectionPart'

export type WorkKind = 'book' | 'play' | 'comic' | 'film' | 'series'
export const workKinds: WorkKind[] = ['book', 'play', 'comic', 'film', 'series']

/** Kolekcja „na podstawie tego samego”. */
export interface WorkInfo {
  workId: number
  title: string
  author: string | null
  kind: WorkKind
  total: number
  owned: number
}

export interface WorkPage extends WorkInfo {
  year: number | null
  /** Tytuł, z którego strony pytamy, sam jest pierwowzorem. */
  isOriginal: boolean
  parts: Part[]
}

/** Na stronie tytułu: „Na podstawie: …” albo „Inne wersje: …”, gdy pierwowzorem jest film lub serial. */
export const otherLine = (t: TFunction, work: Pick<WorkInfo, 'title' | 'author' | 'kind'>) =>
  work.kind === 'film' || work.kind === 'series' ? t('works.otherVersions', { title: work.title }) : workLine(t, work)

/** „Na podstawie: Opowieść wigilijna, Charles Dickens” albo „Wersje filmu: Funny Games”. */
export const workLine = (t: TFunction, { title, author, kind }: Pick<WorkInfo, 'title' | 'author' | 'kind'>) =>
  kind === 'film' || kind === 'series' ? t(`works.versions.${kind}`, { title }) : t('works.basedOn', { name: author ? `${title}, ${author}` : title })

interface State {
  name: string | null
  titles: string[]
  set: Record<string, string | number | boolean | null>
}

/** Zmiana kolekcji w historii. Klucze to „numer.pole” albo „numer.item.numer tytułu”. */
export function describeWork(t: TFunction, before: State, after: State) {
  const changes = Object.entries(after.set).map(([key, value]) => ({ field: key.split('.')[1], old: before.set[key], value }))
  const has = (field: string) => changes.filter((change) => change.field === field)
  const parts: string[] = []
  const items = has('item')
  if (items.length > 0) {
    // Ukrycie w jednej i dodanie w drugiej naraz to wydzielenie.
    const added = items.filter(({ old, value }) => value === true || (value === null && old === false)).length
    parts.push(t(added === items.length ? 'works.history.added' : added === 0 ? 'works.history.removed' : 'works.history.moved', { titles: after.titles.join(', ') }))
  }
  if (has('joinedTo').length > 0) parts.push(t(has('joinedTo').some(({ value }) => value !== null) ? 'works.history.joined' : 'works.history.unjoined'))
  for (const { value } of has('hidden')) parts.push(t(value ? 'works.history.hidden' : 'works.history.shown'))
  for (const field of ['titlePl', 'titleEn', 'author', 'kind'])
    for (const { old, value } of has(field)) {
      const text = (state: unknown) => (state === null ? t('works.history.fromSource') : field === 'kind' ? t(`works.kinds.${state}`) : String(state))
      parts.push(`${t(`works.fields.${field}`)}: ${text(old)} → ${text(value)}`)
    }
  return `${t('works.history.of', { name: after.name ?? '?' })}: ${parts.join('; ')}`
}
