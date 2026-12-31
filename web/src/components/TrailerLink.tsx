import { useTranslation } from 'react-i18next'
import buttons from './Button.module.css'
import styles from './TrailerLink.module.css'
import { languageName } from '../format'

export interface Trailer {
  service: 'youtube' | 'vimeo'
  url: string
  language: string
}

const services = { youtube: 'YouTube', vimeo: 'Vimeo' }

/** Zwykły link. Portal niczego z tego serwisu nie wczytuje, dopóki ktoś nie kliknie. */
export function TrailerLink({ trailer }: { trailer: Trailer }) {
  const { t, i18n } = useTranslation()
  return (
    <span className={styles.trailer}>
      <a href={trailer.url} target="_blank" rel="noopener noreferrer" title={t('movie.newTab')} className={`${buttons.button} ${buttons.secondary}`} aria-describedby="trailer">
        {t('movie.trailer')} <span aria-hidden="true">↗</span>
        <span className={styles.hidden}> ({t('movie.newTab')})</span>
      </a>
      <small id="trailer">{t('movie.trailerWhere', { service: services[trailer.service], language: languageName(trailer.language, i18n.language) })}</small>
    </span>
  )
}
