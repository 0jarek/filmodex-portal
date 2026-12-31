import { useEffect } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { formatDate } from '../format'
import { useLoad } from '../useAction'
import { FullSync, type FullSyncState } from './FullSync'
import styles from './Libraries.module.css'
import { Progress } from './Progress'

/** Liczby jednej biblioteki albo całego serwera. Pliki serialu to jego odcinki. */
interface Numbers {
  types: { type: 'movie' | 'series'; titles: number; files: number; withoutOverview: number; withoutCover: number }[]
  pending: number
  ignored: number
  /** Odcinki, których serialu serwer jeszcze nie przysłał. */
  waitingForSeries: number
  changedAt: string | null
}

interface Sync {
  runningSince: string | null
  startedAt?: string
  finishedAt: string | null
  isComplete: boolean
  /** Późniejsze porównanie potwierdziło całą listę. */
  confirmedLater?: boolean
  hasDetails: boolean
  received: number
  accepted: number
  pending: number
  outdated: number
  removed: number
  removalSkipped: boolean
  /** Plugin nie mógł odczytać części bibliotek. */
  partial: boolean
  skipped: Record<string, number>
}

interface Overview {
  libraries: { libraryId: string; name: string; numbers: Numbers }[]
  total: Numbers
  covers: { total: number; ready: number; rejected: number }
  /** Czy opisy są w zakresie importu. */
  descriptions: boolean
  /** Czy katalog pokazuje tej osobie kopie z tego serwera. */
  inCatalog: boolean
  lastSync: Sync | null
  fullSync?: FullSyncState
  /** Null, gdy portal nie zna daty pierwszego importu albo serwer nie jest aktywny. */
  firstImport: { completedAt: string | null; saved: number; received: number } | null
}

const refreshEvery = 15_000

/** Co przyszło z bibliotek serwera. W trakcie przysyłania okładek odświeża się samo. */
export function Libraries({ instanceId, canModerate }: { instanceId: string; canModerate: boolean }) {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<Overview>(`/api/admin/instances/${instanceId}/libraries`)
  const missing = data ? data.covers.total - data.covers.ready - data.covers.rejected : 0
  const waiting = missing > 0 || !!data?.lastSync?.runningSince || data?.firstImport?.completedAt === null || ['waiting', 'asked', 'running'].includes(data?.fullSync?.state ?? '')
  useEffect(() => {
    if (!waiting) return
    const timer = setInterval(() => void (document.hidden || reload().catch(() => undefined)), refreshEvery)
    return () => clearInterval(timer)
  }, [waiting])
  if (!data) return alert || null

  const number = (value: number) => value.toLocaleString(i18n.language)
  const numbers = ({ types, pending, ignored, waitingForSeries, changedAt }: Numbers, library?: string) => {
    const at = library ? `&library=${library}` : ''
    const link = (value: number, to: string | false) => (value > 0 && to ? <Link to={to}>{number(value)}</Link> : number(value))
    const queue = canModerate ? `/moderation?instance=${instanceId}${at}` : `/servers/${instanceId}/pending${library ? `?library=${library}` : ''}`
    return (
      <dl className={styles.numbers}>
        {types.flatMap(({ type, titles, files, withoutOverview, withoutCover }) => [
          <Item key={type} label={t(`libraries.types.${type}`)}>
            {link(titles, !!library && data.inCatalog && `${type === 'movie' ? '/' : '/series'}?library=${instanceId}.${library}`)}
          </Item>,
          <Item key={`${type} files`} label={t(type === 'series' ? 'libraries.episodes' : 'libraries.files')}>{number(files)}</Item>,
          <Item key={`${type} overview`} label={t('libraries.withoutOverview')}>{number(withoutOverview)}</Item>,
          <Item key={`${type} cover`} label={t('libraries.withoutCover')}>{number(withoutCover)}</Item>,
        ])}
        <Item label={t('libraries.pending')}>{link(pending, queue)}</Item>
        <Item label={t('libraries.ignored')}>{link(ignored, canModerate && `/moderation?ignored=true&instance=${instanceId}${at}`)}</Item>
        {waitingForSeries > 0 && <Item label={t('libraries.waitingForSeries')}>{number(waitingForSeries)}</Item>}
        <Item label={t('libraries.changed')}>{changedAt ? formatDate(changedAt, i18n.language) : t('libraries.never')}</Item>
      </dl>
    )
  }

  return (
    <>
      {data.firstImport?.completedAt === null && (
        <div role="status">
          <p>
            <strong>{t('firstImport.running')}</strong> {t('firstImport.hint')}
          </p>
          <Progress label={t('firstImport.items')} done={data.firstImport.saved} total={data.firstImport.received} />
        </div>
      )}
      {data.firstImport?.completedAt && <p>{t('firstImport.done', { date: formatDate(data.firstImport.completedAt, i18n.language) })}</p>}
      <LastSync sync={data.lastSync} />
      {data.fullSync && <FullSync instanceId={instanceId} request={data.fullSync} reload={reload} />}
      <Progress label={t('libraries.covers')} done={data.covers.ready} total={data.covers.total} />
      {missing > 0 && <p>{t('libraries.coversMissing', { count: missing })}</p>}
      {data.covers.rejected > 0 && <p>{t('libraries.coversRejected', { count: data.covers.rejected })}</p>}
      <p>{t('libraries.hint')}</p>
      {!data.descriptions && <p>{t('libraries.noDescriptions')}</p>}
      <ul className={styles.libraries}>
        {data.libraries.map((library) => (
          <li key={library.libraryId}>
            <h4>{library.name}</h4>
            {numbers(library.numbers, library.libraryId)}
          </li>
        ))}
        {/* Przy jednej bibliotece suma powtarzałaby te same liczby. */}
        {data.libraries.length > 1 && (
          <li>
            <h4>{t('libraries.total')}</h4>
            <p>{t('libraries.totalHint')}</p>
            {numbers(data.total)}
          </li>
        )}
      </ul>
    </>
  )
}

