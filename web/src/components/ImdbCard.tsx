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
import { RatingCredits } from './RatingCredits'

interface State {
  enabled: boolean
  /** Null, zanim portal pierwszy raz pobierze plik. */
  result: 'updated' | 'unchanged' | 'unavailable' | 'damaged' | null
  triedAt: string | null
  checkedAt: string | null
  nextAt: string
  titles: number
  withId: number
}

/** Codzienny plik z ocenami IMDb: włącznik i wynik ostatniego pobrania. */
export function ImdbCard({ onSaved }: { onSaved: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<State>('/api/admin/imdb')
  if (!data) return alert || null
  const date = (value: string) => formatDate(value, i18n.language)
  const number = (value: number) => value.toLocaleString(i18n.language)
  const isBad = data.enabled && (data.result === 'unavailable' || data.result === 'damaged')
  return (
    <Card>
      <Heading level={3} text={t('imdb.title')}>
        <Badge tone={isBad ? 'danger' : data.enabled ? 'good' : 'neutral'}>{t(isBad ? 'imdb.failed' : data.enabled ? 'audit.on' : 'audit.off')}</Badge>
      </Heading>
      <p>{t('imdb.about')}</p>
      <p>
        <b>{t('imdb.terms')}</b>
      </p>
      <Facts
        facts={[
          [t('imdb.last'), data.triedAt && data.result && `${date(data.triedAt)}. ${t(`imdb.results.${data.result}`)}`],
          [t('imdb.titles'), data.checkedAt && t('tmdb.of', { done: number(data.titles), total: number(data.withId) })],
          [t('imdb.next'), data.enabled && (new Date(data.nextAt) > new Date() ? t('imdb.after', { date: date(data.nextAt) }) : t('imdb.soon'))],
        ]}
      />
      <Form
        submit={t('imdb.save')}
        action={async (form) => {
          await api('PUT', '/api/admin/imdb', { enabled: form.get('enabled') === 'on' })
          await reload()
          await onSaved()
        }}
      >
        <Checkbox label={t('imdb.enabled')} name="enabled" defaultChecked={data.enabled} />
      </Form>
      <RatingCredits imdb mdblist={false} />
    </Card>
  )
}
