import { useEffect } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { ChoiceFilter } from '../components/ChoiceFilter'
import { Empty } from '../components/Empty'
import { ActiveFilters, announcedUsually, FilterRow, Filters, filterNames, type FilterOptions, type FilterValues } from '../components/Filters'
import { Heading } from '../components/Heading'
import { KindTabs } from '../components/KindTabs'
import { SaveSearch } from '../components/MySearches'
import { RankedList, type Ranked } from '../components/RankedList'
import { RatingCredits } from '../components/RatingCredits'
import { Rescue } from '../components/Rescue'
import { Select } from '../components/Select'
import { genreName } from '../genres'
import { SourceSign } from '../components/SourceSign'
import { sourceName, type RankingChoice } from '../ratings'
import { useAction, useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import styles from './Ranking.module.css'

const votes = [1, 3, 10, 100, 1000, 10000, 100000]

/** Najlepsze tytuły według wybranych ocen. Wybór źródeł pamięta konto, a adres pokazuje dokładnie to samo każdemu, kto go otworzy. */
export function Ranking({ name }: { name: string }) {
  const { data, alert } = useLoad<RankingChoice>('/api/ranking')
  return data ? <Titles name={name} choice={data} /> : alert || null
}

function Titles({ name, choice }: { name: string; choice: RankingChoice }) {
  const { t, i18n } = useTranslation()
  const { run, alert: saveAlert } = useAction()
  const all = useFilters([...filterNames, 'type', 'minVotes'] as const)
  // Sortowanie i ocena „od” według źródła należą do katalogu.
  const { type, by: inAddress, byFrom: _from, sort: _sort, minVotes: least, ...rest } = all.values
  const kind = type.at(-1) === 'series' ? 'series' : 'movie'
  const by = inAddress.length > 0 ? inAddress : choice.by
  const usual = by.length === 1 && by[0] === 'community' ? choice.communityVotes : 0
  const minVotes = Number(least.at(-1) ?? (inAddress.length > 0 ? usual : (choice.minVotes ?? usual))) || 0
  const values: FilterValues = { ...rest, by: [], byFrom: [], sort: [] }
  // Link skopiowany z paska adresu ma pokazać każdemu ten sam ranking, a nie jego własny wybór.
  useEffect(() => {
    if (inAddress.length === 0) all.change({ by, minVotes: [String(minVotes)] }, true)
  }, [inAddress.length])
  const active = Object.values(rest).some((list) => list.length > 0)

  const pairs = Object.entries(rest).flatMap(([filter, list]) => list.map((value) => [filter, value]))
  const chosen = [...by.map((source) => ['by', source]), ['minVotes', String(minVotes)], ['type', kind], ['ranking', 'true']]
  const announced = announcedUsually(values)
  const query = new URLSearchParams([['lang', i18n.language], ['page', String(all.page)], ...pairs, ...(announced || rest.announcements.length > 0 ? [] : [['announcements', 'hide']]), ...chosen]).toString()
  const { data, reload, alert } = useLoad<Ranked>(`/api/movies?${query}`, true)
  const options = useLoad<FilterOptions>(`/api/movies/filters?${query}`, true)
  const genres = (options.data?.genres ?? []).map((genre) => ({ ...genre, name: genreName(t, genre.key, genre.name) })).sort((a, b) => a.name.localeCompare(b.name, i18n.language))

  const number = (value: number) => value.toLocaleString(i18n.language)
  const choose = (sources: string[], next?: number) => {
    // Bez żadnego źródła nie ma rankingu, więc ostatniego nie da się odznaczyć.
    if (sources.length === 0) return
    all.change({ by: sources, minVotes: next === undefined ? [] : [String(next)] })
    void run(() => api('PUT', '/api/ranking', { by: sources, minVotes: next ?? null }))
  }
  // Zdjęcie filtrów nie zmienia źródła ani kolejności, a najmniejszej liczby głosów dotyczy tylko podpowiedź przy pustym wyniku.
  const change = ({ by: _by, byFrom: _byFrom, sort: _order, ...next }: Partial<FilterValues> & { minVotes?: string[] }) => all.change({ ...next, ...(next.minVotes && { minVotes: ['0'] }) })
  const known = choice.sources.map((item) => item.source)
  const used = by.map((source) => choice.sources.find((item) => item.source === source) ?? { source, movie: 0, series: 0, fromMdblist: { movie: false, series: false } })
  const names = new Intl.ListFormat(i18n.language, { type: 'conjunction' }).format(by.map((source) => sourceName(t, source)))
  const noVotes = !active && by.length === 1 && by[0] === 'community'

  return (
    <>
      <Heading level={2} text={t('ranking.title')} />
      <KindTabs kind={kind} kinds={['movie', 'series']} onKind={(next) => all.change({ type: next === 'series' ? ['series'] : [], ...(next === 'movie' && { state: [] }) })} />
      <FilterRow>
        <ChoiceFilter
          label={t('ranking.by')}
          options={[...known, ...by.filter((source) => !known.includes(source))].map((value) => ({ value, label: sourceName(t, value), picture: <SourceSign source={value} slot /> }))}
          chosen={{ values: by, all: false, without: [] }}
          onChange={(next) => choose(next.values)}
        />
        <Select
          label={t('ranking.minVotes')}
          value={String(minVotes)}
          options={[...new Set([0, ...votes, minVotes])].sort((a, b) => a - b).map((value) => ({ value: String(value), label: value === 0 ? t('filters.any') : number(value) }))}
          onChange={(event) => choose(by, Number(event.target.value))}
        />
      </FilterRow>
      {saveAlert}
      <div className={styles.about}>
        <p>{t(by.length > 1 ? 'ranking.average' : 'ranking.single', { app: name, names })}</p>
        <p>{used.map((item) => t('ranking.known', { source: sourceName(t, item.source), known: number(item[kind]), total: number(choice.total[kind]) })).join(' · ')}</p>
        {used.some((item) => item.fromMdblist[kind]) && <p>{t('ranking.incomplete')}</p>}
      </div>
      <Filters ranked announced={announced} kind={kind} values={values} options={options.data} genres={genres} total={data?.total} onChange={change} />
      {!alert && options.alert}
      <ActiveFilters values={values} options={options.data} genres={genres} sorted={false} onChange={change} />
      {alert ||
        (data?.total === 0 &&
          (noVotes ? (
            <Empty picture="nothing" title={t('ranking.emptyCommunity')} text={t('ranking.emptyCommunityText', { count: minVotes })} />
          ) : (
            <Empty picture="nothing" text={t('ranking.empty')}>
              <Rescue query={query} onChange={change} />
            </Empty>
          )))}
      <Actions>
        {!alert && data && data.total > 0 && <p role="status">{t('catalog.count', { count: data.total })}</p>}
        <SaveSearch query={new URLSearchParams([...pairs, ...chosen]).toString()} phrase={`${t('ranking.title')}: ${names}`} />
      </Actions>
      {!alert && data && data.scores && data.total > 0 && <RankedList list={data} onPage={all.toPage} onChanged={reload} />}
      <RatingCredits imdb={by.includes('imdb')} mdblist={used.some((item) => item.fromMdblist[kind])} />
    </>
  )
}
