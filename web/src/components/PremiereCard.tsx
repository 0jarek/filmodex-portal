import { useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { countryName, formatDate } from '../format'
import { useLoad } from '../useAction'
import { Badge } from './Badge'
import { Card } from './Card'
import { ChoiceFilter } from './ChoiceFilter'
import { Checkbox, Field } from './Field'
import { FilterRow } from './Filters'
import { Form } from './Form'
import { Heading } from './Heading'
import { Select } from './Select'
import { VodSource } from './VodSource'

interface Cost {
  searches: number
  refreshes: number
  perCountry: number
  titles: number
}

interface Choice {
  enabled: boolean
  /** Pusto: ten sam kraj co przy VOD. */
  countries: string[]
  months: number
  movieLimit: number
  seriesLimit: number
}

interface State extends Choice {
  tmdb: boolean
  vodCountry: string
  allCountries: string[]
  platforms: { id: string; name: string; enabled: boolean }[]
  found: { movies: number; series: number; searchedAt: string | null; waiting: number }
  cost: Cost
}

const path = '/api/admin/premieres'
const maxCountries = 10

/** Wyszukiwanie premier: co portal sam znajduje, jak daleko w przód i ile to kosztuje pytań. */
export function PremiereCard() {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<State>(path)
  const [changed, setChanged] = useState<Choice & { platforms: string[] }>()
  const [cost, setCost] = useState<Cost>()
  const [saved, setSaved] = useState(false)
  const asked = useRef(0)
  const saving = JSON.stringify(changed)

  // Koszt widać przed zapisem. Liczy się ostatnie pytanie, a nie ostatnia odpowiedź.
  useEffect(() => {
    if (!changed) return
    const now = ++asked.current
    const timer = setTimeout(() => {
      api<Cost>('POST', `${path}/cost`, changed).then(
        (next) => now === asked.current && setCost(next),
        () => now === asked.current && setCost(undefined), // O złej wartości powie zapis.
      )
    }, 300)
    return () => clearTimeout(timer)
  }, [saving])

  if (!data) return alert || null
  const { enabled, countries, months, movieLimit, seriesLimit } = data
  const choice = changed ?? { enabled, countries, months, movieLimit, seriesLimit, platforms: data.platforms.filter((platform) => platform.enabled).map(({ id }) => id) }
  const change = (next: Partial<typeof choice>) => {
    setSaved(false)
    setChanged({ ...choice, ...next })
  }
  const number = (value: number) => value.toLocaleString(i18n.language)
  const shown = changed ? cost : data.cost
  const home = countryName(data.vodCountry, i18n.language)
  const limit = (name: 'movieLimit' | 'seriesLimit') => (
    <Field label={t(`premieres.${name}`)} type="number" min={0} max={100} required value={choice[name]} onChange={(event) => change({ [name]: event.target.valueAsNumber || 0 })} />
  )
  return (
    <Card>
      <Heading level={3} text={t('premieres.title')}>
        <Badge tone={data.enabled && data.tmdb ? 'good' : 'neutral'}>{t(data.enabled && data.tmdb ? 'audit.on' : 'audit.off')}</Badge>
      </Heading>
      <p>{t('premieres.hint')}</p>
      {!data.tmdb && <p>{t('premieres.noTmdb')}</p>}
      <p>
        {t('premieres.found', { movies: number(data.found.movies), series: number(data.found.series) })}{' '}
        {data.found.searchedAt && t('premieres.searchedAt', { date: formatDate(data.found.searchedAt, i18n.language) })}{' '}
        {data.tmdb && data.enabled && data.found.waiting > 0 && t('premieres.waiting', { count: data.found.waiting })}
      </p>
      <Form
        submit={t('premieres.save')}
        action={async () => {
          await api('PUT', path, choice)
          await reload()
          setChanged(undefined)
          setSaved(true)
        }}
      >
        <Checkbox label={t('premieres.enabled')} checked={choice.enabled} onChange={() => change({ enabled: !choice.enabled })} />
        <FilterRow>
          <ChoiceFilter
            label={t('premieres.countries')}
            empty={t('premieres.sameCountry', { country: home })}
            options={data.allCountries.map((value) => ({ value, label: countryName(value, i18n.language) })).sort((a, b) => a.label.localeCompare(b.label, i18n.language))}
            chosen={{ values: choice.countries, all: false, without: [] }}
            onChange={({ values }) => values.length <= maxCountries && change({ countries: values })}
          />
          <ChoiceFilter
            label={t('premieres.platforms')}
            empty={t('premieres.noPlatforms')}
            options={data.platforms.map(({ id, name }) => ({ value: id, label: name }))}
            chosen={{ values: choice.platforms, all: false, without: [] }}
            onChange={({ values }) => change({ platforms: values })}
          />
          <Select label={t('premieres.months')} value={choice.months} options={[1, 2, 3, 6, 9, 12].map((value) => ({ value: String(value), label: t('premieres.monthCount', { count: value }) }))} onChange={(event) => change({ months: Number(event.target.value) })} />
          {limit('movieLimit')}
          {limit('seriesLimit')}
        </FilterRow>
        <p>{t('premieres.countriesHint', { country: home, max: maxCountries })}</p>
        <p>{t('premieres.platformsHint')}</p>
        <p role="status">
          {shown && (
            <>
              {t('premieres.cost', { searches: number(shown.searches), refreshes: number(shown.refreshes), titles: number(shown.titles) })} {t('premieres.perCountry', { count: shown.perCountry, number: number(shown.perCountry) })}
            </>
          )}
        </p>
        {saved && <p role="status">{t('premieres.saved')}</p>}
      </Form>
      <p>{t('premieres.offKeeps')}</p>
      <VodSource />
    </Card>
  )
}
