import { useTranslation } from 'react-i18next'
import { AddToList } from '../../components/AddToList'
import { AskTitle } from '../../components/AskTitle'
import buttons from '../../components/Button.module.css'
import { Cover } from '../../components/Cover'
import { Heading } from '../../components/Heading'
import { KindAndYear, MatchReason, MovieLink, MovieNote, TileRatings, type MovieTile } from '../../components/MovieCard'
import { Pages } from '../../components/Pages'
import { QualityStrip } from '../../components/Quality'
import { SelectMovie } from '../../components/RefreshBar'
import { VodSource } from '../../components/VodSource'
import { WatchButton } from '../../components/WatchButton'
import { genreNames } from '../../genres'
import type { CatalogView } from '..'
import styles from './Catalog.module.css'

/** Gatunki z boku i filmy w wierszach, jak w kartotece. */
export function Catalog(view: CatalogView) {
  const { list } = view
  return (
    <div className={view.genres.length > 0 ? styles.split : styles.whole}>
      {view.genres.length > 0 && <Genres {...view} />}
      <div className={styles.content}>
        <Heading level={2} text={view.title} />
        {view.filters}
        {view.status}
        {list && list.movies.length > 0 && (
          <ul className={styles.rows}>
            {list.movies.map((movie) => (
              <Row key={movie.mediaId} movie={movie} onChanged={view.onChanged} />
            ))}
          </ul>
        )}
        {list?.movies.some((movie) => movie.onVod) && <VodSource />}
        {list && <Pages list={list} onPage={view.onPage} />}
      </div>
    </div>
  )
}

function Genres({ genres, chosenGenres, onGenre }: CatalogView) {
  const { t } = useTranslation()
  return (
    <div role="group" aria-label={t('movie.genres')} className={styles.genres}>
      {[{ key: '', name: t('catalog.allGenres'), count: undefined }, ...genres].map(({ key, name, count }) => (
        <button key={key} type="button" aria-pressed={key === '' ? chosenGenres.length === 0 : chosenGenres.includes(key)} onClick={() => onGenre(key)}>
          {name} <span>{count}</span>
        </button>
      ))}
    </div>
  )
}

function Row({ movie, onChanged }: { movie: MovieTile; onChanged: () => Promise<void> }) {
  const { t } = useTranslation()
  return (
    <li>
      <MovieLink movie={movie} className={styles.film}>
        <Cover url={movie.coverUrl} />
        <span className={styles.titles}>
          <b>{movie.title}</b>
          {movie.originalTitle !== movie.title && <span>{movie.originalTitle}</span>}
        </span>
        <span>{genreNames(t, movie).join(', ')}</span>
        <span className={styles.facts}>
          <KindAndYear movie={movie} />
          <TileRatings movie={movie} />
        </span>
        <QualityStrip movie={movie} />
      </MovieLink>
      <div className={styles.side}>
        <MatchReason movie={movie} />
        <MovieNote movie={movie} />
        <AskTitle mediaId={movie.mediaId} title={movie.title} state={movie} />
        <span className={buttons.pair}>
            <WatchButton mediaId={movie.mediaId} title={movie.title} saved={movie.saved} onChanged={onChanged} />
            {!movie.isHidden && <AddToList small mediaId={movie.mediaId} title={movie.title} />}
          </span>
        <SelectMovie mediaId={movie.mediaId} title={movie.title} />
      </div>
    </li>
  )
}
