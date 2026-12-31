import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { formatDate, formatDuration } from '../format'
import { useAction, useLoad } from '../useAction'
import { Actions } from './Actions'
import { Badge } from './Badge'
import { Button } from './Button'
import { Card } from './Card'
import { Field } from './Field'
import { Form } from './Form'
import { Heading } from './Heading'
import { Message } from './Message'
import { Progress } from './Progress'
import { ScanFields, scanOptions, type ScanMode } from './ScanFields'
import { ServerIcon } from './ServerIcon'
import styles from './SourceCard.module.css'

/** Usługi, z których portal pobiera dane. */
export type Service = 'tmdb' | 'tvdb'

interface Scan {
  scanId: string
  /** Null, gdy tytuły są z kilku serwerów. */
  server: string | null
  state: 'waiting' | 'choice' | 'running' | 'paused' | 'stopped' | 'idle' | 'done'
  mode: ScanMode
  dailyLimit: number | null
  hourFrom: number | null
  hourTo: number | null
  reason: string | null
  stoppedAt: string | null
  resumeAt: string | null
  total: number
  left: number
  finishedAt: string | null
  secondsLeft: number
  isMeasured: boolean
  estimates: Partial<Record<ScanMode, number>>
}

interface State {
  enabled: boolean
  paused: boolean
  batchLimit: number
  error: string | null
  errorAt: string | null
  pausedUntil: string | null
  lastSuccessAt: string | null
  titles: { total: number; done: number; unknown: number; failed: number; noId: number; waiting: number; parts?: number }
  /** Tylko TMDB. */
  logos: { total: number; ready: number } | null
  scans: Scan[]
  /** Tytuły dodane przez portal, których jeszcze nie widać, i na co czekają. Tylko TMDB. */
  hidden?: Record<(typeof reasons)[number] | 'total', number> | null
}

const reasons = ['answer', 'poster', 'failed', 'noPoster', 'unknown'] as const
const refreshEvery = 5000
const slower: Partial<Record<ScanMode, ScanMode>> = { normal: 'slow', slow: 'very_slow' }

/** Postęp pobierania z jednej usługi i sterowanie nim. Odświeża się sam. */
export function SourceCard({ service }: { service: Service }) {
  const { t, i18n } = useTranslation()
  const path = `/api/admin/${service}`
  const name = service.toUpperCase()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<State>(path)
  useEffect(() => {
    // Błąd jednego odświeżenia nie szkodzi, bo następne jest za chwilę.
    const timer = setInterval(() => void (document.hidden || reload().catch(() => undefined)), refreshEvery)
    return () => clearInterval(timer)
  }, [])
  if (!data) return loadAlert || null
  if (!data.enabled) return null

  const { titles, logos } = data
  const number = (value: number) => value.toLocaleString(i18n.language)
  const save = async (paused: boolean, batchLimit: number) => {
    await api('PUT', path, { paused, batchLimit })
    await reload()
  }
  return (
    <Card>
      <Heading level={3} text={t('tmdb.title', { service: name })}>
        <Badge tone={data.paused || data.error ? 'danger' : 'good'}>{t(data.paused ? 'tmdb.paused' : data.error ? 'tmdb.stopped' : 'tmdb.works')}</Badge>
      </Heading>
      {alert}
      {data.error && (
        <Message kind="warning">
          {t(`vod.errors.${data.error}`, { service: name })} {data.errorAt && formatDate(data.errorAt, i18n.language)}
          {data.pausedUntil && ` ${t('tmdb.nextTry', { date: formatDate(data.pausedUntil, i18n.language) })}`}
        </Message>
      )}
      <Progress label={t('tmdb.titles')} done={titles.done} total={titles.total} />
      {logos && <Progress label={t('tmdb.logos')} done={logos.ready} total={logos.total} />}
      <dl className={styles.facts}>
        {(
          [
            ['waiting', number(titles.waiting)],
            ...(titles.parts ? [['parts', number(titles.parts)] as const] : []),
            ['unknown', number(titles.unknown)],
            ['failed', number(titles.failed)],
            ['noId', number(titles.noId)],
            ['lastSuccess', data.lastSuccessAt ? formatDate(data.lastSuccessAt, i18n.language) : t('tmdb.never')],
          ] as const
        ).map(([fact, value]) => (
          <div key={fact}>
            <dt>{t(`tmdb.${fact}`, { service: name })}</dt>
            <dd>{value}</dd>
          </div>
        ))}
      </dl>
      {!!data.hidden?.total && (
        <>
          <p>{t('hiddenTitles.count', { count: data.hidden.total })}</p>
          <ul>
            {reasons.filter((reason) => data.hidden![reason]).map((reason) => (
              <li key={reason}>{t(`hiddenTitles.${reason}`, { number: number(data.hidden![reason]) })}</li>
            ))}
          </ul>
        </>
      )}
      {titles.noId > 0 && <WithoutId service={service} />}
      {titles.failed > 0 && <p>{t('tmdb.failedHint', { service: name })}</p>}
      <Actions>
        <Button kind="secondary" disabled={busy} onClick={() => void run(() => save(!data.paused, data.batchLimit))}>
          {t(data.paused ? 'tmdb.resumeAll' : 'tmdb.pauseAll')}
        </Button>
      </Actions>
      {data.scans.map((scan) => (
        <ScanPart key={scan.scanId} service={service} scan={scan} onChanged={reload} />
      ))}
      <details>
        <summary>{t('tmdb.batch')}</summary>
        <Form submit={t('tmdb.saveBatch')} action={(form) => save(data.paused, Number(form.get('batchLimit')))}>
          <Field label={t('tmdb.batchLimit')} hint={t('tmdb.batchHint')} name="batchLimit" type="number" min={0} max={100000} required defaultValue={data.batchLimit} />
        </Form>
      </details>
    </Card>
  )
}

