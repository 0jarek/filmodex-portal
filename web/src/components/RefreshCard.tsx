import { useEffect, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { formatAgo, formatDate } from '../format'
import { useAction, useLoad } from '../useAction'
import { Badge } from './Badge'
import { Button } from './Button'
import { Card } from './Card'
import styles from './RefreshCard.module.css'
import { RefreshSources, useJellyfinGives, type SourceRow } from './RefreshSources'

type TmdbState = 'ready' | 'delayed' | 'disabled' | 'rejected'

interface Source {
  hasId: boolean
  waiting: boolean
  checkedAt: string | null
  failed: boolean
  /** Dane nowsze niż doba. Portal nie pobiera ich ponownie. */
  isNew: boolean
}

interface Server {
  name: string
  files: number
  pluginVersion: string | null
  lastSeenAt: string | null
  finishedAt: string | null
  /** Pliki z ostatniej prośby: odświeżone, nieprzysłane na czas i usunięte z serwera. */
  came: number
  missed: number
  gone: number
  state: 'inactive' | 'idle' | 'silent' | 'waiting' | 'asked' | 'noReply' | 'done' | 'partly' | 'removed' | 'expired'
}

interface State {
  /** Null, gdy ta osoba nie może użyć TMDB. */
  tmdbState: TmdbState | null
  tmdb: Source | null
  tvdbState: TmdbState | null
  /** Null także przy filmie. */
  tvdb: Source | null
  /** Tytuł spoza serwerów ma opis i plakat z TMDB. */
  fromTmdb: boolean
  /** Zakres importu z Jellyfina. */
  fields: string[]
  servers: Server[]
}

const refreshEvery = 5000
const firstPlugin = [0, 1, 2]
const open = ['silent', 'waiting', 'asked', 'noReply']

/** Czy plugin jest starszy niż pierwszy, który zna odświeżanie. Tylko do podpowiedzi. */
function isOld(version: string | null) {
  const numbers = (version ?? '').split(/[-+]/)[0].split('.').map(Number)
  if (numbers.length < 3 || numbers.some(Number.isNaN)) return false
  const difference = firstPlugin.map((number, index) => numbers[index] - number).find((value) => value !== 0)
  return difference !== undefined && difference < 0
}

/** Odświeżanie jednego tytułu: przycisk, skąd przyjdą dane i co już przyszło. */
export function RefreshCard({ mediaId, type, onDone }: { mediaId: string; type: 'movie' | 'series'; onDone: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<State>(`/api/admin/refresh/${mediaId}`)
  const waiting = data ? (data.tmdb?.waiting ? 1 : 0) + (data.tvdb?.waiting ? 1 : 0) + data.servers.filter(({ state }) => open.includes(state)).length : 0
  const before = useRef(0)
  useEffect(() => {
    // Któreś źródło skończyło, więc strona tytułu może mieć nowe dane.
    if (waiting < before.current) void onDone().catch(() => undefined)
    before.current = waiting
    if (waiting === 0) return
    const timer = setInterval(() => void (document.hidden || reload().catch(() => undefined)), refreshEvery)
    return () => clearInterval(timer)
  }, [waiting])
  const jellyfin = useJellyfinGives()
  if (!data) return loadAlert || null

  const { tmdb, tmdbState, tvdb, tvdbState, servers } = data
  const date = (value: string) => formatDate(value, i18n.language)
  // „dzisiaj, 08:12”, a dawniejsze zwykłą datą.
  const when = (value: string) => (Date.now() - Date.parse(value) < 86_400_000 ? `${formatAgo(value, i18n.language)}, ${new Date(value).toLocaleTimeString(i18n.language, { timeStyle: 'short' })}` : date(value))
  const fromTmdb = tmdb?.hasId && (tmdbState === 'ready' || tmdbState === 'delayed')
  const fromTvdb = tvdb?.hasId && (tvdbState === 'ready' || tvdbState === 'delayed')
  const fromServers = servers.some(({ files, state }) => files > 0 && state !== 'inactive')
  // Administrator serwera widzi tę część tylko przy tytułach ze swoich serwerów.
  if (tmdbState === null && servers.length === 0) return null

  const isOff = (state: TmdbState) => state === 'disabled' || state === 'rejected'
  /** Wiersz TMDB albo TheTVDB. Źródło, z którego nic nie przyjdzie, zostaje z krótkim powodem. */
  const sourceRow = (name: string, source: Source | null, state: TmdbState, gives: string, noId: string): SourceRow => {
    if (isOff(state) || !source?.hasId) return { name, gives: isOff(state) ? t(`refresh.tmdb.${state}`) : noId }
    const says = source.waiting ? t(state === 'delayed' ? 'refresh.tmdb.delayed' : 'refresh.tmdb.waiting')
      : source.failed ? t('refresh.tmdb.failed')
      : source.checkedAt ? t(source.isNew ? 'refresh.tmdb.isNew' : 'refresh.tmdb.done', { date: when(source.checkedAt) })
      : t('refresh.tmdb.never')
    return { name, gives, state: t('refresh.state', { state: says }) }
  }
  const serverText = ({ state, lastSeenAt, finishedAt, pluginVersion, came, missed, gone }: Server) =>
    [
      t(`refresh.servers.${state}`, { date: finishedAt ? date(finishedAt) : lastSeenAt ? date(lastSeenAt) : t('refresh.never'), came, all: came + missed + gone }),
      state === 'partly' && missed > 0 && t('refresh.missed', { count: missed }),
      (state === 'partly' || state === 'expired') && gone > 0 && t('refresh.gone', { count: gone }),
      isOld(pluginVersion) && state !== 'inactive' && t('refresh.oldPlugin', { version: pluginVersion }),
    ].filter(Boolean).join(' ')

  const rows: SourceRow[] = [
    ...(tmdbState ? [sourceRow('TMDB', tmdb, tmdbState, t(data.fromTmdb ? 'refresh.gives.tmdbAll' : 'refresh.gives.tmdb'), t('refresh.tmdb.noId', { context: type }))] : []),
    ...(tvdbState ? [type === 'movie' ? { name: 'TheTVDB', gives: t('refresh.tmdb.onlySeries') } : sourceRow('TheTVDB', tvdb, tvdbState, t('refresh.gives.tvdb'), t('refresh.tmdb.noId_tvdb'))] : []),
    ...servers.map((server) => ({
      name: `Jellyfin (${server.name})`,
      server: server.name,
      gives: server.files > 0 && server.state !== 'inactive' ? jellyfin(data.fields) : serverText(server),
      state: server.files > 0 && server.state !== 'inactive' && t('refresh.state', { state: serverText(server) }),
    })),
    ...(servers.length === 0 ? [{ name: 'Jellyfin', gives: t('refresh.noServer') }] : []),
  ]
  return (
    <Card>
      <details className={styles.details}>
        <summary>
          <h3>{t('refresh.title')}</h3> {waiting > 0 && <Badge tone="current">{t('refresh.running')}</Badge>}
        </summary>
        <RefreshSources rows={rows} />
        <Button
          kind="secondary"
          disabled={busy || !((fromTmdb && !tmdb.isNew) || (fromTvdb && !tvdb.isNew) || fromServers)}
          onClick={() =>
            void run(async () => {
              await api('POST', '/api/admin/refresh', { mediaIds: [mediaId] })
              await reload()
            })
          }
        >
          {t('refresh.button')}
        </Button>
        {alert}
      </details>
    </Card>
  )
}
