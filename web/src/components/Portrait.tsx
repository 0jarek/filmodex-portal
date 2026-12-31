import { useState } from 'react'
import { Figure, type FigureKind } from './Figure'
import styles from './Portrait.module.css'

/** Duże zdjęcie osoby. Bez zdjęcia jest rysunek w świetle reflektora. */
export function Portrait({ url, name, figure }: { url: string | null; name: string; figure?: FigureKind }) {
  const [failed, setFailed] = useState<string>()
  return (
    <div className={styles.portrait}>
      {url && failed !== url ? (
        <img src={url} alt={name} onError={() => setFailed(url)} />
      ) : (
        <span className={styles.figure}>
          <Figure kind={figure} />
        </span>
      )}
    </div>
  )
}
