import type { RequestView } from '..'
import styles from './Request.module.css'

/** Bilet do kina: plakat, treść i odrywany odcinek ze stanem. */
export function Request({ poster, heading, facts, stamp, children }: RequestView) {
  return (
    <article className={styles.ticket}>
      <div className={styles.poster}>{poster}</div>
      <div className={styles.text}>
        {heading}
        {facts}
        {children}
      </div>
      {stamp && <div className={styles.stub}>{stamp}</div>}
    </article>
  )
}
