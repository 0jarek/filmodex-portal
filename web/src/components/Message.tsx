import type { ReactNode } from 'react'
import styles from './Message.module.css'

/** Komunikat ważny dla użytkownika. Czytniki ekranu odczytują go od razu. */
export function Message({ kind, children }: { kind: 'error' | 'warning'; children: ReactNode }) {
  return (
    <p role="alert" className={styles[kind]}>
      {children}
    </p>
  )
}
