import { readFileSync } from 'node:fs'
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import migration from '../../src/Filmodex.Migrations/Scripts/Main/0044_ikony_serwerow.sql?raw'
import { readyAvatars } from './avatars'
import type { MovieTile } from './components/MovieCard'
import { QualityStrip } from './components/Quality'
import { ServerIcons, ServerName } from './components/ServerIcon'
import i18n from './i18n'
import en from './locales/en.json'
import pl from './locales/pl.json'
import { ServerIconChoice } from './screens/ServerIconChoice'
import { refreshServers, serverColors, serverIcons, type ServerPicture } from './servers'

const server = (instanceId: string, name: string, icon: string, more: Partial<ServerPicture> = {}): ServerPicture => ({ instanceId, name, icon, color: 'teal', image: null, own: false, ...more })

let servers: ServerPicture[]
let asked: string[]
beforeEach(async () => {
  await i18n.changeLanguage('pl')
  servers = [server('a', 'Salon', 'sofa'), server('b', 'Strych', 'owl'), server('c', 'Strych', 'cat')]
  asked = []
  vi.stubGlobal('fetch', vi.fn(async (path: string, init: RequestInit) => {
    asked.push(`${init.method} ${path}${typeof init.body === 'string' ? ` ${init.body}` : ''}`)
    if (path === '/api/servers/icons') return Response.json({ maxBytes: 10_485_760, servers })
    if (init.method === 'PUT') servers = servers.map((item) => (item.instanceId === 'a' ? { ...item, ...JSON.parse(init.body as string), own: true } : item))
    if (init.method === 'DELETE') servers = servers.map((item) => (item.instanceId === 'a' ? server('a', 'Salon', 'sofa') : item))
    return new Response(null, { status: 204 })
  }))
  // Ikony zostają w pamięci karty, więc każdy test zaczyna od świeżej odpowiedzi.
  await refreshServers()
  asked = []
})
afterEach(cleanup)

const shapeOf = (element: Element) => [...element.querySelectorAll('svg')].map((svg) => svg.querySelector('path')!.getAttribute('d'))

test('jedno zapytanie na wszystkie nazwy, a nazwa zostaje bez ikony', async () => {
  const { container } = render(<>{Array.from({ length: 30 }, (_, index) => <p key={index}><ServerName id={index % 2 ? 'a' : 'b'} name={index % 2 ? 'Salon' : 'Strych'} /></p>)}<p data-testid="cudzy"><ServerName id="obcy" name="Obcy" /></p></>)
  await waitFor(() => expect(container.querySelectorAll('svg')).toHaveLength(30))
  expect(screen.getByTestId('cudzy').textContent).toBe('Obcy')
  // Numeru, którego nie zna, portal nie wysyła. Pyta jeszcze raz o całą listę i na tym koniec.
  await new Promise((done) => setTimeout(done, 20))
  expect(asked.length).toBeLessThanOrEqual(2)
  expect(new Set(asked)).toEqual(new Set(['GET /api/servers/icons']))
  expect(container.querySelector('[aria-hidden="true"] svg')).toBeTruthy()
})

test('po samej nazwie portal nie zgaduje między dwoma serwerami', async () => {
  const { container } = render(<p><ServerIcons servers={['Salon', 'Strych', 'Nieznany']} />Salon, Strych</p>)
  await waitFor(() => expect(shapeOf(container)).toEqual([serverIcons.sofa[0]]))
})

test('kafelek: nazwa najlepszego serwera, a pozostałe jako ikony z nazwami dla czytnika', async () => {
  const movie = { best: { server: 'Salon', serverId: 'a', others: ['b', 'c', 'obcy'], width: 1920, height: 1080 }, serverCount: 4, onVod: false, isAnnouncement: false, isHidden: false } as unknown as MovieTile
  const { container } = render(<a href="/x"><QualityStrip movie={movie} /></a>)
  await waitFor(() => expect(shapeOf(container)).toEqual([serverIcons.sofa[0], serverIcons.owl[0], serverIcons.cat[0]]))
  const link = screen.getByRole('link')
  expect(link.textContent).toContain('Salon')
  expect(within(link).getByText('Strych, Strych')).toBeTruthy()
})

test('wybór ikony, koloru i powrót do domyślnej', async () => {
  render(<MemoryRouter><ServerIconChoice instanceId="a" name="Salon" /></MemoryRouter>)
  const pressed = (name: string) => screen.getByRole('button', { name }).getAttribute('aria-pressed')
  await screen.findByText(pl.serverIcon.default)
  expect(pressed(pl.serverIcon.icons.sofa)).toBe('true')
  expect(screen.queryByRole('button', { name: pl.serverIcon.remove })).toBeNull()

  fireEvent.click(screen.getByRole('button', { name: pl.serverIcon.icons.fish }))
  await screen.findByText(pl.serverIcon.saved)
  expect(asked).toContain('PUT /api/admin/instances/a/icon {"icon":"fish","color":"teal"}')
  expect([pressed(pl.serverIcon.icons.fish), pressed(pl.serverIcon.icons.sofa)]).toEqual(['true', 'false'])

  fireEvent.click(screen.getByRole('button', { name: pl.serverIcon.colors.red }))
  await waitFor(() => expect(asked).toContain('PUT /api/admin/instances/a/icon {"icon":"fish","color":"red"}'))
  await screen.findByText(pl.serverIcon.saved)
  fireEvent.click(screen.getByRole('button', { name: pl.serverIcon.remove }))
  await screen.findByText(pl.serverIcon.removed)
  expect(pressed(pl.serverIcon.icons.sofa)).toBe('true')
})

test('każda domyślna ikona i kolor z migracji ma rysunek, kolor i nazwę, a żadna nie jest avatarem', () => {
  const [icons, colors] = [...migration.matchAll(/unnest\(ARRAY\[(.*?)\]\)/g)].map(([, list]) => [...list.matchAll(/'(.*?)'/g)].map(([, name]) => name))
  expect(icons).toEqual(Object.keys(serverIcons))
  expect(colors).toEqual(serverColors)
  expect(icons.filter((icon) => icon in readyAvatars)).toEqual([])
  const variables = readFileSync('src/styles/variables.css', 'utf8')
  for (const color of colors) expect(variables).toContain(`--server-${color}: #`)
  for (const texts of [pl, en]) {
    expect(Object.keys(texts.serverIcon.icons)).toEqual(icons)
    expect(Object.keys(texts.serverIcon.colors)).toEqual(colors)
  }
})
