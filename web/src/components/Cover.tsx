import { useState } from 'react'
import styles from './Cover.module.css'

/** Okładka 2:3. Bez pliku albo po błędzie pokazuje zastępczą grafikę. Tytuł jest obok, więc opis byłby powtórzeniem. */
export function Cover({ url }: { url: string | null }) {
  const [failed, setFailed] = useState<string>()
  return (
    <div className={styles.cover} aria-hidden="true">
      {url && failed !== url ? (
        <img src={url} alt="" loading="lazy" onError={() => setFailed(url)} />
      ) : (
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor">
          <rect x="3" y="4" width="18" height="16" rx="2" />
          <path d="M8 4v16M16 4v16M3 9h5M3 15h5M16 9h5M16 15h5" />
        </svg>
      )}
    </div>
  )
}
