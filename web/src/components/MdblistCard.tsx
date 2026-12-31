import { useEffect } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { formatDate } from '../format'
import { useAction, useLoad } from '../useAction'
import { Actions } from './Actions'
import { Badge } from './Badge'
import { Button } from './Button'
import { Card } from './Card'
import { Facts } from './Facts'
import { Field } from './Field'
import { Form } from './Form'
import { Heading } from './Heading'
import { Message } from './Message'
import { RatingCredits } from './RatingCredits'

interface Limits {
  queueLimit: number
  reserveLimit: number
  minHours: number
}

interface State extends Limits {
  enabled: boolean
  paused: boolean
  error: string | null
  errorAt: string | null
  pausedUntil: string | null
  lastSuccessAt: string | null
  defaults: Limits
  /** Null, dopóki MDBList nie podało swoich liczb. */
  accountLimit: number | null
  accountLeft: number | null
  resetsAt: string | null
  queueUsed: number
  reserveUsed: number
  otherUsed: number
  titles: { total: number; noId: number; checked: number; found: number; waiting: number }
}

const service = 'MDBList'
const rules = 'https://docs.mdblist.com/docs/api_usage.html'

/** Zużycie dziennego limitu MDBList i jego podział. Odświeża się samo. */
export function MdblistCard() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<State>('/api/admin/mdblist')
  useEffect(() => {
    // Błąd jednego odświeżenia nie szkodzi, bo następne jest za chwilę.
    const timer = setInterval(() => void (document.hidden || reload().catch(() => undefined)), 5000)
    return () => clearInterval(timer)
  }, [])
  if (!data) return loadAlert || null
  if (!data.enabled) return null

  const number = (value: number) => value.toLocaleString(i18n.language)
  const date = (value: string) => formatDate(value, i18n.language)
  const { queueLimit, reserveLimit, minHours, defaults, titles, accountLimit, accountLeft } = data
  const save = async (next: Limits, paused = data.paused) => {
    await api('PUT', '/api/admin/mdblist', { paused, ...next })
    await reload()
  }
  const now = { queueLimit, reserveLimit, minHours }
  const usual = queueLimit === defaults.queueLimit && reserveLimit === defaults.reserveLimit && minHours === defaults.minHours
  const link = (
    <a href={rules} target="_blank" rel="noopener noreferrer">
      {t('mdblist.queueLink')}
    </a>
  )
  return (
    <Card>
      <Heading level={3} text={t('mdblist.title')}>
        <Badge tone={data.paused || data.error ? 'danger' : 'good'}>{t(data.paused ? 'tmdb.paused' : data.error ? 'tmdb.stopped' : 'tmdb.works')}</Badge>
      </Heading>
      <p>{t('mdblist.about')}</p>
      {alert}
      {data.error && (
        <Message kind="warning">
          {t(`vod.errors.${data.error}`, { service })} {data.errorAt && date(data.errorAt)}
          {data.pausedUntil && ` ${t('tmdb.nextTry', { date: date(data.pausedUntil) })}`}
        </Message>
      )}
      {accountLimit !== null && queueLimit + reserveLimit > accountLimit && <Message kind="warning">{t('mdblist.tooMuch', { limit: number(accountLimit) })}</Message>}
      {queueLimit > 0 && (
        <Message kind="warning">
          {t('mdblist.queueOn')} {link}
        </Message>
      )}
      <Facts
        facts={[
          [t('mdblist.reserveUsed'), t('tmdb.of', { done: number(data.reserveUsed), total: number(reserveLimit) })],
          [t('mdblist.queueUsed'), queueLimit === 0 ? t('mdblist.queueOff') : t('tmdb.of', { done: number(data.queueUsed), total: number(queueLimit) })],
          [t('mdblist.otherUsed'), data.otherUsed > 0 && number(data.otherUsed)],
          [t('mdblist.account'), accountLimit !== null && accountLeft !== null ? t('tmdb.of', { done: number(accountLeft), total: number(accountLimit) }) : t('mdblist.unknown')],
          [t('mdblist.resets'), data.resetsAt && date(data.resetsAt)],
          [t('mdblist.found'), t('tmdb.of', { done: number(titles.found), total: number(titles.total) })],
          [t('mdblist.waiting'), titles.waiting > 0 && number(titles.waiting)],
          [t('tmdb.noId', { service }), titles.noId > 0 && number(titles.noId)],
          [t('tmdb.lastSuccess'), data.lastSuccessAt ? date(data.lastSuccessAt) : t('tmdb.never')],
        ]}
      />
      <Actions>
        <Button kind="secondary" disabled={busy} onClick={() => void run(() => save(now, !data.paused))}>
          {t(data.paused ? 'tmdb.resumeAll' : 'tmdb.pauseAll')}
        </Button>
      </Actions>
      <details>
        <summary>{t('mdblist.limits')}</summary>
        <Form
          key={`${queueLimit} ${reserveLimit} ${minHours}`}
          submit={t('mdblist.save')}
          action={(form) => save({ queueLimit: Number(form.get('queueLimit')), reserveLimit: Number(form.get('reserveLimit')), minHours: Number(form.get('minHours')) })}
        >
          <Field label={t('mdblist.reserveLimit')} hint={t('mdblist.reserveHint')} name="reserveLimit" type="number" min={0} max={1000000} required defaultValue={reserveLimit} />
          <Field label={t('mdblist.queueLimit')} hint={t('mdblist.queueHint')} name="queueLimit" type="number" min={0} max={1000000} required defaultValue={queueLimit} />
          <p>
            {t('mdblist.queueRule')} {link}
          </p>
          <Field label={t('mdblist.minHours')} hint={t('mdblist.minHint')} name="minHours" type="number" min={1} max={144} required defaultValue={minHours} />
        </Form>
        {!usual && (
          <Button kind="secondary" disabled={busy} onClick={() => void run(() => save(defaults))}>
            {t('mdblist.reset')}
          </Button>
        )}
      </details>
      <RatingCredits imdb={false} mdblist />
    </Card>
  )
}
