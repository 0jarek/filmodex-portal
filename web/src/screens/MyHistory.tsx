import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Cover } from '../components/Cover'
import { Empty } from '../components/Empty'
import { Checkbox, Field } from '../components/Field'
import { FilterRow } from '../components/Filters'
import { Heading } from '../components/Heading'
import { KindAndYear, MovieLink, type MovieTile } from '../components/MovieCard'
import { MyRating } from '../components/MyRating'
import { Started } from '../components/MyTitle'
import { Pages } from '../components/Pages'
import { Progress } from '../components/Progress'
import { formatDate } from '../format'
import type { TitleHistory } from '../mine'
import { useAction, useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import styles from './MyHistory.module.css'

interface HistoryPage {
  total: number
  page: number
  pageSize: number
  entries: { movie: MovieTile; history: TitleHistory }[]
}

/** „Moja historia”: ostatnio oglądane na górze. Widzi ją tylko jej właściciel. */
export function MyHistory() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { values, change, toPage, active, query } = useFilters(['q', 'started'] as const)
  const { data, reload, alert: loadAlert } = useLoad<HistoryPage>(`/api/history?${query(i18n.language)}`, true)
  const remove = (movie: MovieTile) =>
    run(async () => {
      if (!window.confirm(t('mine.removeConfirm', { title: movie.title }))) return
      await api('PUT', '/api/history', { mediaId: movie.mediaId, watched: false })
      await reload()
    })
  return (
    <>
      <Heading level={2} text={t('mine.history')} />
      <p>
        {t('mine.private')} <Link to="/account">{t('mine.settings')}</Link>
      </p>
      <FilterRow>
        <form
          key={values.q.at(-1) ?? ''}
          className={styles.find}
          onSubmit={(event) => {
            event.preventDefault()
            const phrase = String(new FormData(event.currentTarget).get('q')).trim()
            change({ q: phrase ? [phrase] : [] })
          }}
        >
          <Field label={t('mine.find')} name="q" type="search" defaultValue={values.q.at(-1) ?? ''} maxLength={100} />
          <Button kind="secondary">{t('mine.findButton')}</Button>
        </form>
        <Checkbox label={t('mine.onlyStarted')} checked={values.started.includes('true')} onChange={() => change({ started: values.started.length > 0 ? [] : ['true'] })} />
      </FilterRow>
      {alert || loadAlert}
      {data && (data.total > 0 ? <p role="status">{t('catalog.count', { count: data.total })}</p> : <Empty picture={active ? 'nothing' : 'empty'} text={t(active ? 'mine.nothingFound' : 'mine.empty')} />)}
      {data && data.entries.length > 0 && (
        <ul className={styles.entries}>
          {data.entries.map(({ movie, history }) => (
            <li key={movie.mediaId}>
              <MovieLink movie={movie} className={styles.film}>
                <Cover url={movie.coverUrl} />
                <span>
                  <b>{movie.title}</b>
                  <KindAndYear movie={{ ...movie, labelled: true }} />
                </span>
              </MovieLink>
              <div className={styles.state}>
                <p>
                  {history.watched && <Badge tone="good">{t('mine.watched')}</Badge>} {history.inProgress && <Badge tone="current">{t('mine.inProgress')}</Badge>}{' '}
                  <small>{history.lastAt ? t('mine.lastAt', { date: formatDate(history.lastAt, i18n.language) }) : t('mine.noDate')}</small>
                </p>
                {movie.type === 'series' && history.total !== null && <Progress label={t('mine.episodes')} done={history.episodes} total={history.total} />}
                {movie.type === 'series' && history.total === null && <p>{t('mine.episodesOnly', { count: history.episodes })}</p>}
                {history.percent !== null && <Started percent={history.percent} context={movie.type} />}
                {!movie.isHidden && <MyRating low mediaId={movie.mediaId} title={movie.title} initial={movie.myRating ?? null} />}
              </div>
              <Actions>
                <Button kind="secondary" disabled={busy} aria-label={t('mine.removeTitle', { title: movie.title })} onClick={() => void remove(movie)}>
                  {t('mine.remove')}
                </Button>
              </Actions>
            </li>
          ))}
        </ul>
      )}
      {data && <Pages list={data} onPage={toPage} />}
    </>
  )
}
