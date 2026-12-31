import type { RequestView } from '..'
import styles from './Request.module.css'

/** Ogłoszenie na słupie: wielki tytuł, plakat i naklejony pasek ze stanem. */
export function Request({ poster, heading, facts, stamp, children }: RequestView) {
  return (
    <article className={styles.sheet}>
      <div className={styles.head}>
        {heading}
        {facts}
      </div>
      <div className={styles.poster}>
        {poster}
        {stamp && <div className={styles.strip}>{stamp}</div>}
      </div>
      <div className={styles.text}>{children}</div>
    </article>
  )
}
