import { useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import type { InstanceStatus } from '../api'
import { Badge } from '../components/Badge'
import { BarTable, type Bar } from '../components/BarTable'
import { Facts } from '../components/Facts'
import { Heading } from '../components/Heading'
import { ServerName } from '../components/ServerIcon'
import { Tabs } from '../components/Tabs'
import { Charts, Tile, Tiles } from '../components/Tiles'
import { formatAgo, formatBytes, formatDate, formatDuration } from '../format'
import { serviceName, sourceName } from '../ratings'
import { useLoad } from '../useAction'
import current from '../version.json'

interface Server {
  instanceId: string
  name: string
  status: InstanceStatus
  isSilent: boolean
  lastSyncAt: string | null
  pluginVersion: string | null
  jellyfinVersion: string | null
  movies: number
  series: number
  episodes: number
  files: number
  bytes: number
  filesWithoutSize: number
  repeated: number
  quality: { name: string; files: number }[]
  polishAudio: number
  unknownAudio: number
}
interface Queue {
  state: 'ready' | 'delayed' | 'disabled' | 'rejected'
  waiting: number
  /** Tytuły z zatrzymanego skanu. Czekają na człowieka, a nie na czas. */
  held: number
  seconds: number | null
}
interface Period {
  start: string
  movies: number
  series: number
  portal: number
}
interface Numbers {
  everything: boolean
  catalog: { movies: number; series: number; episodes: number; repeated: number; moderation: number }
  added: { quarantine: number; reasons: { reason: string; movies: number; series: number }[] } | null
  servers: Server[]
  data: { titles: number; fields: { field: string; total: number; have: number; sources: { source: string; titles: number }[] }[] }
  ages: { service: 'tmdb' | 'tvdb'; fresh: number; current: number; old: number; none: number; noId: number }[]
  queues: Record<'tmdb' | 'tvdb', Queue>
  growth: { weeks: Period[]; months: Period[] }
}
interface People {
  accounts: number
  active7: number
  active30: number
  never: number
  blocked: number
  days: { day: string; count: number; people: number }[]
  methods: { method: string; count: number }[]
  people: { userId: string; displayName: string; blocked: boolean; isTestAccount: boolean; createdAt: string; lastSeenAt: string | null; signedInAt: string | null; method: string | null }[]
  mails: { sent: number; failed: number; waiting: number }
}
interface PortalSize {
  databaseBytes: number
  pictures: { count: number; bytes: number }
  backup: { createdAt: string; bytes: number | null } | null
}

/** Bez roku, bo okres jest krótszy, a na telefonie data mieści się w jednym wierszu. */
const shortDay = (value: string, language: string) => new Date(`${value}T12:00:00`).toLocaleDateString(language, { day: 'numeric', month: 'short' })

const zone = encodeURIComponent(Intl.DateTimeFormat().resolvedOptions().timeZone)

function useNumbers() {
  const { i18n } = useTranslation()
  const number = (value: number) => value.toLocaleString(i18n.language)
  const percent = (part: number, whole: number) => {
    const share = whole === 0 ? 0 : part / whole
    // Kilka brakujących tytułów nie może wyglądać jak komplet, a kilka znalezionych jak nic.
    const safe = share > 0 && share < 0.01 ? 0.01 : share < 1 && share > 0.99 ? 0.99 : share
    return safe.toLocaleString(i18n.language, { style: 'percent', maximumFractionDigits: 0 })
  }
  return { language: i18n.language, number, percent }
}

/** Liczby o portalu dla administratorów. Administrator serwera dostaje je tylko o swoich serwerach. */
export function Statistics({ isMainAdmin }: { isMainAdmin: boolean }) {
  const { t } = useTranslation()
  const { data, alert } = useLoad<Numbers>(`/api/admin/statistics?zone=${zone}`)
  return (
    <>
      <Heading level={2} text={t('statistics.title')} />
      <p>{t(isMainAdmin ? 'statistics.hint' : 'statistics.hintOwn')}</p>
      {alert || (!data && <p role="status">{t('stats.loading')}</p>)}
      {data && (
        <>
          <CatalogPart data={data} />
          <ServersPart servers={data.servers} />
          <DataPart data={data} />
          <GrowthPart growth={data.growth} everything={data.everything} />
        </>
      )}
      {isMainAdmin && <PeoplePart />}
      {isMainAdmin && <PortalPart />}
    </>
  )
}

function CatalogPart({ data: { catalog, added } }: { data: Numbers }) {
  const { t } = useTranslation()
  const { number } = useNumbers()
  return (
    <>
      <Heading level={3} text={t('statistics.catalog')} />
      <Tiles>
        <Tile label={t('stats.films')} value={number(catalog.movies)} note={t('statistics.onServers')} />
        <Tile label={t('stats.series')} value={number(catalog.series)} note={t('statistics.onServers')} />
        <Tile label={t('stats.episodes')} value={number(catalog.episodes)} note={t('statistics.onServers')} />
        <Tile label={t('statistics.repeated')} value={number(catalog.repeated)} note={t('statistics.repeatedHint')} />
        <Tile label={t('nav.moderation')} value={number(catalog.moderation)} note={t('statistics.moderationHint')} />
        {added && <Tile label={t('statistics.quarantine')} value={number(added.quarantine)} note={t('statistics.quarantineHint')} />}
      </Tiles>
      {added && (
        <BarTable
          title={t('statistics.added')}
          note={t('statistics.addedHint')}
          first={t('statistics.reason')}
          heads={[t('stats.films'), t('stats.series')]}
          bars={added.reasons.map((row) => ({ key: row.reason, label: t(`statistics.reasons.${row.reason}`), size: row.movies + row.series, cells: [number(row.movies), number(row.series)] }))}
        />
      )}
    </>
  )
}

function ServersPart({ servers }: { servers: Server[] }) {
  const { t } = useTranslation()
  const { language, number, percent } = useNumbers()
  const active = servers.filter((server) => server.status === 'active').length
  return (
    <>
      <Heading level={3} text={t('servers.title')} />
      <p>{t('statistics.connected', { active, count: servers.length })}</p>
      <BarTable
        title={t('statistics.space')}
        first={t('statistics.server')}
        heads={[t('stats.films'), t('stats.series'), t('stats.episodes'), t('statistics.size')]}
        bars={servers.map((server) => ({
          key: server.instanceId, label: <ServerName name={server.name} />, size: server.bytes,
          cells: [number(server.movies), number(server.series), number(server.episodes), server.bytes > 0 ? formatBytes(server.bytes, language) : t('files.unknown')],
        }))}
      />
      <Charts>
        {servers.map((server) => (
          <section key={server.instanceId} aria-label={server.name}>
            <Heading level={4} text={server.name}>
              {server.isSilent ? <Badge tone="danger">{t('servers.silent')}</Badge> : <Badge tone={server.status === 'active' ? 'good' : 'neutral'}>{t(`status.${server.status}`)}</Badge>}
            </Heading>
            <Facts
              facts={[
                [t('statistics.lastSync'), server.lastSyncAt ? formatDate(server.lastSyncAt, language) : t('statistics.never')],
                [t('statistics.versions'), [server.pluginVersion && `Filmodex ${server.pluginVersion}`, server.jellyfinVersion && `Jellyfin ${server.jellyfinVersion}`].filter(Boolean).join(', ')],
                [t('statistics.repeated'), number(server.repeated)],
                [t('statistics.noSize'), server.filesWithoutSize > 0 && number(server.filesWithoutSize)],
              ]}
            />
            {server.files > 0 && (
              <BarTable
                title={t('statistics.files')}
                first={t('statistics.files')}
                heads={[t('statistics.count'), t('statistics.share')]}
                full={server.files}
                bars={[
                  ...server.quality.map((row) => ({ key: row.name, label: row.name, size: row.files, cells: [number(row.files), percent(row.files, server.files)] })),
                  { key: 'polish', label: t('statistics.polish'), size: server.polishAudio, cells: [number(server.polishAudio), percent(server.polishAudio, server.files)] },
                  ...(server.unknownAudio > 0 ? [{ key: 'unknown', label: t('statistics.unknownAudio'), size: server.unknownAudio, cells: [number(server.unknownAudio), percent(server.unknownAudio, server.files)] }] : []),
                ]}
              />
            )}
          </section>
        ))}
      </Charts>
    </>
  )
}

function DataPart({ data: { data, ages, queues, everything } }: { data: Numbers }) {
  const { t } = useTranslation()
  const { language, number, percent } = useNumbers()
  const row = (key: string, label: ReactNode, part: number, whole: number): Bar => ({ key, label, size: part, cells: [number(part), percent(part, whole)] })
  const heads = [t('stats.titles'), t('statistics.share')]
  const source = (name: string) => (name === 'manual' ? t('statistics.manual') : name === 'jellyfin' ? 'Jellyfin' : name === 'tvdb' ? 'TVDB' : sourceName(t, name))
  const waiting = ({ state, waiting, held, seconds }: Queue) => {
    if (waiting === 0) return t('statistics.queueEmpty')
    return [
      t('statistics.queue', { count: waiting }),
      everything && state === 'ready' && waiting > held && seconds !== null && t('statistics.queueTime', { time: formatDuration(seconds, language) }),
      everything && state !== 'ready' && t(`statistics.queueStates.${state}`),
      held > 0 && t('statistics.queueHeld', { count: held }),
    ].filter(Boolean).join(' · ')
  }
  return (
    <>
      <Heading level={3} text={t('statistics.data')} />
      <p>{t('statistics.dataHint')}</p>
      <Charts>
        {data.fields.map(({ field, total, have, sources }) => (
          <BarTable
            key={field}
            title={t(`statistics.fields.${field}`)}
            first={t('statistics.source')}
            heads={heads}
            full={Math.max(total, 1)}
            bars={[row('all', <b>{t('statistics.any')}</b>, have, total), ...sources.map((item) => row(item.source, source(item.source), item.titles, total))]}
          />
        ))}
      </Charts>
      <Charts>
        {ages.map((age) => {
          const total = age.fresh + age.current + age.old + age.none + age.noId
          return (
            <BarTable
              key={age.service}
              title={t('statistics.ages', { service: serviceName(age.service) })}
              note={waiting(queues[age.service])}
              first={t('statistics.age')}
              heads={heads}
              full={Math.max(total, 1)}
              bars={(['fresh', 'current', 'old', 'none', 'noId'] as const).map((key) => row(key, t(`statistics.ageNames.${key}`), age[key], total))}
            />
          )
        })}
      </Charts>
    </>
  )
}

function GrowthPart({ growth, everything }: { growth: Numbers['growth']; everything: boolean }) {
  const { t } = useTranslation()
  const { language, number } = useNumbers()
  const [unit, setUnit] = useState<'weeks' | 'months'>('weeks')
  const label = (start: string) => (unit === 'weeks' ? t('statistics.weekFrom', { day: shortDay(start, language) }) : new Date(`${start}T12:00:00`).toLocaleDateString(language, { month: 'long', year: 'numeric' }))
  return (
    <>
      <Heading level={3} text={t('statistics.growth')} />
      <Tabs label={t('stats.period')} value={unit} options={(['weeks', 'months'] as const).map((value) => ({ value, label: t(`statistics.${value}`) }))} onChange={setUnit} />
      <BarTable
        title={t('statistics.newTitles')}
        note={t(everything ? 'statistics.growthHint' : 'statistics.growthHintOwn')}
        first={t('stats.period')}
        heads={[t('stats.films'), t('stats.series'), ...(everything ? [t('statistics.byPortal')] : [])]}
        bars={growth[unit].map((row) => ({ key: row.start, label: label(row.start), size: row.movies + row.series, cells: [number(row.movies), number(row.series), ...(everything ? [number(row.portal)] : [])] }))}
      />
    </>
  )
}

function PeoplePart() {
  const { t } = useTranslation()
  const { language, number } = useNumbers()
  const { data, alert } = useLoad<People>(`/api/admin/statistics/people?zone=${zone}`)
  const method = (value: string) => (value ? value.split('+').map((part) => t(`audit.methods.${part}`)).join(' + ') : '?')
  return (
    <>
      <Heading level={3} text={t('statistics.people')} />
      {alert}
      {data && (
        <>
          <p>{t('statistics.peopleHint')}</p>
          <Tiles>
            <Tile label={t('users.accounts')} value={number(data.accounts)} note={data.blocked > 0 ? t('statistics.blocked', { count: data.blocked }) : undefined} />
            <Tile label={t('statistics.active7')} value={number(data.active7)} />
            <Tile label={t('statistics.active30')} value={number(data.active30)} />
            <Tile label={t('statistics.neverIn')} value={number(data.never)} />
            <Tile label={t('statistics.mailsSent')} value={number(data.mails.sent)} note={t('statistics.last30')} />
            <Tile label={t('statistics.mailsFailed')} value={number(data.mails.failed)} note={t('statistics.last30')} />
          </Tiles>
          <Charts>
            <BarTable
              title={t('statistics.signIns')}
              note={t('statistics.last30')}
              first={t('statistics.day')}
              heads={[t('statistics.signInCount'), t('statistics.persons')]}
              bars={data.days.map((row) => ({ key: row.day, label: shortDay(row.day, language), size: row.count, cells: [number(row.count), number(row.people)] }))}
            />
            <BarTable
              title={t('statistics.methods')}
              note={t('statistics.last30')}
              first={t('statistics.method')}
              heads={[t('statistics.signInCount')]}
              bars={data.methods.map((row) => ({ key: row.method, label: method(row.method), size: row.count, cells: [number(row.count)] }))}
            />
          </Charts>
          <BarTable
            plain
            title={t('statistics.lastOf')}
            first={t('statistics.person')}
            heads={[t('statistics.lastSignIn'), t('statistics.lastActive')]}
            bars={data.people.map((person) => ({
              key: person.userId, size: 0,
              label: `${person.displayName}${person.blocked ? ` (${t('users.blocked')})` : ''}${person.isTestAccount ? ` (${t('users.test')})` : ''}`,
              cells: [
                person.signedInAt ? `${formatDate(person.signedInAt, language)}, ${method(person.method ?? '')}` : person.lastSeenAt ? t('statistics.longAgo') : t('statistics.never'),
                person.lastSeenAt ? formatAgo(person.lastSeenAt, language) : t('statistics.never'),
              ],
            }))}
          />
          <p>
            <Link to="/users">{t('nav.users')}</Link> · <Link to="/audit">{t('audit.title')}</Link>
          </p>
        </>
      )}
    </>
  )
}

function PortalPart() {
  const { t } = useTranslation()
  const { language, number } = useNumbers()
  const { data, alert } = useLoad<PortalSize>('/api/admin/statistics/portal')
  return (
    <>
      <Heading level={3} text={t('statistics.portal')} />
      {alert}
      {data && (
        <Tiles>
          <Tile label={t('statistics.database')} value={formatBytes(data.databaseBytes, language)} />
          <Tile label={t('statistics.pictures')} value={formatBytes(data.pictures.bytes, language)} note={t('statistics.pictureCount', { count: number(data.pictures.count) })} />
          <Tile label={t('statistics.backup')} value={data.backup ? formatDate(data.backup.createdAt, language) : t('statistics.none')} note={data.backup?.bytes ? formatBytes(data.backup.bytes, language) : undefined} />
          <Tile label={t('statistics.version')} value={current.version} />
        </Tiles>
      )}
    </>
  )
}
