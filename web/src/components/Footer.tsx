import { useTranslation } from 'react-i18next'
import { formatDate } from '../format'
import current from '../version.json'
import styles from './Footer.module.css'

/** Wersja portalu na dole każdej strony. Bez logowania jej nie widać, bo obcym nic nie daje, a mówi, co jest zainstalowane. */
export function Footer() {
  const { t, i18n } = useTranslation()
  return <footer className={styles.footer}>{t('footer', { version: current.version, date: formatDate(current.released, i18n.language) })}</footer>
}
