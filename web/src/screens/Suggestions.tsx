import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { Button } from '../components/Button'
import { ChoiceFilter } from '../components/ChoiceFilter'
import { Empty } from '../components/Empty'
import { AvailableFilter, FilterRow, SubscribedFilter, type FilterOptions } from '../components/Filters'
import { Heading } from '../components/Heading'
import { KindTabs } from '../components/KindTabs'
import { MovieCard, type MovieTile } from '../components/MovieCard'
import { Select } from '../components/Select'
import { SuggestionGrid } from '../components/SuggestionCard'
import { TasteStart } from '../components/TasteStart'
import { VodSource } from '../components/VodSource'
import { countryName } from '../format'
import { genreName } from '../genres'
import type { SuggestionPage } from '../suggestions'
import { useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import styles from './Suggestions.module.css'

const runtimes = ['60', '90', '120', '150', '180']

/** „Co obejrzeć”: podpowiedzi dla jednej osoby, każda z powodem. Osobno filmy i seriale. */
export function Suggestions() {
  const { t, i18n } = useTranslation()
  const { values, change, query } = useFilters(['type', 'genre', 'country', 'from', 'to', 'runtime', 'available', 'server', 'subscribed'] as const)
  const kind = values.type.at(-1) === 'series' ? 'series' : 'movie'
  const { data, reload, alert } = useLoad<SuggestionPage>(`/api/suggestions?${query(i18n.language)}${values.type.length === 0 ? '&type=movie' : ''}`, true)
  const options = useLoad<FilterOptions>(`/api/movies/filters?lang=${i18n.language}&type=${kind}`, true)
  const [starting, setStarting] = useState(false)
  if (!data) return alert || null
  if (data.state === 'off')
    return (
      <>
        <Heading level={2} text={t('suggestions.title')} />
        <Empty picture="nothing" title={t('suggestions.offTitle')} text={t('suggestions.offText')}>
          <Link to="/account#suggestions">{t('suggestions.openSettings')}</Link>
        </Empty>
      </>
    )

  const narrowed = Object.entries(values).some(([name, list]) => name !== 'type' && list.length > 0)
  const { here = [], outside = [], best = [], fresh = [] } = data
  const years = (options.data?.years ?? []).map(String)
  const select = (name: 'from' | 'to' | 'runtime', items: string[], label = (value: string) => value) => (
    <Select
      label={t(`filters.${name}`)}
      value={values[name].at(-1) ?? ''}
      options={[{ value: '', label: t('filters.any') }, ...items.map((value) => ({ value, label: label(value) }))]}
      onChange={(event) => change({ [name]: event.target.value ? [event.target.value] : [] })}
    />
  )
  const choice = (name: 'genre' | 'country', items: { value: string; label: string }[]) => (
    <ChoiceFilter label={t(`filters.${name}`)} options={items.sort((a, b) => a.label.localeCompare(b.label, i18n.language))} chosen={{ values: values[name], all: false, without: [] }} onChange={(next) => change({ [name]: next.values })} />
  )
  const done = async () => {
    await reload()
    setStarting(false)
  }

  return (
    <>
      <Heading level={2} text={t('suggestions.title')} />
      <p>
        {t('suggestions.private')} <Link to="/account#suggestions">{t('suggestions.settings')}</Link>
      </p>
      <KindTabs kind={kind} kinds={['movie', 'series']} onKind={(next) => change({ type: next === 'series' ? ['series'] : [] })} />
      {data.state !== 'new' && (
        <FilterRow>
          {choice('genre', (options.data?.genres ?? []).map((genre) => ({ value: genre.key, label: genreName(t, genre.key, genre.name) })))}
          {choice('country', (options.data?.countries ?? []).map(({ code }) => ({ value: code, label: countryName(code, i18n.language) })))}
          {select('from', years)}
          {select('to', years)}
          {select('runtime', runtimes, (value) => t('filters.atMost', { value }))}
          <AvailableFilter servers={options.data?.servers} values={values} onChange={change} />
          <SubscribedFilter ready={options.data?.subscriptions} checked={values.subscribed.includes('true')} onChange={(on) => change({ subscribed: on ? ['true'] : [] })} />
        </FilterRow>
      )}
      {alert}
      {data.state === 'new' && (
        <>
          <p role="status">{t('suggestions.new')}</p>
          <TasteStart key={kind} onDone={done} />
          <Plain title={t('suggestions.best')} movies={best} />
          <Plain title={t('suggestions.fresh')} movies={fresh} />
        </>
      )}
      {data.state !== 'new' && (
        <>
          {data.state === 'few' && <p role="status">{t('suggestions.few')}</p>}
          {here.length === 0 && outside.length === 0 && best.length === 0 && (
            <Empty picture="nothing" text={t(narrowed ? 'suggestions.nothingFound' : 'suggestions.nothingYet')}>
              {narrowed && (
                <Button kind="secondary" onClick={() => change({ genre: [], country: [], from: [], to: [], runtime: [], available: [], server: [], subscribed: [] })}>
                  {t('filters.clear')}
                </Button>
              )}
            </Empty>
          )}
          {here.length > 0 && (
            <section aria-label={t('suggestions.here')} className={styles.group}>
              <Heading level={3} text={t('suggestions.here')} />
              <SuggestionGrid items={here} />
            </section>
          )}
          {outside.length > 0 && (
            <section aria-label={t('suggestions.outside')} className={styles.group}>
              <Heading level={3} text={t('suggestions.outside')} />
              <p>{t('suggestions.outsideText')}</p>
              <SuggestionGrid items={outside} />
            </section>
          )}
          <Plain title={t('suggestions.best')} movies={best} />
          {[...[...here, ...outside].map(({ movie }) => movie), ...best].some(({ onVod }) => onVod) && <VodSource />}
          {starting || data.state === 'few' ? (
            <TasteStart onDone={done} />
          ) : (
            <div>
              <Button kind="secondary" onClick={() => setStarting(true)}>
                {t('suggestions.start.open')}
              </Button>
            </div>
          )}
        </>
      )}
    </>
  )
}

/** Zwykła lista z własną nazwą: to nie są podpowiedzi. */
function Plain({ title, movies }: { title: string; movies: MovieTile[] }) {
  if (movies.length === 0) return null
  return (
    <section aria-label={title} className={styles.group}>
      <Heading level={3} text={title} />
      <ul className={styles.plain}>
        {movies.map((movie) => (
          <li key={movie.mediaId}>
            <MovieCard movie={movie} />
          </li>
        ))}
      </ul>
    </section>
  )
}
