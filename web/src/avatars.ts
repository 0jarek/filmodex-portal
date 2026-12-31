import { useEffect, useSyncExternalStore } from 'react'
import { api } from './api'

/** Własny obrazek osoby. Bez niego strona rysuje domyślny z pierwszą literą nazwy. */
export interface AvatarPicture {
  /** Nazwa z gotowej listy. */
  ready: string | null
  /** Cały obrazek jako adres data:, bo nie ma on własnego adresu w portalu. */
  image: string | null
}

/** Odpowiedź /api/account/avatar. */
export interface AvatarState {
  kind: 'ready' | 'file' | 'google' | null
  visibility: 'me' | 'friends' | 'everyone'
  maxBytes: number
  google: 'off' | 'unlinked' | 'linked'
  download: 'waiting' | 'failed' | null
}

export const circle = (x: number, y: number, r: number) => `M${x - r} ${y}a${r} ${r} 0 1 0 ${2 * r} 0a${r} ${r} 0 1 0 ${-2 * r} 0Z`
export const rect = (x: number, y: number, width: number, height: number) => `M${x} ${y}h${width}v${height}h${-width}Z`
const star = (x: number, y: number, r: number) =>
  `M${Array.from({ length: 10 }, (_, index) => {
    const [angle, far] = [(index * Math.PI) / 5, index % 2 ? r * 0.42 : r]
    return `${(x + far * Math.sin(angle)).toFixed(2)} ${(y - far * Math.cos(angle)).toFixed(2)}`
  }).join('L')}Z`
const around = (count: number, distance: number, r: number) =>
  Array.from({ length: count }, (_, index) => circle(16 + distance * Math.sin((index * 2 * Math.PI) / count), 16 - distance * Math.cos((index * 2 * Math.PI) / count), r)).join('')

