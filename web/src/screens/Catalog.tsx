import { useTranslation } from 'react-i18next'
import { Actions } from '../components/Actions'
import { Empty } from '../components/Empty'
import { ActiveFilters, announcedUsually, Filters, filterNames, type FilterOptions, type FilterValues, type Kind } from '../components/Filters'
import { MySearches, SaveSearch } from '../components/MySearches'
import { KindTabs } from '../components/KindTabs'
import type { MovieList } from '../components/MovieGrid'
import { RatingCredits } from '../components/RatingCredits'
import { useRefresh } from '../components/RefreshBar'
import { Rescue } from '../components/Rescue'
import { SearchNote } from '../components/SearchNote'
import { genreName } from '../genres'
import { useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import { useSkin } from '../useSkin'

/** Dane i logika katalogu filmów, seriali i wspólnych wyników wyszukiwania. Układ jest w skórce. */
export function Catalog({ screen, canRefresh }: { screen: Kind; canRefresh: boolean }) {
  const { t, i18n } = useTranslation()
  const { Catalog: View } = useSkin()
  const { type, phrase, ...filters } = useCatalogFilters()
  const kind = screen !== 'all' ? screen : type === 'movie' || type === 'series' ? type : 'all'
  // Lista, liczniki i odświeżanie wszystkich pasujących dostają dokładnie ten sam filtr.
  const announced = announcedUsually(filters.values, phrase)
  const query = `${filters.query(i18n.language)}&type=${kind}${announced || filters.values.announcements.length > 0 ? '' : '&announcements=hide'}`
  const { data, reload, alert } = useLoad<MovieList>(`/api/movies?${query}`, true)
  const list = data && { ...data, movies: data.movies.map((movie, index) => ({ ...movie, ...(screen === 'all' && { labelled: true }), chosen: data.scores?.[index].ratings })) }
  const marks = data?.scores?.flatMap((score) => score.ratings) ?? []
  const refresh = useRefresh(canRefresh, query, list)
  const options = useLoad<FilterOptions>(`/api/movies/filters?${query}${screen === 'all' ? '&types=true' : ''}`, true)
  const genres = (options.data?.genres ?? [])
    .map((genre) => ({ ...genre, name: genreName(t, genre.key, genre.name) }))
    .sort((a, b) => a.name.localeCompare(b.name, i18n.language))
  const chosen = filters.values.genre
  const empty = filters.active ? 'catalog.nothingFound' : 'catalog.empty'

  return refresh.wrap(
    <>
    <View
      kind={kind}
      title={t(`catalog.titles.${screen}`)}
      start={screen !== 'all' && !filters.active && filters.page === 1}
      filters={
        <>
          {phrase && <SearchNote phrase={phrase} />}
          {screen === 'all' && !filters.active && filters.page === 1 && <MySearches />}
          {screen === 'all' && <KindTabs kind={kind} counts={options.data?.types ?? undefined} onKind={filters.toKind} />}
          <Filters kind={kind} values={filters.values} options={options.data} genres={genres} total={data?.total} announced={announced} onChange={filters.change} />
          {/* Zły adres opisuje już błąd listy. */}
          {!alert && options.alert}
        </>
      }
      status={
        <>
          <ActiveFilters values={filters.values} options={options.data} genres={genres} sorted={!!phrase} onChange={filters.change} />
          {alert || (data?.total === 0 && <Empty picture={filters.active ? 'nothing' : 'empty'} text={t(empty)}>{(filters.active || !announced) && <Rescue query={query} onChange={filters.change} />}</Empty>)}
          {/* W jednym wierszu, żeby nie odsuwać wyników. Otwarty formularz zajmuje cały następny. */}
          <Actions>
            {!alert && data && data.total > 0 && <p role="status">{t('catalog.count', { count: data.total })}</p>}
            {filters.active && <SaveSearch query={filters.link(kind)} phrase={phrase ?? filters.values.q.at(-1) ?? ''} />}
            {refresh.bar}
          </Actions>
        </>
      }
      list={list}
      onPage={filters.toPage}
      onChanged={reload}
      genres={genres}
      chosenGenres={chosen}
      onGenre={(genre) => filters.change({ genre: genre === '' ? [] : chosen.includes(genre) ? chosen.filter((key) => key !== genre) : [...chosen, genre] })}
    />
    <RatingCredits imdb={marks.some((mark) => mark.source === 'imdb')} mdblist={marks.some((mark) => mark.origin === 'mdblist')} />
    </>,
  )
}

/** Rodzaj jest w adresie tylko na ekranie wyników i nie jest filtrem, bo wybiera się go osobno. */
function useCatalogFilters() {
  const all = useFilters([...filterNames, 'type', 'phrase'] as const)
  const { type, phrase, ...values } = all.values
  return {
    type: type.at(-1),
    /** To, co ktoś wpisał, zanim portal zamienił to na filtry. */
    phrase: phrase.at(-1),
    values,
    page: all.page,
    active: Object.values(values).some((list) => list.length > 0),
    // Bez ostatniego filtra fraza nic już nie opisuje.
    change: (next: Partial<FilterValues>) => all.change({ ...next, ...(Object.values({ ...values, ...next }).every((list) => list.length === 0) && { phrase: [] }) }),
    toPage: all.toPage,
    toKind: (kind: Kind) => all.change({ type: kind === 'all' ? [] : [kind], ...(kind === 'movie' && { state: [] }) }),
    query: (language: string) => all.query(language, ['type', 'phrase']),
    /** Adres tych samych wyników na wspólnym ekranie, do zapisania. */
    link: (kind: Kind) => new URLSearchParams([...Object.entries({ ...values, phrase, type: kind === 'all' ? [] : [kind] })].flatMap(([name, list]) => list.map((value) => [name, value]))).toString(),
  }
}
