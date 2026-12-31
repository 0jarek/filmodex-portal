import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { formatDuration } from '../format'
import { Field } from './Field'
import styles from './ScanFields.module.css'
import { Select } from './Select'
import type { Service } from './SourceCard'

const scanModes = ['normal', 'slow', 'very_slow', 'later'] as const
export type ScanMode = (typeof scanModes)[number]

interface Props {
  /** Bez wartości wybór dotyczy obu usług. */
  service?: Service
  mode?: ScanMode
  dailyLimit?: number | null
  hourFrom?: number | null
  hourTo?: number | null
  /** Przybliżony czas w sekundach dla każdego sposobu, gdy znana jest liczba tytułów. */
  estimates?: Partial<Record<ScanMode, number>>
}

/** Wybór z formularza w postaci, której oczekuje API. Godziny liczą się w strefie przeglądarki. */
export function scanOptions(form: FormData) {
  const number = (name: string) => (form.get(name) ? Number(form.get(name)) : null)
  return {
    mode: form.get('mode'),
    dailyLimit: number('dailyLimit'),
    hourFrom: number('hourFrom'),
    hourTo: number('hourTo'),
    timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
  }
}

/** Sposób pobierania dużej paczki tytułów z TMDB lub TVDB. */
export function ScanFields({ service, mode = 'normal', dailyLimit, hourFrom, hourTo, estimates }: Props) {
  const { t, i18n } = useTranslation()
  const [chosen, setChosen] = useState(mode)
  const hours = [{ value: '', label: t('scan.anyHour') }, ...Array.from({ length: 24 }, (_, hour) => ({ value: String(hour), label: `${hour}:00` }))]
  return (
    <>
      <fieldset className={styles.modes}>
        <legend>{t('scan.mode', { service: service?.toUpperCase() ?? t('scan.bothServices') })}</legend>
        {scanModes.map((item) => (
          <label key={item}>
            <input type="radio" name="mode" value={item} checked={chosen === item} onChange={() => setChosen(item)} />
            <span>
              <b>{t(`scan.modes.${item}`)}</b>
              <small>
                {t(`scan.modeHints.${item}`)}
                {!!estimates?.[item] && ` ${t('scan.atLeast', { time: formatDuration(estimates[item], i18n.language) })}`}
              </small>
            </span>
          </label>
        ))}
      </fieldset>
      <p>
        {t('scan.limit', { context: service })}{' '}
        <a href={service === 'tvdb' ? 'https://thetvdb.github.io/v4-api/' : 'https://developer.themoviedb.org/docs/rate-limiting'} target="_blank" rel="noopener noreferrer">
          {t('scan.limitLink', { context: service })}
        </a>
      </p>
      {chosen !== 'later' && (
        <details className={styles.more} open={dailyLimit != null || hourFrom != null}>
          <summary>{t('scan.more')}</summary>
          <Field label={t('scan.dailyLimit')} name="dailyLimit" type="number" min={1} max={1000000} defaultValue={dailyLimit ?? ''} />
          <Select label={t('scan.hourFrom')} name="hourFrom" defaultValue={hourFrom ?? ''} options={hours} />
          <Select label={t('scan.hourTo')} name="hourTo" defaultValue={hourTo ?? ''} options={hours} />
        </details>
      )}
    </>
  )
}
