import { useTranslation } from 'react-i18next'
import styles from './VodSource.module.css'

/** Wymagane podpisy. Muszą być wszędzie tam, gdzie widać oceny z IMDb albo MDBList. Zdanie IMDb ma brzmieć dokładnie tak, dlatego nie ma go w słownikach. */
export function RatingCredits({ imdb, mdblist }: { imdb: boolean; mdblist: boolean }) {
  const { t } = useTranslation()
  if (!imdb && !mdblist) return null
  return (
    <p className={styles.source}>
      {imdb && (
        <span lang="en">
          Information courtesy of IMDb (
          <a href="https://www.imdb.com" target="_blank" rel="noopener noreferrer">
            https://www.imdb.com
          </a>
          ). Used with permission.
        </span>
      )}{' '}
      {mdblist && (
        <a href="https://mdblist.com" target="_blank" rel="noopener noreferrer">
          {t('ratings.viaMdblist')}
        </a>
      )}
    </p>
  )
}
