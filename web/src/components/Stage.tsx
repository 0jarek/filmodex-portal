import type { ReactNode } from 'react'
import { useSkin } from '../useSkin'
import styles from './Stage.module.css'

/** Scena skórki na całą wolną wysokość ekranu: logowanie i strona błędu. */
export function Stage({ children }: { children: ReactNode }) {
  const { Scene } = useSkin()
  return (
    <div className={styles.stage} data-stage>
      <Scene>{children}</Scene>
    </div>
  )
}
