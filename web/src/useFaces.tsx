import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import type { PersonRef } from './components/PersonLink'
import { api } from './api'
import { useRefill } from './useRefill'

/** Tyle osób przyjmuje jedna prośba. */
const most = 100

const Faces = createContext<{ urls: Record<number, string>; show: (ids: number[]) => void }>({ urls: {}, show: () => undefined })

/**
 * Zbiera osoby, które widać na stronie, i prosi portal o brakujące zdjęcia jedną prośbą. Strona na nie nie czeka.
 * Osób spod „Pokaż wszystkich” nie ma na liście, dopóki ktoś ich nie rozwinie.
 */
export function FacesProvider({ children }: { children: ReactNode }) {
  const [shown, setShown] = useState<number[]>([])
  const [urls, setUrls] = useState<Record<number, string>>({})
  const [waiting, setWaiting] = useState(false)
  const load = async () => {
    const missing = shown.filter((id) => !urls[id])
    const parts = Array.from({ length: Math.ceil(missing.length / most) }, (_, index) => missing.slice(index * most, (index + 1) * most))
    const answers = await Promise.all(parts.map((personIds) => api<{ faces: { personId: number; faceUrl: string }[]; waiting: boolean }>('POST', '/api/people/faces', { personIds })))
    const found = answers.flatMap(({ faces }) => faces)
    if (found.length > 0) setUrls((now) => ({ ...now, ...Object.fromEntries(found.map(({ personId, faceUrl }) => [personId, faceUrl])) }))
    setWaiting(answers.some((answer) => answer.waiting))
  }
  // Zdjęcia są dodatkiem, więc ich błąd nie zasłania strony.
  useEffect(() => void (shown.length > 0 && load().catch(() => undefined)), [shown])
  useRefill(waiting, load)
  const show = (ids: number[]) =>
    setShown((now) => {
      const next = ids.filter((id) => !now.includes(id))
      return next.length > 0 ? [...now, ...next] : now
    })
  return <Faces.Provider value={{ urls, show }}>{children}</Faces.Provider>
}

/** Zdjęcia tych osób, które właśnie widać. */
export function useFaces(people: PersonRef[]) {
  const { urls, show } = useContext(Faces)
  const wanted = people.flatMap(({ personId, faceUrl, mayAsk }) => (personId !== null && mayAsk && !faceUrl ? [personId] : []))
  useEffect(() => void (wanted.length > 0 && show([...new Set(wanted)])), [wanted.join()])
  return ({ personId, faceUrl }: PersonRef) => faceUrl ?? (personId === null ? undefined : urls[personId])
}
