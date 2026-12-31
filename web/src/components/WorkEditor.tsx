import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useNavigate } from 'react-router'
import { api } from '../api'
import { useAction, useLoad } from '../useAction'
import { workKinds, type WorkKind } from '../works'
import { Actions } from './Actions'
import { Badge } from './Badge'
import { Button } from './Button'
import { Card } from './Card'
import { Checkbox, Field } from './Field'
import { Form } from './Form'
import { ListItem } from './ListItem'
import type { MovieTile } from './MovieCard'
import { Select } from './Select'

interface Details {
  work: {
    titlePl: string | null
    titleEn: string | null
    author: string | null
    kind: WorkKind | null
    hidden: boolean
    source: { titlePl: string | null; titleEn: string | null; author: string | null; kind: WorkKind | null; link: string } | null
  }
  titles: { itemId: number; title: string | null; year: number | null; mediaId: string | null; broken: boolean; shown: boolean; original: boolean; manual: boolean }[]
  joined: { workId: number; title: string | null; author: string | null }[]
}

const path = '/api/admin/works'
const read = (form: FormData) => Object.fromEntries(['titlePl', 'titleEn', 'author', 'kind'].map((name) => [name, String(form.get(name) ?? '') || null]))

/** Własny tytuł, autor i rodzaj. Puste pole oznacza to, co podaje Wikidata. */
function Described({ work }: { work?: Details['work'] }) {
  const { t } = useTranslation()
  return (
    <>
      {(['titlePl', 'titleEn', 'author'] as const).map((name) => (
        <Field key={name} label={t(`works.fields.${name}`)} name={name} maxLength={300} autoComplete="off" defaultValue={work?.[name] ?? ''} placeholder={work?.source?.[name] ?? ''} required={!work && name === 'titlePl'} />
      ))}
      <Select
        label={t('works.fields.kind')}
        name="kind"
        defaultValue={work?.kind ?? (work ? '' : 'book')}
        options={[...(work ? [{ value: '', label: work.source?.kind ? `${t('works.history.fromSource')}: ${t(`works.kinds.${work.source.kind}`)}` : t('works.kinds.book') }] : []), ...workKinds.map((value) => ({ value, label: t(`works.kinds.${value}`) }))]}
      />
    </>
  )
}

