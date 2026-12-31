import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import styles from './ChoiceFilter.module.css'
import { Checkbox, Field } from './Field'

interface Option {
  value: string
  label: string
  /** Ozdoba przed nazwą, np. logo źródła. */
  picture?: ReactNode
  /** Ile tytułów da wybranie tej wartości. Undefined, gdy portal jej nie zna. */
  count?: number
}

export interface Chosen {
  values: string[]
  /** Czy tytuł musi mieć wszystkie wybrane wartości naraz. */
  all: boolean
  without: string[]
}

interface Props {
  label: string
  options: Option[]
  chosen: Chosen
  /** Co widać, gdy nic nie jest wybrane. */
  empty?: string
  canRequireAll?: boolean
  canExclude?: boolean
  onChange: (chosen: Chosen) => void
}

/** Od tylu wartości lista ma pole szukania. */
const longList = 10

/** Filtr z wyborem kilku wartości. Lista zostaje otwarta, aż ktoś kliknie obok, wyjdzie z niej klawiszem Tab albo naciśnie Escape. */
export function ChoiceFilter({ label, options, chosen, empty: nothing, canRequireAll, canExclude, onChange }: Props) {
  const { t, i18n } = useTranslation()
  const id = useId()
  const box = useRef<HTMLDivElement>(null)
  const button = useRef<HTMLButtonElement>(null)
  /** Kolejność z chwili otwarcia. Wybrane są na górze, ale wiersze nie skaczą podczas klikania. */
  const [order, setOrder] = useState<string[]>()
  const [typed, setTyped] = useState('')
  const open = order !== undefined
  const picked = (value: string) => chosen.values.includes(value) || chosen.without.includes(value)

  useEffect(() => {
    if (!open) return
    const outside = (event: PointerEvent) => !box.current?.contains(event.target as Node) && setOrder(undefined)
    document.addEventListener('pointerdown', outside)
    return () => document.removeEventListener('pointerdown', outside)
  }, [open])

  const toggle = () => {
    setTyped('')
    setOrder(open ? undefined : options.map((option) => option.value).sort((a, b) => Number(picked(b)) - Number(picked(a))))
  }
  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape' && open) {
      event.preventDefault()
      setOrder(undefined)
      button.current?.focus()
    }
    const step = { ArrowDown: 1, ArrowUp: -1 }[event.key]
    if (!open || !step) return
    event.preventDefault()
    const boxes = [...box.current!.querySelectorAll<HTMLInputElement>('li input:not(:disabled)')]
    const now = boxes.findIndex((input) => input.closest('li')!.contains(event.target as Node))
    boxes[Math.min(boxes.length - 1, Math.max(0, now + step))]?.focus()
  }

  const change = (next: Partial<Chosen>) => {
    const result = { ...chosen, ...next }
    onChange({ ...result, all: result.all && result.values.length > 1 })
  }
  // Ta sama wartość nie może być jednocześnie wybrana i wykluczona.
  const flip = (list: 'values' | 'without', value: string) => {
    const other = list === 'values' ? 'without' : 'values'
    change({
      [list]: chosen[list].includes(value) ? chosen[list].filter((item) => item !== value) : [...chosen[list], value],
      [other]: chosen[other].filter((item) => item !== value),
    })
  }

  const name = (value: string) => options.find((option) => option.value === value)?.label ?? value
  const names = [...chosen.values.map(name), ...chosen.without.map((value) => t('filters.without', { name: name(value) }))]
  const place = new Map(order?.map((value, index) => [value, index]))
  const wanted = typed.trim().toLocaleLowerCase(i18n.language)
  const rows = options
    .filter((option) => option.label.toLocaleLowerCase(i18n.language).includes(wanted))
    .sort((a, b) => (place.get(a.value) ?? options.length) - (place.get(b.value) ?? options.length))

  return (
    <div ref={box} className={styles.filter} onKeyDown={onKeyDown} onBlur={(event) => event.relatedTarget && !box.current?.contains(event.relatedTarget) && setOrder(undefined)}>
      <span id={`${id}-label`}>{label}</span>
      <button ref={button} type="button" id={`${id}-button`} className={styles.button} aria-expanded={open} aria-controls={`${id}-panel`} aria-labelledby={`${id}-label ${id}-button`} onClick={toggle}>
        {/* Liczba pozostałych jest osobno, żeby było ją widać także przy uciętej nazwie. */}
        <span>{names[0] ?? nothing ?? t('filters.any')}</span> {names.length > 1 && <b>+{names.length - 1}</b>}
      </button>
      <div id={`${id}-panel`} role="group" aria-label={label} hidden={!open} className={styles.panel}>
        {open && (
          <>
            {options.length > longList && <Field label={t('filters.find')} type="search" value={typed} onChange={(event) => setTyped(event.target.value)} />}
            {canRequireAll && chosen.values.length > 1 && (
              <div role="radiogroup" aria-label={t('filters.mode')} className={styles.mode}>
                {[false, true].map((all) => (
                  <label key={String(all)}>
                    <input type="radio" name={`${id}-mode`} checked={chosen.all === all} onChange={() => change({ all })} />
                    {t(all ? 'filters.modeAll' : 'filters.modeAny')}
                  </label>
                ))}
              </div>
            )}
            <ul>
              {rows.map(({ value, label: text, count, picture }) => {
                const empty = count === 0 && !picked(value)
                return (
                  <li key={value} className={empty ? styles.empty : undefined}>
                    <Checkbox
                      picture={picture}
                      label={count === undefined ? text : `${text} (${count.toLocaleString(i18n.language)})`}
                      checked={chosen.values.includes(value)}
                      disabled={empty}
                      onChange={() => flip('values', value)}
                    />
                    {canExclude && (
                      <button type="button" aria-pressed={chosen.without.includes(value)} aria-label={t('filters.without', { name: text })} disabled={empty} onClick={() => flip('without', value)}>
                        {t('filters.exclude')}
                      </button>
                    )}
                  </li>
                )
              })}
            </ul>
            {rows.length === 0 && <p role="status">{t('filters.notOnList')}</p>}
          </>
        )}
      </div>
    </div>
  )
}
