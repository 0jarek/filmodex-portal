import { useEffect, useSyncExternalStore } from 'react'
import { api } from './api'
import { circle, rect } from './avatars'

export interface ServerPicture {
  instanceId: string
  name: string
  icon: string
  color: string
  /** Własny obrazek jako adres data:. Zastępuje ikonę i kolor. */
  image: string | null
  /** Wybrana przez administratora, a nie domyślna. */
  own: boolean
}

/** Kolory są w variables.css jako --server-<nazwa>. */
export const serverColors = ['red', 'orange', 'olive', 'green', 'teal', 'blue', 'violet', 'pink', 'gray']

/** Ikony narysowane dla Filmodexu na siatce 32, inne niż avatary osób. Z tej samej listy wybiera domyślne migracja 0044. */
export const serverIcons: Record<string, string[]> = {
  house: [`M16 5.500 27.500 15.500 25.800 17.400 24 15.800V26H8V15.800L6.200 17.400 4.500 15.500Z${rect(13.5, 18.5, 5, 7.5)}`],
  sofa: ['M9 9h14a2.500 2.500 0 0 1 2.500 2.500V14a3.500 3.500 0 0 0-3 3.500V18h-13v-.5A3.500 3.500 0 0 0 6.500 14v-2.500A2.500 2.500 0 0 1 9 9Z', 'M6 15.500a2 2 0 0 1 2 2v2h16v-2a2 2 0 0 1 4 0V24h-2.500v2H23v-2H9v2H6.500v-2H4v-6.500a2 2 0 0 1 2-2Z'],
  projector: [`M6 11h20a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2Z${circle(20.5, 16.5, 4)}${rect(7, 14, 6, 1.6)}${rect(7, 17.2, 6, 1.6)}`, circle(20.5, 16.5, 2), rect(7, 23, 3.5, 2), rect(21.5, 23, 3.5, 2)],
  disc: [circle(16, 16, 11.5) + circle(16, 16, 4), circle(16, 16, 2.8) + circle(16, 16, 1.2)],
  tower: [`M9 5h14a1.500 1.500 0 0 1 1.500 1.500v19A1.500 1.500 0 0 1 23 27H9a1.500 1.500 0 0 1-1.500-1.500v-19A1.500 1.500 0 0 1 9 5Z${rect(10.5, 8, 11, 2.2)}${rect(10.5, 12.5, 11, 2.2)}${circle(16, 21, 2.4)}`],
  lamp: ['M12 5h8l5 11.500H7Z', 'M15 17.500h2V24h4v2.500H11V24h4Z'],
  tree: ['M16 4 22 11h-3l5 6h-3.500l5 6h-19l5-6H8l5-6h-3Z', rect(14.5, 24, 3, 4)],
  mountain: ['M12.500 8 19 18.500l3-4.500L28.500 25h-25ZM12.500 11.800 9.700 16.300l2.800 1.700 2.900-1.700Z', circle(24.5, 9, 2.5)],
  boat: ['M15 5v14H6.500Z', 'M17 8c4.500 2.500 7 6.500 7.500 11H17Z', 'M5 20.500h22L23.500 26h-15Z'],
  anchor: [`${circle(16, 7.5, 3.2)}${circle(16, 7.5, 1.3)}`, 'M14.700 11.500h2.600V14H21v2.500h-3.700v7.300c3-.4 5-2.300 5.700-5L20.800 19l3.700-4.500 2.800 5-2-.300C24 24 20.500 27 16 27s-8-3-9.300-7.800l-2 .3 2.800-5L11.200 19 9 18.800c.7 2.700 2.700 4.600 5.700 5v-7.300H11V14h3.700Z'],
  key: [circle(11, 11.5, 6.5) + circle(11, 11.5, 2.8), 'M14.700 17.300 17 15 28 26v2h-3.500v-2.500H22V23h-2.500v-1Z'],
  cup: ['M6.500 12H22v2h2a3.700 3.700 0 0 1 0 7.500h-2.600A6.500 6.500 0 0 1 15.500 25h-2.500a6.500 6.500 0 0 1-6.500-6.500ZM22 16v2.500q0 .5-.1 1H24a1.700 1.700 0 0 0 0-3.500Z', 'M10 5.500h2v4.500h-2ZM15 5.500h2v4.500h-2Z', rect(5.5, 26, 18, 1.8)],
  cactus: ['M13.500 7.500a2.500 2.500 0 0 1 5 0V17H21v-5a2 2 0 0 1 4 0v6a3 3 0 0 1-3 3h-3.500v4h-5v-6.500H10a3 3 0 0 1-3-3V11a2 2 0 0 1 4 0v3.500h2.500Z', rect(9, 25.5, 14, 2.3)],
  umbrella: ['M15 4.500h2v2A11.500 11.500 0 0 1 27.500 17.500c-2-2-5.500-2-7.500 0-1-1-2-1.500-3-1.500v7.500a3.500 3.500 0 0 1-7 0V22h2v1.500a1.500 1.500 0 0 0 3 0V16c-1 0-2 .5-3 1.500-2-2-5.500-2-7.500 0A11.500 11.500 0 0 1 15 6.500Z'],
  cat: [`M7 5.500 12 9.500h8l5-4V18c0 5-4 8.500-9 8.500S7 23 7 18Z${circle(12.3, 16, 1.7)}${circle(19.7, 16, 1.7)}M14.300 20h3.400L16 22Z`],
  owl: [`M8 5.500 12 8h8l4-2.500V18c0 5.500-3.500 9-8 9s-8-3.500-8-9Z${circle(12.5, 13, 3.3)}${circle(19.5, 13, 3.3)}M14.700 17h2.600L16 20Z`, circle(12.5, 13, 1.6), circle(19.5, 13, 1.6)],
  fish: [`M4.500 16C8 10 13.500 8.500 17.500 10c2 .800 3.500 2.300 4.700 4L27.500 10v12l-5.300-4c-1.200 1.700-2.700 3.200-4.700 4-4 1.500-9.500 0-13-6Z${circle(10.5, 14.7, 1.4)}`],
  sun: [circle(16, 16, 5.5), ...Array.from({ length: 8 }, (_, index) => {
    const at = (angle: number, far: number) => `${(16 + far * Math.sin(angle)).toFixed(2)} ${(16 - far * Math.cos(angle)).toFixed(2)}`
    const middle = (index * Math.PI) / 4
    return `M${at(middle - 0.24, 7.4)}L${at(middle, 12.5)}L${at(middle + 0.24, 7.4)}Z`
  })],
  bolt: ['M18.500 4 7.500 18h7L12.500 28 24.500 13.500H17Z'],
  cube: ['M16 4.500 26 10 16 15.500 6 10Z', 'M5 12 15 17.500V28L5 22.500Z', 'M27 12 17 17.500V28l10-5.500Z'],
}

