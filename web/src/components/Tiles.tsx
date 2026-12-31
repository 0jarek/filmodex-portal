import type { ReactNode } from 'react'
import styles from './Tiles.module.css'

/** Najważniejsze liczby ekranu obok siebie. */
export function Tiles({ children }: { children: ReactNode }) {
  return <dl className={styles.tiles}>{children}</dl>
}

/** Na telefonie krótkie liczby stoją po dwie obok siebie, a kafelek z tytułem (wide) zajmuje cały wiersz. */
export function Tile({ label, value, note, wide }: { label: string; value: ReactNode; note?: string; wide?: boolean }) {
  return (
    <div className={wide ? styles.wide : undefined}>
      <dt>{label}</dt>
      <dd>
        <b>{value}</b>
        {note && <small>{note}</small>}
      </dd>
    </div>
  )
}

/** Wykresy obok siebie, a na wąskim ekranie jeden pod drugim. */
export function Charts({ children }: { children: ReactNode }) {
  return <div className={styles.charts}>{children}</div>
}
