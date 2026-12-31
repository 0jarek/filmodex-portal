import { useEffect } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { episodesText } from '../calendar'
import { Badge } from '../components/Badge'
import { Empty } from '../components/Empty'
import { Heading } from '../components/Heading'
import { Icon, type IconName } from '../components/Icon'
import { ServerIcons } from '../components/ServerIcon'
import { formatAgo, formatDate, formatDay } from '../format'
import { listPath } from '../lists'
import { refreshNotices } from '../notices'
import { useLoad } from '../useAction'
import styles from './Notices.module.css'
import { seasonsText } from './Requests'

interface Notice {
  batch: string
  kind: string
  createdAt: string
  unread: boolean
  happenedAt: string | null
  amount: number | null
  servers: string[]
  /** Własna lista, o której zdecydował moderator. */
  list?: { listId: string; name: string } | null
  count: number
  items: { requestId: string | null; mediaId: string | null; title: string | null; year: number | null; seasons: number[]; reason: string | null; season?: number | null; first?: number | null; last?: number | null; count?: number | null; premiere?: string | null; day?: string | null; oldDay?: string | null }[]
}

/** Ikona i ekran, na którym da się coś zrobić. */
const kinds: Record<string, [IconName, string]> = {
  request_accepted: ['request', '/requests'],
  request_rejected: ['request', '/requests'],
  request_done: ['good', '/requests'],
  watchlist: ['bookmark', '/watchlist'],
  premiere: ['announcement', '/calendar'],
  tracked_here: ['good', '/tracked'],
  in_subscription: ['good', '/tracked'],
  date_moved: ['announcement', '/calendar'],
  linked: ['people', '/account'],
  friend_invited: ['people', '/together'],
  group_invited: ['people', '/together'],
  vote_started: ['people', '/together'],
  vote_ended: ['people', '/together'],
  list_hidden: ['moderation', '/lists'],
  list_shown: ['good', '/lists'],
  list_reported: ['moderation', '/moderation#lists'],
  new_request: ['request', '/requests/manage'],
  moderation: ['moderation', '/moderation'],
  server_silent: ['server', '/servers'],
  backup_failed: ['bad', '/settings/backups'],
}

/** Powiadomienia. Otwarcie listy oznacza je jako przeczytane, ale „Nowe” zostaje do wyjścia z ekranu. */
export function Notices() {
  const { t, i18n } = useTranslation()
  const { data, alert } = useLoad<Notice[]>(`/api/notices?lang=${i18n.language}`, true)
  const unread = data?.filter((notice) => notice.unread).map((notice) => notice.batch) ?? []
  useEffect(() => {
    // Tylko te, które widać. Co przyszło w międzyczasie, zostaje nowe.
    if (unread.length > 0) void api('POST', '/api/notices/read', { batches: unread }).then(refreshNotices, () => undefined)
  }, [unread.join()])
  // Śledzone: który sezon i odcinki, gdzie i kiedy, a przy zmianie także poprzednia data.
  const tracked = (item: Notice['items'][number], kind: string) =>
    [
      item.season != null && (kind === 'date_moved' && item.first == null ? t('series.season', { number: item.season }) : episodesText(t, item.season, item.first, item.last)),
      // W subskrypcji to nazwa serwisu.
      item.premiere && item.premiere !== 'air' && (kind === 'in_subscription' ? item.premiere : t(`calendar.kinds.${item.premiere}`)),
      item.day && (item.oldDay ? t('notices.moved', { day: formatDay(item.day, i18n.language), old: formatDay(item.oldDay, i18n.language) }) : formatDay(item.day, i18n.language)),
      kind === 'date_moved' && (item.count ?? 0) > 1 && t('notices.more', { count: item.count! - 1 }),
    ]
      .filter(Boolean)
      .map((text) => `, ${text}`)
      .join('')
  const known = data?.filter((notice) => kinds[notice.kind])
  return (
    <>
      <Heading level={2} text={t('notices.title')}>
        <Link to="/account#notices">{t('notices.settings')}</Link>
      </Heading>
      {alert}
      {known?.length === 0 && <Empty picture="empty" text={t('notices.empty')} />}
      {known && known.length > 0 && (
        <ul className={styles.list}>
          {known.map((notice) => {
            const [icon, to] = kinds[notice.kind]
            const own = notice.list
            const more = notice.count - notice.items.length
            return (
              <li key={notice.batch} data-new={notice.unread || undefined}>
                <Icon name={icon} />
                <div className={styles.text}>
                  <p>
                    <ServerIcons servers={notice.servers} />
                    <b>{t(`notices.kinds.${notice.kind}`, { count: notice.amount ?? notice.count, server: notice.servers.join(', '), date: notice.happenedAt && formatDate(notice.happenedAt, i18n.language) })}</b>{' '}
                    {notice.unread && <Badge tone="accent">{t('notices.new')}</Badge>}
                  </p>
                  {notice.items.length > 0 && (
                    <ul className={styles.items}>
                      {notice.items.map((item, index) => {
                        const name = item.title ?? t('collections.untitled')
                        return (
                          <li key={index}>
                            {item.mediaId ? <Link to={`/movies/${item.mediaId}`}>{name}</Link> : name}
                            {item.year && ` (${item.year})`}
                            {item.seasons.length > 0 && `, ${seasonsText(t, item.seasons)}`}
                            {tracked(item, notice.kind)}
                            {item.reason && `. ${t('requests.reason', { reason: item.reason })}`}
                          </li>
                        )
                      })}
                      {more > 0 && <li>{t('notices.more', { count: more })}</li>}
                    </ul>
                  )}
                  {own && <p>„{own.name}”</p>}
                  <Link to={own ? listPath(own.listId) : to}>{t(`notices.open.${notice.kind}`)}</Link>
                  <small>{formatAgo(notice.createdAt, i18n.language)}</small>
                </div>
              </li>
            )
          })}
        </ul>
      )}
    </>
  )
}
