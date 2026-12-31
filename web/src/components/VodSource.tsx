import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import styles from './VodSource.module.css'

/** Wymagany podpis. Musi być wszędzie tam, gdzie widać dane o serwisach VOD, inaczej TMDB może odebrać dostęp. */
export function VodSource() {
  const { t } = useTranslation()
  return (
    <p className={styles.source}>
      <span>{t('vod.source')}</span> · <Link to="/about">{t('about.title')}</Link>
    </p>
  )
}
