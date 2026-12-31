import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { legalPages } from '../legal'
import styles from './LegalLinks.module.css'

/** Regulamin, prywatność i ciasteczka. newTab nie gubi wypełnianego formularza. */
export function LegalLinks({ newTab }: { newTab?: boolean }) {
  const { t } = useTranslation()
  return (
    <nav className={styles.links} aria-label={t(newTab ? 'legal.beforeAccount' : 'legal.links')}>
      {legalPages.map((page) => (
        <Link key={page} to={`/${page}`} {...(newTab ? { target: '_blank', rel: 'noopener' } : {})}>
          {t(`legal.pages.${page}`)}
        </Link>
      ))}
    </nav>
  )
}
