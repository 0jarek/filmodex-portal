import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { formatDate } from '../format'
import { useLoad } from '../useAction'
import { Badge } from './Badge'
import { Card } from './Card'
import { Facts } from './Facts'
import { Checkbox } from './Field'
import { Form } from './Form'
import { Heading } from './Heading'
import { Message } from './Message'

interface State {
  enabled: boolean
  error: string | null
  errorAt: string | null
  pausedUntil: string | null
  lastSuccessAt: string | null
  titles: { checked: number; total: number }
  works: number
}

/** Kolekcje „na podstawie”: zgoda na pytanie Wikidaty i to, ile już wiadomo. */
export function WikidataCard({ onSaved }: { onSaved: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<State>('/api/admin/wikidata')
  if (!data) return alert || null
  const date = (value: string) => formatDate(value, i18n.language)
  const number = (value: number) => value.toLocaleString(i18n.language)
  const isBad = data.enabled && data.error !== null
  return (
    <Card>
      <Heading level={3} text={t('wikidata.title')}>
        <Badge tone={isBad ? 'danger' : data.enabled ? 'good' : 'neutral'}>{t(isBad ? 'tmdb.stopped' : data.enabled ? 'audit.on' : 'audit.off')}</Badge>
      </Heading>
      <p>{t('wikidata.about')}</p>
      <p>
        <b>{t('wikidata.sent')}</b>
      </p>
      {isBad && (
        <Message kind="warning">
          {t(`wikidata.errors.${data.error}`)} {data.errorAt && date(data.errorAt)}
          {data.pausedUntil && ` ${t('tmdb.nextTry', { date: date(data.pausedUntil) })}`}
        </Message>
      )}
      <Facts
        facts={[
          [t('wikidata.checked'), (data.enabled || data.titles.checked > 0) && t('tmdb.of', { done: number(data.titles.checked), total: number(data.titles.total) })],
          [t('wikidata.works'), data.works > 0 && number(data.works)],
          [t('tmdb.lastSuccess'), data.lastSuccessAt && date(data.lastSuccessAt)],
        ]}
      />
      <Form
        submit={t('wikidata.save')}
        action={async (form) => {
          await api('PUT', '/api/admin/wikidata', { enabled: form.get('enabled') === 'on' })
          await reload()
          await onSaved()
        }}
      >
        <Checkbox label={t('wikidata.enabled')} name="enabled" defaultChecked={data.enabled} />
      </Form>
    </Card>
  )
}
