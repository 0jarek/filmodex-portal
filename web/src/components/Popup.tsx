import { useEffect, useId, useRef, useState, type ReactNode } from 'react'
import styles from './Popup.module.css'

interface Props {
  text: ReactNode
  /** Klasa przycisku. Bez niej wygląda jak link w menu. */
  className?: string
  /** Po zmianie tej wartości panel się zamyka, np. po przejściu na inny ekran. */
  closeOn?: unknown
  /** Panel od prawej krawędzi przycisku, zawsze nad treścią, także na telefonie. */
  end?: boolean
  /** Panel od prawej krawędzi przycisku, gdy przycisk stoi na końcu wiersza. */
  inward?: boolean
  /** Nazwa przycisku, gdy text to sam obrazek. */
  label?: string
  children: ReactNode
}

/** Przycisk z panelem. Panel zamyka kliknięcie obok, wyjście klawiszem Tab albo Escape. */
export function Popup({ text, className, closeOn, end, inward, label, children }: Props) {
  const id = useId()
  const box = useRef<HTMLDivElement>(null)
  const button = useRef<HTMLButtonElement>(null)
  // Pamiętamy, przy jakim closeOn panel otwarto. Zamykanie efektem zabierało panel, gdy ktoś kliknął tuż po wejściu na ekran.
  const [opened, setOpened] = useState<{ at: unknown }>()
  const open = opened !== undefined && opened.at === closeOn
  const setOpen = (next: boolean) => setOpened(next ? { at: closeOn } : undefined)

  useEffect(() => {
    if (!open) return
    const outside = (event: PointerEvent) => !box.current?.contains(event.target as Node) && setOpen(false)
    document.addEventListener('pointerdown', outside)
    return () => document.removeEventListener('pointerdown', outside)
  }, [open])

  return (
    <div
      ref={box}
      className={end ? `${styles.popup} ${styles.end}` : inward ? `${styles.popup} ${styles.inward}` : styles.popup}
      onBlur={(event) => event.relatedTarget && !box.current?.contains(event.relatedTarget) && setOpen(false)}
      onKeyDown={(event) => {
        if (event.key !== 'Escape' || !open) return
        event.preventDefault()
        setOpen(false)
        button.current?.focus()
      }}
    >
      <button ref={button} type="button" className={className ? `${styles.button} ${className}` : styles.button} aria-label={label} aria-expanded={open} aria-controls={id} onClick={() => setOpen(!open)}>
        {text}
      </button>
      <div id={id} hidden={!open} className={styles.panel}>
        {open && children}
      </div>
    </div>
  )
}
