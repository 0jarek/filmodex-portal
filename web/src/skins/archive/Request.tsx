import type { RequestView } from '..'
import styles from './Request.module.css'

/** Rewers z wypożyczalni: linie jak w formularzu i pieczątka ze stanem. */
export function Request({ poster, heading, facts, stamp, children }: RequestView) {
  return (
    <article className={styles.slip}>
      <div className={styles.head}>
        {heading}
        {stamp && <div className={styles.stamp}>{stamp}</div>}
      </div>
      <div className={styles.poster}>{poster}</div>
      <div className={styles.text}>
        {facts}
        {children}
      </div>
    </article>
  )
}
