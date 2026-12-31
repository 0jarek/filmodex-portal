import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Icon } from './Icon'
import styles from './Row.module.css'

/** Przewijany wiersz okładek. Strzałki są tylko wtedy, gdy jest co przewijać. Klawiaturą przechodzi się po samych tytułach. */
export function Row({ label, children }: { label: string; children: ReactNode }) {
  const { t } = useTranslation()
  const list = useRef<HTMLUListElement>(null)
  const [more, setMore] = useState({ back: false, on: false })

  useEffect(() => {
    const element = list.current!
    const check = () => setMore({ back: element.scrollLeft > 4, on: element.scrollLeft + element.clientWidth < element.scrollWidth - 4 })
    check()
    element.addEventListener('scroll', check, { passive: true })
    window.addEventListener('resize', check)
    return () => {
      element.removeEventListener('scroll', check)
      window.removeEventListener('resize', check)
    }
  }, [children])

  const move = (direction: 1 | -1) => list.current!.scrollBy({ left: direction * list.current!.clientWidth * 0.8 })
  const arrow = (direction: 1 | -1, enabled: boolean) => (
    <button type="button" disabled={!enabled} aria-label={t(direction < 0 ? 'home.back' : 'home.on', { name: label })} onClick={() => move(direction)}>
      <Icon name={direction < 0 ? 'previous' : 'next'} />
    </button>
  )
  return (
    <div className={styles.frame}>
      <ul ref={list} className={styles.row}>
        {children}
      </ul>
      {(more.back || more.on) && (
        <div className={styles.arrows}>
          {arrow(-1, more.back)}
          {arrow(1, more.on)}
        </div>
      )}
    </div>
  )
}
