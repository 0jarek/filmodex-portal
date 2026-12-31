import { useTranslation } from 'react-i18next'
import { formatDate } from '../format'
import current from '../version.json'
import styles from './Footer.module.css'
import { LegalLinks } from './LegalLinks'

/** Dół każdej strony. Wersji bez logowania nie widać, bo obcym nic nie daje, a mówi, co jest zainstalowane. */
export function Footer({ signedIn }: { signedIn: boolean }) {
  const { t, i18n } = useTranslation()
  return (
    <footer className={styles.footer}>
      <LegalLinks />
      {signedIn && <p>{t('footer', { version: current.version, date: formatDate(current.released, i18n.language) })}</p>}
    </footer>
  )
}
