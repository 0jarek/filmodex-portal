import { useTranslation } from 'react-i18next'
import { GenreChips } from '../../components/GenreChips'
import { Heading } from '../../components/Heading'
import { MovieGrid } from '../../components/MovieGrid'
import type { CatalogView } from '..'
import styles from './Catalog.module.css'

/** Gatunki jako pigułki, a pod nimi siatka plakatów. */
export function Catalog({ title, filters, status, list, onPage, onChanged, genres, chosenGenres, onGenre }: CatalogView) {
  const { t } = useTranslation()
  return (
    <>
      <Heading level={2} text={title} />
      <div className={styles.filters}>{filters}</div>
      {status}
      {list && <MovieGrid list={list} onPage={onPage} onChanged={onChanged} />}
      {genres.length > 0 && (
        <>
          <h3>{t('movie.genres')}</h3>
          <GenreChips genres={genres} chosenGenres={chosenGenres} onGenre={onGenre} />
        </>
      )}
    </>
  )
}
