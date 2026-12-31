import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { countryName } from '../format'
import { useLoad } from '../useAction'
import { Badge } from './Badge'
import { Card } from './Card'
import { Checkbox } from './Field'
import { Form } from './Form'
import { Heading } from './Heading'
import { Select } from './Select'
import { VodSource } from './VodSource'

interface State {
  enabled: boolean
  country: string
  countries: string[]
  /** Czy usuwać dane z TMDB starsze niż 6 miesięcy. */
  sixMonths: boolean
  /** Ile tytułów i obrazów jest starszych już teraz. */
  old: { titles: number; pictures: number }
}

/** Ustawienia serwisów VOD. Postęp pokazuje TmdbCard. */
export function VodCard({ onSaved }: { onSaved: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<State>('/api/admin/vod')
  if (!data) return alert || null
  const countries = data.countries.map((value) => ({ value, label: countryName(value, i18n.language) })).sort((a, b) => a.label.localeCompare(b.label, i18n.language))
  return (
    <Card>
      <Heading level={3} text={t('vod.settings')}>
        <Badge tone={data.enabled ? 'good' : 'neutral'}>{t(data.enabled ? 'audit.on' : 'audit.off')}</Badge>
      </Heading>
      <p>{t('vod.settingsHint')}</p>
      <p>{t('vod.sources')}</p>
      <Form
        submit={t('vod.save')}
        action={async (form) => {
          await api('PUT', '/api/admin/vod', { enabled: form.get('enabled') === 'on', country: form.get('country'), ...(data.enabled && { sixMonths: form.get('sixMonths') === 'on' }) })
          await reload()
          await onSaved()
        }}
      >
        <Checkbox label={t('vod.enabled')} name="enabled" defaultChecked={data.enabled} />
        <Select label={t('vod.country')} name="country" defaultValue={data.country} options={countries} />
        {data.enabled && (
          <div>
            <Checkbox label={t('vod.sixMonths')} name="sixMonths" defaultChecked={data.sixMonths} />
            <p>
              {t('vod.sixMonthsHint')}{' '}
              <a href="https://www.themoviedb.org/api-terms-of-use" target="_blank" rel="noopener noreferrer">
                {t('vod.sixMonthsTerms')}
              </a>
            </p>
            {!data.sixMonths && data.old.titles + data.old.pictures > 0 && (
              <p>{t('vod.sixMonthsOld', { titles: data.old.titles.toLocaleString(i18n.language), pictures: data.old.pictures.toLocaleString(i18n.language) })}</p>
            )}
          </div>
        )}
      </Form>
      <VodSource />
    </Card>
  )
}
