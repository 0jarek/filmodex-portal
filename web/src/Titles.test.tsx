import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { ServerTitles, WhereToWatch, type Server } from './components/WhereToWatch'
import i18n from './i18n'
import en from './locales/en.json'
import pl from './locales/pl.json'
import { TitleChoice } from './screens/TitleChoice'

let order: string[] | null
let sent: unknown[]
let refusal: Response | undefined
beforeEach(async () => {
  await i18n.changeLanguage('pl')
  order = null
  sent = []
  refusal = undefined
  vi.stubGlobal('fetch', vi.fn(async (path: string, init?: RequestInit) => {
    if (!path.startsWith('/api/account/titles')) return Response.json({ servers: [] })
    if (init?.method !== 'PUT') return Response.json({ order })
    if (refusal) return refusal
    const body = JSON.parse(String(init.body))
    sent.push(body)
    order = body.order
    return new Response(null, { status: 204 })
  }))
})
afterEach(cleanup)

const show = () => render(<MemoryRouter><TitleChoice /></MemoryRouter>)
const names = () => within(screen.getByRole('list', { name: pl.titleChoice.order })).getAllByRole('listitem').map((item) => item.querySelector('span')!.textContent)
const press = (text: string, version: keyof typeof pl.titleChoice.versions) => fireEvent.click(screen.getByRole('button', { name: text.replace('{{version}}', pl.titleChoice.versions[version]) }))
const save = () => fireEvent.click(screen.getByRole('button', { name: pl.titleChoice.save }))
const { up, down } = pl.titleChoice

test('bez ustawienia decyduje język portalu, a listy nie widać', async () => {
  show()
  expect((await screen.findByRole<HTMLInputElement>('radio', { name: new RegExp(pl.titleChoice.portal) })).checked).toBe(true)
  expect(screen.queryByRole('list', { name: pl.titleChoice.order })).toBeNull()
  save()
  await waitFor(() => expect(sent).toEqual([{ order: null, language: 'pl' }]))
})

test('kolejność układa się przyciskami, a fokus zostaje na przesuwanej wersji', async () => {
  show()
  fireEvent.click(await screen.findByRole('radio', { name: new RegExp(pl.titleChoice.own) }))
  expect(names()).toEqual(['Polski', 'Angielski', 'Oryginalny'])
  press(up, 'original')
  expect(names()).toEqual(['Polski', 'Oryginalny', 'Angielski'])
  expect(screen.getByRole('status').textContent).toBe('Oryginalny: teraz miejsce 2.')
  await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('Przesuń wyżej: Oryginalny'))
  press(up, 'original')
  // Wyżej już się nie da i nic się nie psuje.
  press(up, 'original')
  press(down, 'pl')
  expect(names()).toEqual(['Oryginalny', 'Angielski', 'Polski'])
  save()
  await waitFor(() => expect(screen.getByRole('status').textContent).toBe(pl.titleChoice.saved))
  expect(sent).toEqual([{ order: ['original', 'en', 'pl'], language: 'pl' }])
})

test('zapisana kolejność wraca po otwarciu', async () => {
  order = ['en', 'original', 'pl']
  show()
  await screen.findByRole('list', { name: pl.titleChoice.order })
  expect(names()).toEqual(['Angielski', 'Oryginalny', 'Polski'])
})

test('nieudany zapis nie udaje zapisanego', async () => {
  refusal = Response.json({ code: 'internal' }, { status: 500 })
  show()
  await screen.findByRole('button', { name: pl.titleChoice.save })
  save()
  await waitFor(() => expect(screen.getByRole('alert')).toBeTruthy())
  expect(screen.getByRole('status').textContent).toBe('')
})

test('inną nazwę z serwera widać przy tym serwerze, a taka sama się nie powtarza', () => {
  const server = (name: string, titles: string[]): Server => ({
    instanceId: name, name, lastSyncAt: null, stale: false, displayOrder: null, titles,
    copies: [{ id: name.length, library: 'Filmy', width: 1920, height: 1080, videoRange: null, videoCodec: null, edition: null, audio: [], subtitles: [] }],
  })
  const servers = [server('Salon', ['Moja nazwa', 'Druga']), server('Strych', [])]
  render(<MemoryRouter><WhereToWatch servers={servers} vod={{ status: 'disabled' }} /></MemoryRouter>)
  const [first, second] = screen.getAllByRole('listitem')
  expect(first.textContent).toContain('Na tym serwerze: „Moja nazwa”, „Druga”')
  expect(second.textContent).not.toContain('Na tym serwerze')
  cleanup()
  const { container } = render(<MemoryRouter><ServerTitles servers={servers} /></MemoryRouter>)
  expect(container.textContent).toBe('Salon, nazwa na serwerze: „Moja nazwa”, „Druga”')
})

test('oba języki mają te same teksty', () => {
  for (const group of ['titleChoice', 'serverTitle'] as const) expect(Object.keys(en[group])).toEqual(Object.keys(pl[group]))
  expect(Object.keys(en.titleChoice.versions)).toEqual(Object.keys(pl.titleChoice.versions))
})
