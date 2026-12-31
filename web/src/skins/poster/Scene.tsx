import type { ReactNode } from 'react'
import { Logo } from '../../components/Logo'
import styles from './Scene.module.css'

/** Słup ogłoszeniowy: kolorowy pas, wielki znak i krzywo naklejone puste plakaty. */
export function Scene({ children }: { children: ReactNode }) {
  return (
    <div className={styles.scene}>
      <div className={styles.back} aria-hidden="true">
        <span />
        <span />
        <span />
        <Logo />
      </div>
      {children}
    </div>
  )
}
