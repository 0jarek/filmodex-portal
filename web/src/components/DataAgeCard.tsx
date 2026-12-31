import { useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { useLoad } from '../useAction'
import { Card } from './Card'
import { Field } from './Field'
import { FilterRow } from './Filters'
import { Form } from './Form'
import { Heading } from './Heading'

interface Cost {
  tmdb: number
  tvdb: number
}

interface Choice {
  newHours: number
  openDays: number
  oldDays: number
}

const path = '/api/admin/data-age'
const bounds = { newHours: [1, 72], openDays: [3, 60], oldDays: [14, 90] } as const

/** Kiedy portal pyta TMDB i TheTVDB ponownie o ten sam tytuł i ile zapytań to daje. */
export function DataAgeCard() {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<Choice & { cost: Cost }>(path)
  const [changed, setChanged] = useState<Choice>()
  const [cost, setCost] = useState<Cost>()
  const [saved, setSaved] = useState(false)
  const asked = useRef(0)
  const saving = JSON.stringify(changed)

  // Liczba zapytań jest widoczna przed zapisem. Liczy się ostatnie pytanie, a nie ostatnia odpowiedź.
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
  const { newHours, openDays, oldDays } = data
  const choice = changed ?? { newHours, openDays, oldDays }
  const says = (value: Cost) => t('dataAge.perDay', { tmdb: value.tmdb.toLocaleString(i18n.language), tvdb: value.tvdb.toLocaleString(i18n.language) })
  return (
    <Card>
      <Heading level={3} text={t('dataAge.title')} />
      <p>{t('dataAge.hint')}</p>
      <Form
        submit={t('dataAge.save')}
        action={async () => {
          await api('PUT', path, choice)
          await reload()
          setChanged(undefined)
          setCost(undefined)
          setSaved(true)
        }}
      >
        <FilterRow>
          {(Object.keys(bounds) as (keyof Choice)[]).map((name) => (
            <Field
              key={name}
              label={t(`dataAge.${name}`)}
              hint={t('dataAge.bounds', { from: bounds[name][0], to: bounds[name][1] })}
              type="number"
              min={bounds[name][0]}
              max={name === 'openDays' ? Math.min(bounds.openDays[1], choice.oldDays || bounds.openDays[1]) : bounds[name][1]}
              required
              value={choice[name] || ''}
              onChange={(event) => {
                setSaved(false)
                setChanged({ ...choice, [name]: event.target.valueAsNumber || 0 })
              }}
            />
          ))}
        </FilterRow>
        <p role="status">
          {t('dataAge.now', { cost: says(data.cost) })} {changed && cost && t('dataAge.after', { cost: says(cost) })}
        </p>
        <p>{t('dataAge.extra')}</p>
        {saved && <p role="status">{t('dataAge.saved')}</p>}
      </Form>
    </Card>
  )
}
