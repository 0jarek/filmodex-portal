import { useTranslation } from 'react-i18next'
import styles from './VodSource.module.css'

/** Wymagane podanie źródła z linkiem. Musi być wszędzie tam, gdzie widać dane z TVDB, bo to warunek darmowego klucza. */
export function TvdbSource() {
  const { t } = useTranslation()
  return (
    <p className={styles.source}>
      {t('series.source')}{' '}
      <a href="https://thetvdb.com/" target="_blank" rel="noopener noreferrer">
        TheTVDB.com
      </a>
    </p>
  )
}
