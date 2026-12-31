import { useTranslation } from 'react-i18next'
import { NavLink } from 'react-router'
import styles from './Bell.module.css'
import { Icon } from './Icon'

/** Dzwonek z liczbą nowych powiadomień. */
export function Bell({ unread }: { unread: number }) {
  const { t } = useTranslation()
  return (
    <NavLink to="/notices" className={styles.bell} aria-label={unread > 0 ? t('notices.bell', { count: unread }) : t('notices.title')} title={t('notices.title')}>
      <Icon name="bell" />
      <Count value={unread} />
    </NavLink>
  )
}

/** Liczba nowych. Zero się nie pokazuje. */
export function Count({ value }: { value: number }) {
  return value > 0 && <span className={styles.count}>{value > 99 ? '99+' : value}</span>
}