/** Gotowe obrazki, narysowane dla Filmodexu na siatce 32. Kształt w kształcie jest dziurą, a osobne napisy to osobne kształty. */
export const readyAvatars: Record<string, string[]> = {
  clapper: [`${rect(7, 14.5, 18, 10.5)}${rect(9.5, 17.5, 13, 1.7)}${rect(9.5, 21, 8, 1.7)}`, 'M6.500 9.500 23.500 5.500 24.500 9 7.500 13ZM11 8.440 13 11.700 15.500 11.120 13.500 7.850ZM17 7.030 19 10.300 21.500 9.700 19.500 6.440Z'],
  camera: [circle(11.5, 10, 4) + circle(11.5, 10, 1.4), circle(19.5, 11, 3) + circle(19.5, 11, 1), rect(7.5, 15, 13.5, 9.5), 'M22 18.500 26.500 16v7.500L22 21Z'],
  reel: [circle(16, 16, 10.5) + around(5, 6, 2.3) + circle(16, 16, 1.3)],
  popcorn: ['M8.500 14.500h15l-2 11.500h-11ZM12.300 14.500l.8 11.500h1.900V14.500ZM17 14.500V26h1.900l.8-11.500Z', circle(11, 11.5, 2.7), circle(16, 9.5, 3.4), circle(21, 11.5, 2.7)],
  ticket: [`M5.500 10.500h21v3.300a2.300 2.300 0 0 0 0 4.400v3.300h-21v-3.300a2.300 2.300 0 0 0 0-4.400Z${star(16, 16.2, 4)}`],
  star: [star(16, 16.8, 11.5)],
  glasses: ['M5 11.500h22v6a4 4 0 0 1-4 4h-1.500a4 4 0 0 1-4-3.500h-3a4 4 0 0 1-4 3.500H9a4 4 0 0 1-4-4ZM7.500 14v3a2 2 0 0 0 2 2h1a2 2 0 0 0 2-2v-3ZM19.500 14v3a2 2 0 0 0 2 2h1a2 2 0 0 0 2-2v-3Z', 'M9 14h2l-1.500 5H9Z', 'M21 14h2l-1.500 5H21Z'],
  spotlight: ['M12 5.500h8l1.800 6.500H10.200Z', `M10 13.500h12l4 12H6Z${star(16, 20, 4)}`],
  television: [`M7.500 12h17a1.500 1.500 0 0 1 1.500 1.500v10a1.500 1.500 0 0 1-1.500 1.500h-17A1.500 1.500 0 0 1 6 23.500v-10A1.500 1.500 0 0 1 7.500 12Z${rect(8.5, 14.5, 12, 8)}`, 'M12.500 15.800 17.500 18.500 12.500 21.200Z', 'M10.500 6.500 12 5.500 16 9.500 20 5.500 21.500 6.500 17 12h-2Z'],
  megaphone: ['M7 13.500h4.500L22 7.500v16L11.500 17.500H7Z', 'M8.500 19h4l1.500 6h-4Z', 'M23.500 12.500a3 3 0 0 1 0 6Z'],
  chair: [rect(8.5, 6.5, 15, 5), rect(8.5, 11.5, 2, 5), rect(21.5, 11.5, 2, 5), rect(7, 15, 18, 3), 'M8.500 19h3l12 7h-3.500Z', 'M23.500 19h-3l-12 7H12Z'],
  mask: ['M7.500 8c5.500 2 11.500 2 17 0 .8 9.500-2 18-8.500 18S6.700 17.500 7.500 8ZM10 13.800c1.500-1.500 3-1.500 4.300 0-1.400.8-2.900.8-4.300 0ZM17.700 13.800c1.500-1.500 3-1.500 4.300 0-1.400.8-2.900.8-4.300 0ZM11 18c3.300 1.500 6.700 1.500 10 0-1 6-9 6-10 0Z'],
  ghost: [`M7.500 25.500V14.500a8.500 8.500 0 0 1 17 0v11l-2.800-2.200-2.900 2.200-2.800-2.200-2.800 2.200-2.900-2.200Z${circle(13, 14.5, 1.7)}${circle(19, 14.5, 1.7)}`],
  rocket: [`M16 4.500c5 4 5.500 10 4 15.500h-8c-1.500-5.500-1-11.500 4-15.500Z${circle(16, 12.5, 2.2)}`, 'M10 15v6.500l-3.500 2C6.500 19.500 7.500 17 10 15Z', 'M22 15v6.500l3.500 2c0-4-1-6.500-3.500-8.500Z', 'M13.500 21.500h5L16 27Z'],
  ufo: ['M10.500 12.500a5.500 5.500 0 0 1 11 0Z', `M7.500 13.700h17c2.500 1.600 2.500 3.300 0 4.800h-17c-2.500-1.500-2.500-3.200 0-4.800Z${circle(11, 16.1, 1.1)}${circle(16, 16.1, 1.1)}${circle(21, 16.1, 1.1)}`, 'M12.500 20h7l3 6h-13Z'],
  robot: [`M9.500 11h13a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2v-9a2 2 0 0 1 2-2Z${circle(12.5, 15.5, 1.8)}${circle(19.5, 15.5, 1.8)}${rect(12, 19.5, 8, 1.7)}`, rect(15.3, 7.5, 1.4, 3.5), circle(16, 6.5, 1.7), rect(4.5, 15, 2, 4.5), rect(25.5, 15, 2, 4.5)],
  magnifier: [circle(14, 13.5, 7.5) + circle(14, 13.5, 5), 'M18.500 20 20.500 18 26 23.500 24 25.500Z'],
  heart: ['M16 25.500C9 20 6 16.500 6 12.500 6 7 13 5.500 16 10.500 19 5.500 26 7 26 12.500c0 4-3 7.500-10 13Z'],
  moon: ['M18.500 6a10.300 10.300 0 1 0 6.500 14A9.500 9.500 0 0 1 18.500 6Z', star(22, 11.5, 3.5)],
  crown: ['M6.500 10 11.500 14.500 16 7l4.500 7.500 5-4.500-2 11.500h-15Z', rect(8.5, 23, 15, 2.2)],
}

// Obrazki tylko w pamięci karty, więc nic nie zostaje w przeglądarce.
let known = new Map<string, AvatarPicture>()
const listeners = new Set<() => void>()
const waiting = new Set<string>()
const atOnce = 200

const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => void listeners.delete(listener)
}

/** Jedno zapytanie o wszystkie osoby, które właśnie pojawiły się na ekranie. */
async function askAll() {
  const people = [...waiting]
  waiting.clear()
  for (let from = 0; from < people.length; from += atOnce) {
    const part = people.slice(from, from + atOnce)
    try {
      const { avatars } = await api<{ avatars: (AvatarPicture & { personId: string })[] }>('POST', '/api/avatars', { people: part })
      known = new Map(known)
      // Kogo nie ma w odpowiedzi, ten ma domyślny, także gdy przed chwilą było widać jego obrazek.
      part.forEach((person) => known.delete(person))
      avatars.forEach(({ personId, ready, image }) => known.set(personId, { ready, image }))
      listeners.forEach((listener) => listener())
    } catch {
      return // Zostają domyślne. Sam obrazek nie jest wart komunikatu o błędzie.
    }
  }
}

/** Obrazek innej osoby, jeżeli wolno mi go zobaczyć. */
export function useAvatar(person: string | null | undefined) {
  useEffect(() => {
    if (!person) return
    if (waiting.size === 0) queueMicrotask(() => void askAll())
    waiting.add(person)
  }, [person])
  return useSyncExternalStore(subscribe, () => (person ? known.get(person) : undefined))
}
