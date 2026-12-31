import type { ReactNode } from 'react'
import styles from './Scene.module.css'

/** Szafa kartoteki: rzędy szuflad z etykietami i uchwytami, a na niej wyjęta karta. */
export function Scene({ children }: { children: ReactNode }) {
  return (
    <div className={styles.scene}>
      <svg className={styles.cabinet} aria-hidden="true">
        <defs>
          <pattern id="drawers" width="220" height="140" patternUnits="userSpaceOnUse">
            <rect x="8" y="8" width="204" height="124" rx="8" />
            <path d="M70 34h80v26H70ZM78 47h64M88 92c0 18 44 18 44 0" />
          </pattern>
        </defs>
        <rect width="100%" height="100%" fill="url(#drawers)" />
      </svg>
      <div className={styles.card}>{children}</div>
    </div>
  )
}
