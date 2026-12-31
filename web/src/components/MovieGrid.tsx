import type { Score } from '../ratings'
import { MovieCard, type MovieTile } from './MovieCard'
import styles from './MovieGrid.module.css'
import { Pages } from './Pages'
import { VodSource } from './VodSource'

export interface MovieList {
  total: number
  page: number
  pageSize: number
  movies: MovieTile[]
  /** W kolejności tytułów. Jest tylko wtedy, gdy wybrano źródła ocen. */
  scores?: Score[]
}

/** Siatka filmów ze stronami. */
export function MovieGrid({ list, onPage, onChanged }: { list: MovieList; onPage: (page: number) => void; onChanged?: () => Promise<void> }) {
  return (
    <>
      <ul className={styles.grid}>
        {list.movies.map((movie) => (
          <li key={movie.mediaId}>
            <MovieCard movie={movie} onChanged={onChanged} />
          </li>
        ))}
      </ul>
      {list.movies.some((movie) => movie.onVod) && <VodSource />}
      <Pages list={list} onPage={onPage} />
    </>
  )
}
