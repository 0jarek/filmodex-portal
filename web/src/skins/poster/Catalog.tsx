import { useTranslation } from 'react-i18next'
import { GenreChips } from '../../components/GenreChips'
import { MovieGrid } from '../../components/MovieGrid'
import type { CatalogView } from '..'
import styles from './Catalog.module.css'

/** Wielkie hasło na kolorowym pasie i ściana plakatów, która na niego zachodzi. */
export function Catalog({ title, start, filters, status, list, onPage, onChanged, genres, chosenGenres, onGenre, kind }: CatalogView) {
  const { t } = useTranslation()
  const chosen = chosenGenres.length === 1 && genres.find((item) => item.key === chosenGenres[0])?.name
  return (
    <>
      <div className={styles.lead}>
        <h2>{start ? t('catalog.lead', { context: kind }) : chosen || title}</h2>
        {filters}
        {status}
      </div>
      <div className={styles.wall}>{list && <MovieGrid list={list} onPage={onPage} onChanged={onChanged} />}</div>
      <GenreChips genres={genres} chosenGenres={chosenGenres} onGenre={onGenre} />
    </>
  )
}