/** Pole z przyciskiem „Szukaj” i listą wyników z jednym działaniem przy każdym. */
function Finder<T>({ label, search, itemOf, action, onPick }: { label: string; search: (text: string) => Promise<T[]>; itemOf: (item: T) => { key: string; name: string }; action: string; onPick: (item: T) => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const [found, setFound] = useState<T[]>()
  return (
    <>
      <Form submit={t('works.edit.find')} action={async (form) => setFound(await search(String(form.get('q'))))}>
        <Field label={label} name="q" maxLength={100} autoComplete="off" required />
      </Form>
      {alert}
      <div role="status">{found?.length === 0 && t('works.edit.nothing')}</div>
      {found?.map((item) => {
        const { key, name } = itemOf(item)
        return (
          <ListItem key={key} name={name} state={null}>
            <Button
              kind="secondary"
              disabled={busy}
              aria-label={`${action}: ${name}`}
              onClick={() =>
                void run(async () => {
                  await onPick(item)
                  setFound(undefined)
                })
              }
            >
              {action}
            </Button>
          </ListItem>
        )
      })}
    </>
  )
}

/** Poprawki moderatora. Każda jest w historii zmian i da się ją tam cofnąć. */
export function WorkEditor({ workId, onChanged }: { workId: number; onChanged: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { data, reload } = useLoad<Details>(`${path}/${workId}`)
  const { busy, run, alert } = useAction()
  const navigate = useNavigate()
  if (!data) return null
  const { work, titles, joined } = data
  const change = async (rest: string, body: object, method: 'POST' | 'PUT' = 'POST') => {
    await api(method, `${path}/${workId}${rest}`, body)
    await reload()
    await onChanged()
  }
  const own = { titlePl: work.titlePl, titleEn: work.titleEn, author: work.author, kind: work.kind }
  const nameOf = ({ title, year }: { title: string | null; year: number | null }) => `${title ?? t('collections.untitled')}${year ? ` (${year})` : ''}`
  return (
    <Card>
      <details>
        <summary>{t('works.edit.title')}</summary>
        <p>
          {t('works.edit.hint')} <Link to="/history">{t('history.title')}</Link>
        </p>
        {alert}
        {work.hidden && <p>{t('works.edit.isHidden')}</p>}
        <Form key={JSON.stringify(own)} submit={t('works.edit.save')} action={(form) => change('', { ...read(form), hidden: work.hidden }, 'PUT')}>
          <Described work={work} />
        </Form>
        <Actions>
          <Button kind="secondary" disabled={busy} onClick={() => void run(() => change('', { ...own, hidden: !work.hidden }, 'PUT'))}>
            {t(work.hidden ? 'works.edit.show' : 'works.edit.hide')}
          </Button>
          {work.source && (
            <a href={work.source.link} target="_blank" rel="noopener noreferrer">
              {t('works.edit.source')}
            </a>
          )}
        </Actions>

        <h3>{t('works.edit.titles')}</h3>
        {titles.map((title) => (
          <ListItem
            key={title.itemId}
            name={nameOf(title)}
            state={
              <>
                {!title.shown && <Badge>{t('works.edit.notHere')}</Badge>}
                {title.broken && <Badge tone="danger">{t('works.edit.broken')}</Badge>}
                {title.manual && title.shown && <Badge>{t('works.edit.manual')}</Badge>}
              </>
            }
          >
            <Button
              kind="secondary"
              disabled={busy}
              aria-label={`${t(title.shown ? 'works.edit.remove' : 'works.edit.back')}: ${nameOf(title)}`}
              onClick={() => void run(() => change('/titles', { mediaId: title.mediaId, itemId: title.itemId, shown: !title.shown }))}
            >
              {t(title.shown ? 'works.edit.remove' : 'works.edit.back')}
            </Button>
          </ListItem>
        ))}
        <Finder
          label={t('works.edit.addTitle')}
          action={t('works.edit.add')}
          search={async (q) => (await api<{ movies: MovieTile[] }>('GET', `/api/movies?${new URLSearchParams({ lang: i18n.language, type: 'all', q })}`)).movies.slice(0, 10)}
          itemOf={(movie) => ({ key: movie.mediaId, name: nameOf(movie) })}
          onPick={(movie) => change('/titles', { mediaId: movie.mediaId, shown: true })}
        />

        <h3>{t('works.edit.join')}</h3>
        <p>{t('works.edit.joinHint')}</p>
        {joined.map((other) => (
          <ListItem key={other.workId} name={[other.title, other.author].filter(Boolean).join(', ')} state={null}>
            <Button kind="secondary" disabled={busy} aria-label={`${t('works.edit.unjoin')}: ${other.title}`} onClick={() => void run(() => change('/unjoin', { workId: other.workId }))}>
              {t('works.edit.unjoin')}
            </Button>
          </ListItem>
        ))}
        <Finder
          label={t('works.edit.findWork')}
          action={t('works.edit.joinThis')}
          search={async (q) => (await api<{ works: { workId: number; title: string; author: string | null; titles: number }[] }>('GET', `${path}?${new URLSearchParams({ q })}`)).works.filter((other) => other.workId !== workId)}
          itemOf={(other) => ({ key: String(other.workId), name: `${[other.title, other.author].filter(Boolean).join(', ')} (${other.titles})` })}
          onPick={(other) => change('/join', { workId: other.workId })}
        />

        <h3>{t('works.edit.split')}</h3>
        <Form
          submit={t('works.edit.splitSave')}
          action={async (form) => {
            const made = await api<{ workId: number }>('POST', path, { ...read(form), from: workId, items: form.getAll('item').map(Number) })
            await navigate(`/works/${made.workId}`)
          }}
        >
          <p>{t('works.edit.splitHint')}</p>
          {titles.filter((title) => title.shown).map((title) => (
            <Checkbox key={title.itemId} name="item" value={title.itemId} label={nameOf(title)} />
          ))}
          <Described />
        </Form>
      </details>
    </Card>
  )
}

/** Kolekcja, której nie ma w Wikidacie. Tytuły dodaje się potem na jej stronie. */
export function NewWork() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  return (
    <details>
      <summary>{t('works.edit.new')}</summary>
      <p>{t('works.edit.newHint')}</p>
      <Form
        submit={t('works.edit.newSave')}
        action={async (form) => {
          const made = await api<{ workId: number }>('POST', path, read(form))
          await navigate(`/works/${made.workId}`)
        }}
      >
        <Described />
      </Form>
    </details>
  )
}
