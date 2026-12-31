import type { ReactNode } from 'react'
import { Icon } from './Icon'
import styles from './Badge.module.css'

/** Krótka etykieta. Dobry i zły stan mają też własną ikonę, żeby nie zależało to od samego koloru. */
export function Badge({ tone = 'neutral', children }: { tone?: 'neutral' | 'accent' | 'current' | 'good' | 'danger'; children: ReactNode }) {
  return <span className={`${styles.badge} ${styles[tone]}`}>
      {tone === 'good' && <Icon name="good" />}
      {tone === 'danger' && <Icon name="bad" />}
      {children}
    </span>
}
