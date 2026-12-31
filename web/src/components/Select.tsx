import type { ReactNode, SelectHTMLAttributes } from 'react'
import styles from './Field.module.css'

interface Option {
  value: string
  label: string
  /** Nagłówek na liście, nad opcjami z tą samą grupą. */
  group?: string
}

/** picture to obrazek wybranej wartości, bo lista przeglądarki pokazuje sam tekst. */
export function Select({ label, picture, options, ...input }: SelectHTMLAttributes<HTMLSelectElement> & { label: string; picture?: ReactNode; options: Option[] }) {
  const groups = [...new Set(options.map((option) => option.group))]
  const list = (items: Option[]) => items.map((option) => (
    <option key={option.value} value={option.value}>
      {option.label}
    </option>
  ))
  return (
    <label className={styles.field}>
      {picture ? (
        <span>
          {picture}
          {label}
        </span>
      ) : (
        label
      )}
      <select {...input}>
        {groups.map((group) => {
          const items = list(options.filter((option) => option.group === group))
          return group ? <optgroup key={group} label={group}>{items}</optgroup> : items
        })}
      </select>
    </label>
  )
}
