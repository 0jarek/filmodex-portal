import { useEffect, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { formatDate } from '../format'
import type { Mine, ServerHeart } from '../mine'
import { useAction } from '../useAction'
import { Actions } from './Actions'
import { Faces } from './Avatar'
import { Badge } from './Badge'
import { Button } from './Button'
import buttons from './Button.module.css'
import { Icon } from './Icon'
import styles from './MyTitle.module.css'
import { Progress } from './Progress'
import { ServerIcon, ServerIcons } from './ServerIcon'
import type { Server } from './WhereToWatch'

interface Props {
  mediaId: string
  type: 'movie' | 'series'
  title: string
  /** Undefined, dopóki się nie wczyta. */
  mine?: Mine
  servers: Server[]
  reload: () => Promise<void>
  /** Cały tytuł został oznaczony jako obejrzany. */
  onWatched?: () => void
  /** Pierwszy przycisk w rzędzie. */
  children: ReactNode
}

interface Part {
  props: Props & { mine: Mine }
  busy: boolean
  /** Wysyła zmianę i odświeża stan. */
  send: (path: string, body: object, then?: () => void) => void
}

/** Rząd przycisków przy tytule, a pod nim moje oglądanie. Każdy widzi tu tylko swoje dane i liczbę innych osób. */
export function MyTitle({ children, ...rest }: Props) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const { mine, mediaId, type, reload } = rest
  const waiting = !!mine?.hearts.some((heart) => heart.request === 'waiting')
  // Serce jest na serwerze, a nie w portalu, więc zmiana chwilę trwa.
  useEffect(() => {
    if (!waiting) return
    const timer = setInterval(() => void (document.hidden || reload().catch(() => undefined)), 3000)
    return () => clearInterval(timer)
  }, [waiting, mediaId])
  const send = (path: string, body: object, then?: () => void) =>
    void run(async () => {
      await api('PUT', path, { mediaId, ...body })
      await reload()
      then?.()
    })
  const part = mine && { props: { ...rest, mine, children }, busy, send }
  return (
    <section className={styles.mine} aria-label={t('mine.title')}>
      <Actions>
        {children}
        {part && (
          <>
            <WatchedButtons {...part} />
            {part.props.mine.hearts.map((heart) => (
              <HeartButton key={heart.instanceId} {...part} heart={heart} />
            ))}
          </>
        )}
      </Actions>
      {alert}
      {part && (
        <>
          {part.props.mine.hearts.map((heart) => (
            <HeartState key={heart.instanceId} {...part} heart={heart} />
          ))}
          <WatchedState {...part.props} />
          {part.props.mine.linkedServers.length === 0 && (
            <p>
              <small>
                {t('mine.noLink')} <Link to="/account">{t('mine.howToLink')}</Link>
              </small>
            </p>
          )}
          {part.props.mine.people.count > 0 && (
            <p>
              <Faces people={part.props.mine.people.names.map((name, index) => ({ id: part.props.mine.people.ids[index], name }))} />{' '}
              {t('mine.people', { count: part.props.mine.people.count, context: type })}{' '}
              {part.props.mine.people.names.length > 0 && t('mine.shared', { names: part.props.mine.people.names.join(', ') })}
            </p>
          )}
        </>
      )}
    </section>
  )
}

function WatchedButtons({ props: { type, title, mine, onWatched }, busy, send }: Part) {
  const { t } = useTranslation()
  const mark = (watched: boolean) => {
    if (type === 'movie' || window.confirm(t(watched ? 'mine.confirmAll' : 'mine.confirmNone'))) send('/api/history', { watched }, watched ? onWatched : undefined)
  }
  return (
    <>
      {!mine.history?.watched && (
        <Button kind="secondary" disabled={busy} aria-label={t('mine.markTitle', { title })} onClick={() => mark(true)}>
          {t('mine.mark', { context: type })}
        </Button>
      )}
      {mine.history && (
        <Button kind="secondary" disabled={busy} aria-label={t('mine.unmarkTitle', { title })} onClick={() => mark(false)}>
          {t('mine.unmark', { context: type })}
        </Button>
      )}
    </>
  )
}