/** Tytuły bez ID, po którym można pytać, z przejściem do poprawienia. */
function WithoutId({ service }: { service: Service }) {
  const { t } = useTranslation()
  const { data, alert } = useLoad<{ mediaId: string; title: string; year: number | null; type: 'movie' | 'series' }[]>(`/api/admin/${service}/no-id`)
  return (
    <details>
      <summary>{t('tmdb.noIdList')}</summary>
      <p>{t('tmdb.noIdHint', { context: service })}</p>
      {alert}
      <ul>
        {data?.map(({ mediaId, title, year, type }) => (
          <li key={mediaId}>
            <Link to={`/movies/${mediaId}/edit`}>
              {title} {year && `(${year})`}
            </Link>{' '}
            {type === 'series' && t('kinds.one.series')}
          </li>
        ))}
      </ul>
    </details>
  )
}

/** Jedna duża paczka tytułów. */
function ScanPart({ service, scan, onChanged }: { service: Service; scan: Scan; onChanged: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [choosing, setChoosing] = useState(false)
  const { state } = scan
  const name = service.toUpperCase()
  const send = async (action: string, options?: object) => {
    await api('POST', `/api/admin/${service}/scans/${scan.scanId}`, { action, options })
    setChoosing(false)
    await onChanged()
  }
  const date = (value: string) => formatDate(value, i18n.language)
  const tooEarly = !!scan.resumeAt && new Date(scan.resumeAt) > new Date()
  // Po odmowie z powodu tempa proponujemy wolniejsze.
  const proposed = scan.reason === 'rate_limited' ? (slower[scan.mode] ?? scan.mode) : scan.mode === 'later' ? 'normal' : scan.mode
  return (
    <section className={styles.scan} aria-label={scan.server ? t('scan.titleServer', { name: scan.server }) : t('scan.title')}>
      <h4>
        <ServerIcon server={scan.server} />
        {scan.server ? t('scan.titleServer', { name: scan.server }) : t('scan.title')}{' '}
        <Badge tone={state === 'stopped' ? 'danger' : state === 'running' ? 'good' : 'neutral'}>{t(`scan.states.${state}`)}</Badge>
      </h4>
      {state === 'waiting' ? (
        <p>{t('scan.waitingHint', { service: name, mode: t(`scan.modes.${scan.mode}`) })}</p>
      ) : (
        <Progress label={t('scan.checked')} done={scan.total - scan.left} total={scan.total} />
      )}
      {state === 'choice' && <p>{t('scan.choiceHint', { service: name, count: scan.left })}</p>}
      {state === 'done' && scan.finishedAt && <p>{t('scan.finished', { date: date(scan.finishedAt) })}</p>}
      {state === 'running' && (
        <p>
          {t(`scan.modes.${scan.mode}`)}. {t(scan.isMeasured ? 'scan.left' : 'scan.atLeast', { time: formatDuration(scan.secondsLeft, i18n.language) })}
        </p>
      )}
      {state === 'stopped' && (
        <Message kind="warning">
          {t('scan.stoppedAt', { date: scan.stoppedAt && date(scan.stoppedAt) })} {t(`scan.reasons.${scan.reason}`, { service: name })}
          {tooEarly && ` ${t('scan.resumeAt', { date: date(scan.resumeAt!) })}`}
        </Message>
      )}
      {alert}
      {choosing || state === 'choice' ? (
        <Form submit={t('scan.start')} action={(form) => send('start', scanOptions(form))}>
          <ScanFields service={service} mode={proposed} dailyLimit={scan.dailyLimit} hourFrom={scan.hourFrom} hourTo={scan.hourTo} estimates={scan.estimates} />
        </Form>
      ) : (
        state !== 'done' && (
          <Actions>
            <Button kind={state === 'running' || state === 'waiting' ? 'secondary' : 'primary'} disabled={busy || tooEarly} onClick={() => setChoosing(true)}>
              {t(state === 'running' || state === 'waiting' ? 'scan.change' : 'scan.resume')}
            </Button>
            {state === 'running' && (
              <Button kind="secondary" disabled={busy} onClick={() => void run(() => send('pause'))}>
                {t('scan.pause')}
              </Button>
            )}
            {['running', 'paused', 'stopped'].includes(state) && (
              <Button kind="danger" disabled={busy} onClick={() => void run(() => send('cancel'))}>
                {t('scan.cancel')}
              </Button>
            )}
          </Actions>
        )
      )}
    </section>
  )
}
