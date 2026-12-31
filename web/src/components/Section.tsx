import { useEffect, useRef, type ReactNode } from 'react'
import { useLocation } from 'react-router'
import styles from './Section.module.css'

/** Tyle czekamy, aż dociągną się części ekranu nad tym miejscem. */
const settle = 3000

/** Część długiego ekranu, do której prowadzi link z # i nazwą. Trzyma się u góry, dopóki ładuje się reszta albo ktoś sam nie przewinie. */
export function Section({ id, children }: { id: string; children: ReactNode }) {
  // key zmienia się przy każdym kliknięciu, więc ten sam link działa też drugi raz.
  const { hash, key } = useLocation()
  const box = useRef<HTMLElement>(null)
  const aimed = hash === `#${id}`

  useEffect(() => {
    if (!aimed) return
    const show = () => box.current?.scrollIntoView()
    show()
    box.current?.focus({ preventScroll: true })
    const signs = ['wheel', 'touchmove', 'keydown', 'pointerdown'] as const
    const observer = typeof ResizeObserver === 'undefined' ? undefined : new ResizeObserver(show)
    observer?.observe(document.body)
    const stop = () => {
      observer?.disconnect()
      clearTimeout(timer)
      signs.forEach((sign) => window.removeEventListener(sign, stop))
    }
    const timer = setTimeout(stop, settle)
    signs.forEach((sign) => window.addEventListener(sign, stop, { passive: true }))
    return stop
  }, [aimed, key])

  return (
    <section ref={box} id={id} tabIndex={-1} className={styles.section}>
      {children}
    </section>
  )
}