function WatchedState({ type, mine, servers }: Part['props']) {
  const { t, i18n } = useTranslation()
  const { history } = mine
  // Stan na serwerze pokazujemy osobno, bo może być inny niż w portalu.
  const film = type === 'movie' ? mine.parts[0] : undefined
  const there = servers.filter((server) => film?.servers.includes(server.instanceId))
  return (
    <>
      {(history?.watched || there.length > 0) && (
        <p>
          {history?.watched && <Badge tone="good">{t('mine.watched')}</Badge>} {history?.watched && history.playedAt && <small>{t('mine.playedAt', { date: formatDate(history.playedAt, i18n.language) })}</small>}{' '}
          {there.length > 0 && <small><ServerIcons servers={there.map((server) => server.instanceId)} />{t('mine.onServer', { servers: there.map((server) => server.name).join(', ') })}</small>}
        </p>
      )}
      {type === 'series' && history && history.total !== null && <Progress label={t('mine.episodes')} done={history.episodes} total={history.total} />}
      {type === 'series' && history && history.total !== null && !history.listed && <small>{t('mine.fromFiles')}</small>}
      {type === 'series' && history && history.total === null && <p>{t('mine.episodesOnly', { count: history.episodes })}</p>}
      {history?.percent != null && <Started percent={history.percent} context={type} />}
    </>
  )
}

/** Pasek „obejrzane do połowy”. */
export function Started({ percent, context }: { percent: number; context?: 'movie' | 'series' }) {
  const { t } = useTranslation()
  return <Progress label={t('mine.started', { context })} done={percent} total={100} percent />
}

const isPending = (heart: ServerHeart) => heart.request === 'waiting' || heart.request === 'unavailable'
const isFailed = (heart: ServerHeart) => !!heart.request && !isPending(heart)
/** Nieudaną prośbę ponawia ten sam przycisk, a czekającą można jeszcze odwołać. */
const wantedNext = (heart: ServerHeart) => (isPending(heart) ? !heart.wanted : isFailed(heart) ? !!heart.wanted : !heart.favorite)

function HeartButton({ props: { title, servers }, busy, send, heart }: Part & { heart: ServerHeart }) {
  const { t } = useTranslation()
  const name = servers.find((server) => server.instanceId === heart.instanceId)?.name ?? ''
  return (
    <button
      type="button"
      className={`${buttons.button} ${buttons.secondary} ${styles.heart}`}
      disabled={busy}
      aria-pressed={heart.favorite}
      aria-label={t('mine.heartTitle', { title, server: name })}
      onClick={() => send('/api/favorites', { instanceId: heart.instanceId, favorite: wantedNext(heart) })}
    >
      <span className={styles.sign}>
        <Icon name="heart" />
      </span>
      <ServerIcon server={heart.instanceId} />
      {t(heart.favorite ? 'mine.isFavorite' : 'mine.favorite', { server: name })}
    </button>
  )
}

/** Co z prośbą do serwera. Mogła się nie udać. */
function HeartState({ props: { servers }, busy, send, heart }: Part & { heart: ServerHeart }) {
  const { t } = useTranslation()
  const name = servers.find((server) => server.instanceId === heart.instanceId)?.name
  return (
    <p role="status">
      {heart.request && `${name ? `${name}: ` : ''}${t(`mine.requests.${heart.request}`, { context: heart.wanted ? 'add' : 'remove' })} `}
      {isFailed(heart) && (
        <Button kind="link" disabled={busy} onClick={() => send('/api/favorites', { instanceId: heart.instanceId, favorite: wantedNext(heart) })}>
          {t('mine.retry')}
        </Button>
      )}
    </p>
  )
}