function Item({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div>
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  )
}

/** Wynik ostatniej pełnej synchronizacji słowami. */
function LastSync({ sync }: { sync: Sync | null }) {
  const { t, i18n } = useTranslation()
  const date = (value: string) => formatDate(value, i18n.language)
  const skipped = Object.entries(sync?.skipped ?? {}).filter(([, count]) => count > 0)
  return (
    <div>
      {sync?.runningSince && <p>{t('lastSync.running', { date: date(sync.runningSince) })}</p>}
      {sync?.startedAt && !sync.isComplete && !sync.confirmedLater && <p>{t('lastSync.failed', { date: date(sync.finishedAt ?? sync.startedAt) })}</p>}
      {sync?.startedAt && !sync.hasDetails && <p>{t('lastSync.noDetails')}</p>}
      {sync?.startedAt && sync.hasDetails && (
        <>
          <p>
            {t('lastSync.received', { count: sync.received, date: date(sync.finishedAt ?? sync.startedAt) })} {t('lastSync.accepted', { count: sync.accepted })} {t('lastSync.pending', { count: sync.pending })}
            {sync.outdated > 0 && ` ${t('lastSync.outdated', { count: sync.outdated })}`}
            {sync.removed > 0 && ` ${t('lastSync.removed', { count: sync.removed })}`}
          </p>
          {sync.partial ? !sync.confirmedLater && <p>{t('lastSync.partial')}</p> : sync.removalSkipped && <p>{t('lastSync.removalSkipped')}</p>}
          {skipped.length > 0 && (
            <>
              <p>{t('lastSync.skipped')}</p>
              <ul>
                {skipped.map(([reason, count]) => (
                  <li key={reason}>
                    {t([`lastSync.reasons.${reason}`, 'lastSync.reasons.other'])}: {count.toLocaleString(i18n.language)}
                  </li>
                ))}
              </ul>
            </>
          )}
        </>
      )}
    </div>
  )
}
