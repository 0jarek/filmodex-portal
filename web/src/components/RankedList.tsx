import { useTranslation } from 'react-i18next'
import type { Score } from '../ratings'
import { AddToList } from './AddToList'
import { AskTitle } from './AskTitle'
import buttons from './Button.module.css'
import { Cover } from './Cover'
import { MovieLink, MovieNote } from './MovieCard'
import type { MovieList } from './MovieGrid'
import { Pages } from './Pages'
import { QualityStrip } from './Quality'
import styles from './RankedList.module.css'
import { SourceScore } from './SourceSign'
import { VodSource } from './VodSource'
import { WatchButton } from './WatchButton'

export type Ranked = MovieList & { scores: Score[] }

/** Tytuły z miejscem, wynikiem i ocenami, z których wynik powstał. */
export function RankedList({ list, onPage, onChanged }: { list: Ranked; onPage: (page: number) => void; onChanged: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const first = (list.page - 1) * list.pageSize + 1
  return (
    <>
      <ol className={styles.list} start={first}>
        {list.movies.map((movie, index) => {
          const { score, ratings } = list.scores[index]
          return (
            <li key={movie.mediaId}>
              <span className={styles.place} aria-hidden="true">
                {(first + index).toLocaleString(i18n.language)}
              </span>
              <MovieLink movie={movie} className={styles.title}>
                <Cover url={movie.coverUrl} />
                <span>
                  <b>{movie.title}</b>
                  <span>{movie.year}</span>
                </span>
              </MovieLink>
              <div className={styles.score}>
                <span className={styles.label}>{t('ranking.score')}</span>
                <b>{score?.toLocaleString(i18n.language, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}</b>
              </div>
              <ul className={styles.used}>
                {ratings.map((rating) => (
                  <li key={rating.source}>
                    <SourceScore rating={rating} even votes />
                  </li>
                ))}
              </ul>
              <div className={styles.actions}>
                <QualityStrip movie={movie} />
                <MovieNote movie={movie} />
                <AskTitle mediaId={movie.mediaId} title={movie.title} state={movie} />
                <span className={buttons.pair}>
            <WatchButton mediaId={movie.mediaId} title={movie.title} saved={movie.saved} onChanged={onChanged} />
            {!movie.isHidden && <AddToList small mediaId={movie.mediaId} title={movie.title} />}
          </span>
              </div>
            </li>
          )
        })}
      </ol>
      {list.movies.some((movie) => movie.onVod) && <VodSource />}
      <Pages list={list} onPage={onPage} />
    </>
  )
}
