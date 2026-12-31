import { useTranslation } from 'react-i18next'
import type { CatalogView } from '../skins'
import styles from './GenreChips.module.css'

/** Gatunki jako przyciski. Można zaznaczyć kilka. */
export function GenreChips({ genres, chosenGenres, onGenre }: Pick<CatalogView, 'genres' | 'chosenGenres' | 'onGenre'>) {
  const { t } = useTranslation()
  if (genres.length === 0) return null
  return (
    <div role="group" aria-label={t('movie.genres')} className={styles.chips}>
      {[{ key: '', name: t('catalog.allGenres') }, ...genres].map(({ key, name }) => (
        <button key={key} type="button" aria-pressed={key === '' ? chosenGenres.length === 0 : chosenGenres.includes(key)} onClick={() => onGenre(key)}>
          {name}
        </button>
      ))}
    </div>
  )
}
