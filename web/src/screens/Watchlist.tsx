import { useTranslation } from 'react-i18next'
import { Empty } from '../components/Empty'
import { Checkbox } from '../components/Field'
import { AnnouncedFilter, AvailableFilter, FilterRow, SubscribedFilter, type FilterOptions } from '../components/Filters'
import type { MovieList } from '../components/MovieGrid'
import { Select } from '../components/Select'
import { useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import { useSkin } from '../useSkin'

/** Dane i logika listy „Chcę obejrzeć”. Układ ma ten sam co katalog. */
export function Watchlist() {
  const { t, i18n } = useTranslation()
  const { Catalog: View } = useSkin()
  const { values, page, change, toPage, query } = useFilters(['sort', 'type', 'announcements', 'available', 'server', 'subscribed', 'vod'] as const)
  const { data, reload, alert } = useLoad<MovieList>(`/api/watchlist?${query(i18n.language)}`)
  const options = useLoad<FilterOptions>(`/api/movies/filters?lang=${i18n.language}&type=all`, true)
  const narrowed = values.announcements.length > 0 || values.type.length > 0 || values.available.length > 0 || values.server.length > 0 || values.vod.length > 0 || values.subscribed.length > 0 || page > 1
  const checkbox = (name: 'vod') => (
    <Checkbox label={t(`filters.${name}`)} checked={values[name].includes('true')} onChange={() => change({ [name]: values[name].length > 0 ? [] : ['true'] })} />
  )

  return (
    <View
      kind="all"
      title={t('watchlist.title')}
      start={false}
      filters={
        <>
          <p>{t('watchlist.private')}</p>
          <FilterRow>
            <Select
              label={t('filters.sort')}
              value={values.sort.at(-1) ?? ''}
              options={['', 'title', 'newest', 'oldest'].map((value) => ({ value, label: t(`filters.sorts.${value || 'saved'}`) }))}
              onChange={(event) => change({ sort: event.target.value ? [event.target.value] : [] })}
            />
            <Select
              label={t('kinds.choose')}
              value={values.type.at(-1) ?? ''}
              options={['', 'movie', 'series'].map((value) => ({ value, label: t(`kinds.${value || 'all'}`) }))}
              onChange={(event) => change({ type: event.target.value ? [event.target.value] : [] })}
            />
            {/* Te tytuły ktoś zapisał sam, więc zapowiedzi zwykle widać. */}
            <AnnouncedFilter usual values={values} onChange={change} />
            <AvailableFilter servers={options.data?.servers} values={values} onChange={change} />
            {checkbox('vod')}
            <SubscribedFilter ready={options.data?.subscriptions} checked={values.subscribed.includes('true')} onChange={(on) => change({ subscribed: on ? ['true'] : [] })} />
          </FilterRow>
        </>
      }
      status={alert || (data && (data.total > 0 ? <p role="status">{t('catalog.count', { count: data.total })}</p> : <Empty picture={narrowed ? 'nothing' : 'empty'} text={t(narrowed ? 'catalog.nothingFound' : 'watchlist.empty')} />))}
      list={data && { ...data, movies: data.movies.map((movie) => ({ ...movie, labelled: true })) }}
      onPage={toPage}
      onChanged={reload}
      genres={[]}
      chosenGenres={[]}
      onGenre={() => undefined}
    />
  )
}
