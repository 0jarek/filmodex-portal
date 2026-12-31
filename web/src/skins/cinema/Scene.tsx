import type { ReactNode } from 'react'
import styles from './Scene.module.css'
import { Seats } from './Seats'

/** Ciemna sala: snop światła z projektora, a na dole widownia. */
export function Scene({ children }: { children: ReactNode }) {
  return (
    <div className={styles.scene}>
      {children}
      <Seats />
    </div>
  )
}
