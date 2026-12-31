import { useEffect, useRef } from 'react'

const every = 2000
const tries = 30

/** Dopytuje, dopóki worker ma coś dosłać, najwyżej przez minutę. Ukryta karta nie pyta. */
export function useRefill(waiting: boolean, reload: () => Promise<void>) {
  const latest = useRef(reload)
  latest.current = reload
  useEffect(() => {
    if (!waiting) return
    let left = tries
    const timer = setInterval(() => {
      if (document.hidden) return
      if (left-- <= 0) return clearInterval(timer)
      void latest.current().catch(() => undefined)
    }, every)
    return () => clearInterval(timer)
  }, [waiting])
}
