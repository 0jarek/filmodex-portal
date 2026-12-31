import { useTranslation } from 'react-i18next'
import { NavLink } from 'react-router'
import { Badge } from './Badge'
import styles from './CollectionTabs.module.css'

/** Serie filmów i, osobno, adaptacje tego samego. */
export function CollectionTabs() {
  const { t } = useTranslation()
  return (
    <nav aria-label={t('works.tabs')} className={styles.tabs}>
      <NavLink to="/collections">{t('works.seriesTab')}</NavLink>
      <NavLink to="/works">
        {t('works.title')} <Badge>{t('works.beta')}</Badge>
      </NavLink>
    </nav>
  )
}
