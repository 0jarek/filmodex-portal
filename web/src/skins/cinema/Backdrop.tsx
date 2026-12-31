import type { ReactNode } from 'react'
import styles from './Backdrop.module.css'

const most = 8

/** Rozmyta ściana okładek za sceną. Bez okładek zostaje samo światło. */
export function Backdrop({ covers, children }: { covers: string[]; children: ReactNode }) {
  return (
    <section className={styles.stage}>
      <div className={styles.wall} aria-hidden="true">
        {covers.slice(0, most).map((url) => (
          <img key={url} src={url} alt="" />
        ))}
      </div>
      <div className={styles.inside}>{children}</div>
    </section>
  )
}
