import type { ReactNode } from 'react'
import styles from './Actions.module.css'

/** Przyciski obok siebie. Na wąskim ekranie się zawijają. */
export function Actions({ children }: { children: ReactNode }) {
  return <div className={styles.actions}>{children}</div>
}
