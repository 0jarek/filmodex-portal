import type { ReactNode } from 'react'
import styles from './Empty.module.css'
import { Illustration, type Picture } from './Illustration'

/** Pusty stan: ilustracja, jedno zdanie i ewentualnie następny krok. */
export function Empty({ picture, title, text, children }: { picture: Picture; title?: string; text: string; children?: ReactNode }) {
  return (
    <div className={styles.empty}>
      <Illustration name={picture} />
      {title && <h3>{title}</h3>}
      <p role="status">{text}</p>
      {children}
    </div>
  )
}
