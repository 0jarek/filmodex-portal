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

/** Wykres, który jest zwykłą tabelą: pasek tylko pokazuje to, co liczba obok. Dlatego działa bez koloru i z czytnikiem ekranu. full to wartość całego paska, np. 100%, a bez niej najdłuższy pasek zajmuje całą szerokość. plain to sama tabela, np. dla dat. */
export function BarTable({ title, note, first, heads, bars, full, plain }: { title: string; note?: ReactNode; first: string; heads: string[]; bars: Bar[]; full?: number; plain?: boolean }) {
  const most = Math.max(...bars.map((bar) => bar.size), full ?? 0)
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
            {!plain && <td aria-hidden="true" className={styles.bar} />}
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
              {!plain && (
                <td aria-hidden="true" className={styles.bar}>
                  <svg>
                    {bar.size > 0 && <rect width={`${Math.max((bar.size / most) * 100, 1)}%`} height="100%" rx="4" />}
                  </svg>
                </td>
              )}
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
