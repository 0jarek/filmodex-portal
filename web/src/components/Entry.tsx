import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import styles from './Entry.module.css'
import { Logo } from './Logo'
import { Stage } from './Stage'

/** Ekran sprzed zalogowania: znak portalu i formularz na scenie skórki. */
export function Entry({ children }: { children: ReactNode }) {
  const { t } = useTranslation()
  return (
    <Stage>
      <div className={styles.welcome}>
        <Logo className={styles.logo} />
        <p>{t('home.tagline')}</p>
      </div>
      <div className={styles.screen}>{children}</div>
    </Stage>
  )
}
