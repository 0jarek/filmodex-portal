import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { BarTable } from '../components/BarTable'
import { Empty } from '../components/Empty'
import { Heading } from '../components/Heading'
import { PersonLink, type PersonRef } from '../components/PersonLink'
import { Select } from '../components/Select'
import { countryName, formatDay, formatLength } from '../format'
import { genreName } from '../genres'
import { useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import styles from './Stats.module.css'

interface Counted<T> {
  value: T
  count: number
}
interface StatEvent {
  mediaId: string
  title: string
  type: 'movie' | 'series'
  at: string
}
interface Compared {
  count: number
  mine: number
  other: number
}
interface StatsData {
  year: number | null
  years: number[]
  since: string | null
  undated: { films: number; episodes: number }
  films: number
  series: number
  episodes: number
  minutes: number
  unknownLength: number
  periods: { period: number; films: number; episodes: number; minutes: number }[]
  genres: Counted<string>[]
  countries: Counted<string>[]
  decades: Counted<number>[]
  directors: Counted<PersonRef>[]
  actors: Counted<PersonRef>[]
  ratings: { count: number; average: number; values: Counted<number>[]; tmdb: Compared | null; community: Compared | null } | null
  longest: { mediaId: string; title: string; minutes: number } | null
  first: StatEvent | null
  last: StatEvent | null
}

/** Statystyki zalogowanej osoby. Nikt inny ich nie zobaczy, a portal liczy je przy otwarciu i niczego nie zapisuje. */
export function Stats() {
  const { t, i18n } = useTranslation()
  const { values, change } = useFilters(['year'] as const)
  const now = new Date().getFullYear()
  const chosen = values.year.at(-1) ?? String(now)
  const { data, alert } = useLoad<StatsData>(`/api/stats?${new URLSearchParams({ lang: i18n.language, year: chosen === 'all' ? '' : chosen })}`, true)
  if (!data) return alert || <p role="status">{t('stats.loading')}</p>
  const number = (value: number, digits = 0) => value.toLocaleString(i18n.language, { minimumFractionDigits: digits, maximumFractionDigits: 1 })
  const years = [...new Set([now, ...data.years, ...(chosen === 'all' ? [] : [Number(chosen)])])].sort((a, b) => b - a)
  const nothing = data.films + data.episodes === 0
  const undated = data.undated.films + data.undated.episodes
  const month = (value: number) => new Date(2024, value - 1, 1).toLocaleDateString(i18n.language, { month: 'long' })
  const counted = <T,>(title: string, first: string, rows: Counted<T>[], label: (value: T) => ReactNode, key: (value: T) => string | number, note?: string) => (
    <BarTable title={title} note={note} first={first} heads={[t('stats.titles')]} bars={rows.map(({ value, count }) => ({ key: key(value), label: label(value), size: count, cells: [number(count)] }))} />
  )
  const event = (title: string, row: StatEvent | null) => row && <Tile wide label={title} value={<Link to={`/movies/${row.mediaId}`}>{row.title}</Link>} note={formatDay(row.at, i18n.language)} />
  const compared = (name: string, row: Compared | null) => row && <p>{t('stats.compared', { count: row.count, name, mine: number(row.mine, 1), other: number(row.other, 1) })}</p>

  return (
    <>
      <Heading level={2} text={t('stats.title')}>
        <Link to="/my-history">{t('mine.history')}</Link>
      </Heading>
      <p>{t('stats.private')}</p>
      <div>
        <Select
          label={t('stats.period')}
          value={chosen}
          options={[...years.map((year) => ({ value: String(year), label: year === now ? t('stats.thisYear', { year }) : String(year) })), { value: 'all', label: t('stats.all') }]}
          onChange={(change_) => change({ year: change_.target.value === String(now) ? [] : [change_.target.value] })}
        />
      </div>
      {alert}
      <div className={styles.known}>
        {data.since && <p>{t('stats.since', { day: formatDay(data.since, i18n.language) })}</p>}
        {undated > 0 && <p>{t(data.year === null ? 'stats.undatedAll' : 'stats.undated', { count: undated })}</p>}
        {!nothing && <p>{t('stats.lastOnly')}</p>}
      </div>
      {nothing ? (
        <Empty picture="empty" text={t(data.years.length > 0 || undated > 0 ? 'stats.emptyYear' : 'stats.empty')}>
          {data.years.length + undated === 0 && <Link to="/account#links">{t('mine.howToLink')}</Link>}
        </Empty>
      ) : (
        <>
          <dl className={styles.tiles}>
            <Tile label={t('stats.films')} value={number(data.films)} />
            <Tile label={t('stats.series')} value={number(data.series)} />
            <Tile label={t('stats.episodes')} value={number(data.episodes)} />
            <Tile label={t('stats.time')} value={data.minutes > 0 ? formatLength(data.minutes * 60, i18n.language) : t('files.unknown')} note={data.unknownLength > 0 ? t('stats.unknownLength', { count: data.unknownLength }) : undefined} />
            {data.longest && <Tile wide label={t('stats.longest')} value={<Link to={`/movies/${data.longest.mediaId}`}>{data.longest.title}</Link>} note={t('movie.minutes', { count: data.longest.minutes })} />}
            {event(t(data.year === null ? 'stats.firstEver' : 'stats.first'), data.first)}
            {event(t(data.year === null ? 'stats.lastEver' : 'stats.last'), data.last)}
          </dl>
          <BarTable
            title={t(data.year === null ? 'stats.byYear' : 'stats.byMonth')}
            note={t('stats.byTime')}
            first={t(data.year === null ? 'stats.year' : 'stats.month')}
            heads={[t('stats.films'), t('stats.episodes'), t('stats.time')]}
            bars={data.periods.map((row) => ({ key: row.period, label: data.year === null ? row.period : month(row.period), size: row.minutes, cells: [number(row.films), number(row.episodes), row.minutes > 0 ? formatLength(row.minutes * 60, i18n.language) : '–'] }))}
          />
          <div className={styles.charts}>
            {counted(t('stats.genres'), t('stats.genre'), data.genres, (value) => genreName(t, value, value), String)}
            {counted(t('stats.countries'), t('stats.country'), data.countries, (value) => countryName(value, i18n.language), String)}
            {counted(t('stats.decades'), t('stats.decade'), data.decades, (value) => t('stats.decadeName', { year: value, end: value + 9 }), String)}
            {counted(t('stats.directors'), t('stats.person'), data.directors, (value) => <PersonLink person={value} />, (value) => value.personId ?? value.name, t('stats.twice'))}
            {counted(t('stats.actors'), t('stats.person'), data.actors, (value) => <PersonLink person={value} />, (value) => value.personId ?? value.name, t('stats.twice'))}
            {data.ratings && (
              <div className={styles.ratings}>
                {counted(t('stats.ratings'), t('stats.rating'), data.ratings.values, String, String, t('stats.average', { count: data.ratings.count, average: number(data.ratings.average, 1) }))}
                {compared('TMDB', data.ratings.tmdb)}
                {compared(t('stats.community'), data.ratings.community)}
              </div>
            )}
          </div>
        </>
      )}
    </>
  )
}

/** Na telefonie krótkie liczby stoją po dwie obok siebie, a kafelek z tytułem (wide) zajmuje cały wiersz. */
function Tile({ label, value, note, wide }: { label: string; value: ReactNode; note?: string; wide?: boolean }) {
  return (
    <div className={wide ? styles.wide : undefined}>
      <dt>{label}</dt>
      <dd>
        <b>{value}</b>
        {note && <small>{note}</small>}
      </dd>
    </div>
  )
}
