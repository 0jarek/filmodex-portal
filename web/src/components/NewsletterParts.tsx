import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { formatDate } from '../format'
import type { LetterRow, LetterState } from '../newsletters'
import { Badge } from './Badge'
import { Message } from './Message'
import { Progress } from './Progress'

const tones = { draft: 'neutral', scheduled: 'current', sending: 'current', paused: 'neutral', done: 'good', stopped: 'neutral' } as const

export function LetterStateBadge({ state }: { state: LetterState }) {
  const { t } = useTranslation()
  return <Badge tone={tones[state]}>{t(`newsletter.states.${state}`)}</Badge>
}

/** Czego brakuje do wysyłania i gdzie to ustawić. */
export function NoMail() {
  const { t } = useTranslation()
  return (
    <Message kind="warning">
      {t('newsletter.noMail')} <Link to="/mail">{t('newsletter.setMail')}</Link>
    </Message>
  )
}

/** Daty, postęp i wynik. Adresów odbiorców portal nie pokazuje ani nie przechowuje. */
export function LetterFacts({ row }: { row: LetterRow }) {
  const { t, i18n } = useTranslation()
  const date = (value: string) => formatDate(value, i18n.language)
  if (row.state === 'draft') return <small>{t('newsletter.changedAt', { date: date(row.changedAt) })}</small>
  if (row.state === 'scheduled') return <p>{t('newsletter.scheduledAt', { date: date(row.scheduledAt!) })}</p>
  const handled = row.sent + row.failed + row.skipped
  return (
    <>
      {!row.finishedAt && <Progress label={t('newsletter.progress')} done={handled} total={row.people} />}
      <p>{(['sent', 'failed', 'skipped'] as const).filter((key) => key === 'sent' || row[key] > 0).map((key) => t(`newsletter.numbers.${key}`, { count: row[key] })).join(' · ')}</p>
      {row.error && <p>{t('newsletter.lastError', { error: t([`mail.errors.${row.error.split(' ')[0]}`, 'mail.errors.connection']) })}</p>}
      <small>
        {t('newsletter.startedAt', { date: date(row.startedAt!) })}
        {row.finishedAt && ` · ${t('newsletter.finishedAt', { date: date(row.finishedAt) })}`}
      </small>
    </>
  )
}