interface Servers {
  maxBytes: number
  servers: ServerPicture[]
}

// Jedna odpowiedź na całą kartę: wszystkie serwery, które wolno mi zobaczyć. Zostaje tylko w pamięci.
let known: Servers = { maxBytes: 0, servers: [] }
let wanted = false
let asking: Promise<void> | undefined
let again = false
const unknown = new Set<string>()
const listeners = new Set<() => void>()

const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => void listeners.delete(listener)
}

/** Czyta ikony od nowa: po zmianie ikony i po zmianie osoby. Bez żadnej nazwy serwera na ekranie nie pyta. */
export function refreshServers(): Promise<void> {
  unknown.clear()
  if (!wanted) return Promise.resolve()
  // Odpowiedź na wcześniejsze pytanie mogłaby być sprzed zmiany.
  if (asking) {
    again = true
    return asking
  }
  asking = (async () => {
    do {
      again = false
      try {
        known = await api<Servers>('GET', '/api/servers/icons')
        listeners.forEach((listener) => listener())
      } catch {
        // Zostają same nazwy. Ikona nie jest warta komunikatu o błędzie.
      }
    } while (again)
    asking = undefined
  })()
  return asking
}

export const findServer = (servers: ServerPicture[], server: string) => {
  const byId = servers.find((item) => item.instanceId === server)
  if (byId) return byId
  // Część odpowiedzi podaje samą nazwę. Gdy mają ją dwa serwery, nie zgadujemy.
  const named = servers.filter((item) => item.name === server)
  return named.length === 1 ? named[0] : undefined
}

export function useServers(): Servers {
  useEffect(() => {
    if (wanted) return
    wanted = true
    void refreshServers()
  }, [])
  return useSyncExternalStore(subscribe, () => known)
}

/** Ikona serwera o tym numerze albo nazwie. Bez niej: nie wolno mi jej zobaczyć albo jeszcze jej nie ma. */
export function useServer(server: string | null | undefined) {
  const { servers } = useServers()
  const found = server ? findServer(servers, server) : undefined
  useEffect(() => {
    // Serwer mógł dojść w trakcie. Pytamy o niego tylko raz.
    if (!server || found || asking || known.maxBytes === 0 || unknown.has(server)) return
    const seen = [...unknown, server]
    void refreshServers()
    seen.forEach((item) => unknown.add(item))
  }, [server, found])
  return found
}
