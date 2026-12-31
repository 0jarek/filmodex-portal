import { cleanup, render, screen, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import i18n from './i18n'
import pl from './locales/pl.json'
import { Statistics } from './screens/Statistics'

const server = {
  instanceId: 'i-1', name: 'Salon', status: 'active', isSilent: false, lastSyncAt: null, pluginVersion: '1.2.0', jellyfinVersion: '10.11.0', movies: 100, series: 5, episodes: 50, files: 150, bytes: 2_000_000_000_000,
  filesWithoutSize: 0, repeated: 3, quality: [{ name: '4K', files: 149 }], polishAudio: 75, unknownAudio: 0,
}
const queue = { state: 'ready', waiting: 12, held: 2, seconds: 3600 }
const numbers = {
  everything: true, catalog: { movies: 100, series: 5, episodes: 50, repeated: 3, moderation: 4 }, added: { quarantine: 6, reasons: [{ reason: 'request', movies: 7, series: 1 }] }, servers: [server],
  data: { titles: 1000, fields: [{ field: 'overview', total: 1000, have: 999, sources: [{ source: 'jellyfin', titles: 2 }] }] },
  ages: [{ service: 'tmdb', fresh: 1, current: 2, old: 3, none: 4, noId: 0 }], queues: { tmdb: queue, tvdb: { ...queue, waiting: 0, held: 0 } },
  growth: { weeks: [{ start: '2026-12-28', movies: 8, series: 1, portal: 2 }], months: [] },
}
const people = {
  accounts: 3, active7: 1, active30: 2, never: 1, blocked: 0, days: [{ day: '2026-12-31', count: 4, people: 2 }], methods: [{ method: 'google+totp', count: 4 }], mails: { sent: 10, failed: 1, waiting: 0 },
  people: [
    { userId: 'u-1', displayName: 'Ola', blocked: false, isTestAccount: false, createdAt: '2026-01-01T10:00:00Z', lastSeenAt: new Date().toISOString(), signedInAt: '2026-12-30T10:00:00Z', method: 'passkey' },
    { userId: 'u-2', displayName: 'Jan', blocked: true, isTestAccount: false, createdAt: '2026-01-01T10:00:00Z', lastSeenAt: null, signedInAt: null, method: null },
  ],
}
let asked: string[]
let answer: object
beforeEach(async () => {
  await i18n.changeLanguage('pl')
  asked = []
  answer = numbers
  vi.stubGlobal('fetch', vi.fn(async (path: string) => {
    asked.push(path.split('?')[0])
    return Response.json(path.includes('/people') ? people : path.includes('/portal') ? { databaseBytes: 5_000_000_000, pictures: { count: 20, bytes: 1_000_000 }, backup: null } : answer)
  }))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})
const show = (isMainAdmin: boolean) => render(<MemoryRouter><Statistics isMainAdmin={isMainAdmin} /></MemoryRouter>)
const row = (table: string, name: string | RegExp) => within(screen.getByRole('table', { name: new RegExp(table) })).getByRole('row', { name })

test('główny administrator widzi katalog, dane, ludzi i portal', async () => {
  show(true)
  await screen.findByRole('table', { name: /^Opis/ })
  // Brak jednego tytułu na tysiąc nie jest kompletem, a dwa tytuły to nie zero.
  expect(row('^Opis', /Razem/).textContent).toContain('99%')
  expect(row('^Opis', /Jellyfin/).textContent).toContain('1%')
  expect(screen.getByRole('table', { name: /^Wiek danych: TMDB/ }).textContent).toMatch(/W kolejce: 12 tytułów · około 1\sgodz\. · 2 czekają na wznowienie/)
  expect(row('^Pliki', /Dźwięk po polsku/).textContent).toContain('50%')
  await screen.findByRole('table', { name: new RegExp(pl.statistics.lastOf) })
  expect(row(pl.statistics.methods, /Google \+ kod z aplikacji/)).toBeTruthy()
  expect(row(pl.statistics.lastOf, /Jan/).textContent).toContain(pl.statistics.never)
  expect(await screen.findByText('5 GB')).toBeTruthy()
})

test('administrator serwera nie pyta o ludzi ani portal i nie widzi czasu kolejki', async () => {
  answer = { ...numbers, everything: false, added: null, queues: { tmdb: { ...queue, held: 0, seconds: null }, tvdb: queue } }
  show(false)
  await screen.findByRole('table', { name: /^Opis/ })
  expect(asked).toEqual(['/api/admin/statistics'])
  expect(screen.queryByText(pl.statistics.quarantine)).toBeNull()
  expect(screen.queryByText(pl.statistics.byPortal)).toBeNull()
  expect(document.body.textContent).not.toContain('około')
})
