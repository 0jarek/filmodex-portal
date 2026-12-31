import type { ReactNode } from 'react'
import styles from './Hero.module.css'

/** Film na tle własnej rozmytej okładki. */
export function Hero({ coverUrl, cover, children }: { coverUrl: string | null; cover: ReactNode; children: ReactNode }) {
  return (
    <section className={styles.hero}>
      {coverUrl && <img src={coverUrl} alt="" className={styles.back} />}
      <div className={styles.inside}>
        <div className={styles.cover}>{cover}</div>
        <div className={styles.text}>{children}</div>
      </div>
    </section>
  )
}
