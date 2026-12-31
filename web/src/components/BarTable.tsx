import type { ReactNode } from 'react'
import styles from './BarTable.module.css'

export interface Bar {
  key: string | number
  label: ReactNode
  /** Długość paska. */
  size: number
  /** Liczby w kolumnach, w kolejności nagłówków. */
  cells: ReactNode[]
}

/** Wykres, który jest zwykłą tabelą: pasek tylko pokazuje to, co liczba obok. Dlatego działa bez koloru i z czytnikiem ekranu. */
export function BarTable({ title, note, first, heads, bars }: { title: string; note?: string; first: string; heads: string[]; bars: Bar[] }) {
  const most = Math.max(...bars.map((bar) => bar.size), 0)
  if (bars.length === 0) return null
  return (
    <div className={styles.box}>
      <table className={styles.table}>
        <caption>
          {title}
          {note && <small>{note}</small>}
        </caption>
        <thead className={heads.length === 1 ? styles.quiet : undefined}>
          <tr>
            <th scope="col">{first}</th>
            <td aria-hidden="true" className={styles.bar} />
            {heads.map((head) => (
              <th key={head} scope="col">
                {head}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {bars.map((bar) => (
            <tr key={bar.key}>
              <th scope="row">{bar.label}</th>
              <td aria-hidden="true" className={styles.bar}>
                <svg>
                  {bar.size > 0 && <rect width={`${Math.max((bar.size / most) * 100, 1)}%`} height="100%" rx="4" />}
                </svg>
              </td>
              {bar.cells.map((cell, index) => (
                <td key={index}>{cell}</td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
