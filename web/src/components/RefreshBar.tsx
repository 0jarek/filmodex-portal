import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { formatDuration } from '../format'
import { useAction, useLoad } from '../useAction'
import { Actions } from './Actions'
import { Badge } from './Badge'
import { Button } from './Button'
import { Checkbox } from './Field'
import type { MovieList } from './MovieGrid'
import { ServerIcons } from './ServerIcon'
import styles from './RefreshBar.module.css'
import { RefreshSources, useJellyfinGives, type SourceRow } from './RefreshSources'

interface Choice {
  picked: string[]
  /** Które filmy czekają już na odświeżenie. */
  waiting: string[]
  toggle: (mediaId: string) => void
}

const Selection = createContext<Choice | undefined>(undefined)

/** Tyle filmów można zaznaczyć naraz. Więcej obejmują filtry. */
const maxPicked = 500

/** Pole wyboru przy filmie. Pokazuje się tylko podczas odświeżania. */
export function SelectMovie({ mediaId, title }: { mediaId: string; title: string }) {
  const { t } = useTranslation()
  const choice = useContext(Selection)
  if (!choice) return null
  const checked = choice.picked.includes(mediaId)
  return (
    <>
      <Checkbox label={t('refresh.pick')} aria-label={t('refresh.pickTitle', { title })} checked={checked} disabled={!checked && choice.picked.length >= maxPicked} onChange={() => choice.toggle(mediaId)} />
      {choice.waiting.includes(mediaId) && <Badge>{t('refresh.waiting')}</Badge>}
    </>
  )
}

interface Queue {
  tmdb: string | null
  tvdb: string | null
  /** Zakres importu z Jellyfina. */
  fields: string[]
  tmdbTitles: number
  tmdbSeconds: number
  tvdbTitles: number
  tvdbSeconds: number
  servers: { name: string; files: number }[]
  waiting: string[]
}

interface Result {
  titles: number
  tmdb: string | null
  tmdbTitles: number
  servers: { name: string; files: number }[]
  nowhere: number
  /** Tytuły, o które portal nie zapytał TMDB albo TheTVDB, bo ich dane są nowe. */
  fresh: number
}

/** Zaznaczanie filmów na liście i ich odświeżanie. Zwraca opakowanie listy oraz pasek do pokazania nad nią. */
export function useRefresh(enabled: boolean, query: string, list?: MovieList) {
  const [picked, setPicked] = useState<string[]>()
  const [waiting, setWaiting] = useState<string[]>([])
  const toggle = (mediaId: string) => setPicked((now = []) => (now.includes(mediaId) ? now.filter((id) => id !== mediaId) : [...now, mediaId]))
  const { t } = useTranslation()
  return {
    wrap: (children: ReactNode) => <Selection.Provider value={picked && { picked, waiting, toggle }}>{children}</Selection.Provider>,
    bar: !enabled ? null : picked ? (
      <RefreshBar picked={picked} query={query} list={list} onWaiting={setWaiting} onPicked={setPicked} />
    ) : (
      <div>
        <Button type="button" kind="secondary" onClick={() => setPicked([])}>
          {t('refresh.open')}
        </Button>
      </div>
    ),
  }
}

function RefreshBar(props: { picked: string[]; query: string; list?: MovieList; onWaiting: (ids: string[]) => void; onPicked: (ids?: string[]) => void }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [result, setResult] = useState<Result>()
  const ids = props.list?.movies.map(({ mediaId }) => mediaId) ?? []
  const { data: queue, reload } = useLoad<Queue>(`/api/admin/refresh?${new URLSearchParams(ids.map((id) => ['mediaIds', id]))}`)
  const queued = !!queue && (queue.tmdbTitles > 0 || queue.tvdbTitles > 0 || queue.servers.length > 0)
  useEffect(() => queue && props.onWaiting(queue.waiting), [queue])
  useEffect(() => {
    if (!queued) return
    const timer = setInterval(() => void (document.hidden || reload().catch(() => undefined)), 10_000)
    return () => clearInterval(timer)
  }, [queued, ids.join()])

  const send = (path: string, body: object) =>
    run(async () => {
      setResult(await api<Result>('POST', path, body))
      props.onPicked([])
      await reload()
    })
  const total = props.list?.total ?? 0
  const jellyfin = useJellyfinGives()
  const source = (name: string, state: string | null | undefined, gives: string): SourceRow[] =>
    state ? [{ name, gives: state === 'disabled' || state === 'rejected' ? t(`refresh.tmdb.${state}`) : gives }] : []
  const rows = [
    ...source('TMDB', queue?.tmdb, t('refresh.gives.tmdb')),
    ...source('TheTVDB', queue?.tvdb, `${t('refresh.gives.tvdb')} ${t('refresh.gives.onlySeries')}`),
    { name: 'Jellyfin', gives: jellyfin(queue?.fields ?? []) },
  ]
  const servers = (items: Queue['servers']) => items.map(({ name, files }) => t('refresh.server', { name, count: files })).join(', ')
  return (
    <section className={styles.bar} aria-label={t('refresh.title')}>
      <h3>{t('refresh.title')}</h3>
      <p>{t('refresh.listHint')}</p>
      {queue && <RefreshSources rows={rows} />}
      <Actions>
        <Button type="button" disabled={busy || props.picked.length === 0} onClick={() => void send('/api/admin/refresh', { mediaIds: props.picked })}>
          {t('refresh.picked', { count: props.picked.length })}
        </Button>
        <Button
          type="button"
          kind="secondary"
          disabled={busy || total === 0}
          onClick={() => window.confirm(t('refresh.confirmAll', { count: total })) && void send(`/api/admin/refresh/matching?${props.query}`, {})}
        >
          {t('refresh.all', { count: total })}
        </Button>
        <Button type="button" kind="link" onClick={() => props.onPicked(undefined)}>
          {t('refresh.close')}
        </Button>
      </Actions>
      {alert}
      <div role="status">
        {result && (
          <p>
            {t('refresh.accepted', { count: result.titles })} {result.fresh > 0 && t('refresh.acceptedFresh', { count: result.fresh })} {result.nowhere > 0 && t('refresh.acceptedNowhere', { count: result.nowhere })}
          </p>
        )}
        {queue && <p>{queued ? t('refresh.queue') : t('refresh.queueEmpty')}</p>}
        {queued && (
          <ul>
            {queue.tmdbTitles > 0 && (
              <li>
                {t('refresh.queueTmdb', { count: queue.tmdbTitles, time: formatDuration(queue.tmdbSeconds, i18n.language) })} {queue.tmdb === 'delayed' && t('refresh.tmdbOnly.delayed')}
              </li>
            )}
            {queue.tvdbTitles > 0 && <li>{t('refresh.queueTvdb', { count: queue.tvdbTitles, time: formatDuration(queue.tvdbSeconds, i18n.language) })}</li>}
            {queue.servers.length > 0 && <li><ServerIcons servers={queue.servers.map((server) => server.name)} />{t('refresh.queueServers', { servers: servers(queue.servers) })}</li>}
          </ul>
        )}
      </div>
    </section>
  )
}
