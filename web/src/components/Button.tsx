import type { ButtonHTMLAttributes, Ref } from 'react'
import styles from './Button.module.css'

type Kind = 'primary' | 'secondary' | 'danger' | 'link'

export function Button({ kind = 'primary', ...props }: ButtonHTMLAttributes<HTMLButtonElement> & { kind?: Kind; ref?: Ref<HTMLButtonElement> }) {
  return <button {...props} className={`${styles.button} ${styles[kind]}`} />
}
