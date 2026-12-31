import { useEffect, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react'

export type Said = 'saved' | 'removed' | 'undone' | 'failed'
/** Jak długo widać potwierdzenie i „Cofnij”. */
const shownFor = 6000
/** O tyle pikseli palec może wyjść poza skalę, zanim to znaczy rezygnację. */
const slack = 28

/** Zapis oceny: widać ją od razu, wygrywa ostatni wybór, a po błędzie wraca wartość, którą zna serwer. */
export function useMyRating(initial: number | null, send: (value: number | null) => Promise<void>, refresh?: () => Promise<void>) {
  const [value, setValue] = useState(initial)
  const [said, setSaid] = useState<Said>()
  const known = useRef(initial)
  const before = useRef(initial)
  const wanted = useRef(initial)
  const running = useRef(false)
  const sending = useRef(false)
  const here = useRef(true)
  useEffect(() => {
    here.current = true
    return () => {
      here.current = false
    }
  }, [])

  async function save(next: number | null, undoing = false) {
    if (!sending.current) before.current = known.current
    wanted.current = next
    setValue(next)
    setSaid(undefined)
    if (running.current) return
    running.current = true
    try {
      do {
        // Jedno zapytanie naraz. Wartości wybrane w trakcie zastępują się, więc idzie tylko ostatnia.
        sending.current = true
        while (known.current !== wanted.current) {
          const now = wanted.current
          await send(now)
          known.current = now
        }
        sending.current = false
        setSaid(undoing ? 'undone' : known.current === null ? 'removed' : 'saved')
        // Średnia przychodzi osobno. Jej brak nie znaczy, że ocena się nie zapisała.
        if (here.current) await refresh?.().catch(() => undefined)
        undoing = false
      } while (known.current !== wanted.current)
    } catch {
      wanted.current = known.current
      setValue(known.current)
      setSaid('failed')
    } finally {
      running.current = sending.current = false
    }
  }
  return { value, said, save, undo: () => save(before.current, true), hush: () => setSaid(undefined) }
}

/** Potwierdzenie znika samo, ale nie wtedy, gdy ktoś stoi klawiaturą na przycisku „Cofnij”. */
export function useHush(said: Said | undefined, hush: () => void) {
  const [focused, setFocused] = useState(false)
  useEffect(() => {
    if (!said || said === 'failed' || focused) return
    const timer = setTimeout(hush, shownFor)
    return () => clearTimeout(timer)
  }, [said, focused])
  return { onFocus: () => setFocused(true), onBlur: () => setFocused(false) }
}

/** Jedno pole skali 1-10: mysz, palec, klawiatura i czytnik ekranu. Wygląd rysuje ten, kto go używa. */
export function useScale(value: number | null, save: (value: number | null) => void, valueText: (value: number | null) => string) {
  const [preview, setPreview] = useState<number>()
  const [by, setBy] = useState<'mouse' | 'touch' | 'keys'>()
  const from = (event: PointerEvent<HTMLElement>, room: number) => {
    const box = event.currentTarget.getBoundingClientRect()
    const off = event.clientY < box.top - room || event.clientY > box.bottom + room || event.clientX < box.left - room || event.clientX > box.right + room
    return off ? undefined : Math.min(10, Math.max(1, Math.floor(((event.clientX - box.left) / box.width) * 10) + 1))
  }
  const show = (next: number | undefined, how: typeof by) => {
    setPreview(next)
    setBy(how)
  }
  const clear = () => show(undefined, undefined)
  const shown = preview ?? value
  const props = {
    role: 'slider',
    tabIndex: 0,
    'aria-valuemin': 0,
    'aria-valuemax': 10,
    'aria-valuenow': shown ?? 0,
    'aria-valuetext': valueText(shown),
    onPointerDown: (event: PointerEvent<HTMLElement>) => {
      if (event.button !== 0) return
      const touch = event.pointerType !== 'mouse'
      if (touch) event.currentTarget.setPointerCapture(event.pointerId)
      show(from(event, 0), touch ? 'touch' : 'mouse')
    },
    onPointerMove: (event: PointerEvent<HTMLElement>) => {
      if (event.pointerType === 'mouse') show(from(event, 0), 'mouse')
      else if (by === 'touch') show(from(event, slack), 'touch')
    },
    onPointerUp: (event: PointerEvent<HTMLElement>) => {
      const mouse = event.pointerType === 'mouse'
      const chosen = from(event, mouse ? 0 : slack)
      if (event.button === 0 && chosen !== undefined && (mouse || by === 'touch')) save(chosen)
      clear()
    },
    // Przeglądarka zaczęła przewijać stronę: nic się nie zapisuje.
    onPointerCancel: clear,
    onPointerLeave: (event: PointerEvent<HTMLElement>) => event.pointerType === 'mouse' && clear(),
    onBlur: clear,
    onKeyDown: (event: KeyboardEvent) => {
      if (event.ctrlKey || event.altKey || event.metaKey) return
      const { key } = event
      const step = { ArrowRight: 1, ArrowUp: 1, ArrowLeft: -1, ArrowDown: -1 }[key]
      if (step) show(Math.min(10, Math.max(1, (shown ?? 0) + step)), 'keys')
      else if (key === 'Home') show(1, 'keys')
      else if (key === 'End') show(10, 'keys')
      else if (/^[0-9]$/.test(key)) show(Number(key) || 10, 'keys')
      else if (key === 'Enter' || key === ' ') {
        if (preview !== undefined) save(preview)
        clear()
      } else if (key === 'Delete' || key === 'Backspace') {
        if (value !== null) save(null)
        clear()
      } else if (key === 'Escape' && preview !== undefined) clear()
      else return
      event.preventDefault()
    },
  }
  return { props, shown, by }
}
