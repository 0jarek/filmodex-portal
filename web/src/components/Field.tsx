import type { InputHTMLAttributes, ReactNode, TextareaHTMLAttributes } from 'react'
import styles from './Field.module.css'

export function Field({ label, hint, multiline, ...input }: InputHTMLAttributes<HTMLInputElement> & { label: string; hint?: string; multiline?: boolean }) {
  return (
    <label className={styles.field}>
      {label}
      {multiline ? <textarea name={input.name} defaultValue={input.defaultValue} maxLength={input.maxLength} rows={5} /> : <input {...input} />}
      {hint && <small>{hint}</small>}
    </label>
  )
}

/** Dłuższy tekst. */
export function TextArea({ label, hint, ...input }: TextareaHTMLAttributes<HTMLTextAreaElement> & { label: string; hint?: string }) {
  return (
    <label className={styles.field}>
      {label}
      <textarea {...input} />
      {hint && <small>{hint}</small>}
    </label>
  )
}

export function Checkbox({ label, picture, ...input }: InputHTMLAttributes<HTMLInputElement> & { label: string; picture?: ReactNode }) {
  return (
    <label className={styles.checkbox}>
      <input {...input} type="checkbox" />
      {picture}
      {label}
    </label>
  )
}
