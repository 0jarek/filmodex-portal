import { useState } from 'react'
import styles from './PersonFace.module.css'
import { Figure, type FigureKind } from './Figure'

/** Małe zdjęcie przy nazwisku, a bez zdjęcia rysunek. Nazwisko jest zawsze obok tekstem, więc czytnik obraz pomija. */
export function PersonFace({ url, figure }: { url?: string | null; figure?: FigureKind }) {
  const [failed, setFailed] = useState<string>()
  return (
    <span className={styles.face} aria-hidden="true">
      <Figure kind={figure} />
      {url && failed !== url && <img key={url} src={url} alt="" loading="lazy" onError={() => setFailed(url)} />}
    </span>
  )
}
