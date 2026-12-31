import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { App } from './App'
import i18n from './i18n'
import en from './locales/en.json'
import pl from './locales/pl.json'

const person = { email: 'ola@example.test', displayName: 'Ola', managesServers: false, isMainAdmin: false, canModerate: false, testAdminEnabled: false, isTestAccount: false, avatar: null }
const admin = { ...person, displayName: 'Szef', managesServers: true, isMainAdmin: true, canModerate: true }

let user: object | null
let termsToAccept: number | null
let sent: [string, unknown][]
let more: Record<string, (body: any) => Response>
const none = () => new Response(null, { status: 204 })
const texts = (['privacy', 'cookies', 'terms'] as const).flatMap((page) => (['pl', 'en'] as const).map((language) => ({ page, language, html: `<p>${page} ${language}</p>`, updatedAt: null as string | null })))
let legal: { operator: { name: string | null; address: string | null; contact: string | null }; [key: string]: unknown }

beforeEach(async () => {
  await i18n.changeLanguage('pl')
  ;[user, termsToAccept, sent, more] = [null, null, [], {}]
  legal = { operator: { name: null, address: null, contact: null }, incomplete: true, termsVersion: 3, termsChangedAt: '2026-12-01T10:00:00Z', people: 5, accepted: 2, texts }
  vi.stubGlobal('fetch', vi.fn(async (path: string, init: RequestInit) => {
    const key = `${init.method} ${path.split('?')[0]}`
    const body = init.body ? JSON.parse(String(init.body)) : undefined
    if (init.method !== 'GET') sent.push([key, body])
    if (more[key]) return more[key](body)
    if (key === 'GET /api/info') return Response.json({ name: 'Kino' })
    if (key === 'GET /api/setup') return Response.json({ required: false, publicRegistration: true, passwordReset: true, google: false, passkeys: false, publicUrl: location.origin })
    if (key === 'GET /api/session') return Response.json({ user, termsToAccept, skin: { own: null, default: 'cinema' }, csrfToken: 'token' })
    if (key.startsWith('GET /api/legal/')) return Response.json({ html: `<h2>Tekst ${path.split('/').at(-1)}</h2>`, updatedAt: null, termsVersion: 3, termsChangedAt: '2026-12-01T10:00:00Z' })
    if (key === 'GET /api/admin/legal') return Response.json(legal)
    if (key === 'GET /api/admin/legal/alert') return Response.json({ incomplete: legal.incomplete })
    return Response.json({}, { status: 404 })
  }))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const open = (path: string) => render(<MemoryRouter initialEntries={[path]}><App /></MemoryRouter>)
const click = (name: string) => fireEvent.click(screen.getByRole('button', { name }))

test('trzy strony otwierają się bez logowania z dołu każdej strony', async () => {
  open('/')
  const footer = await screen.findByRole('contentinfo')
  await screen.findByRole('button', { name: pl.login.submit })
  for (const page of ['privacy', 'cookies', 'terms'] as const) {
    fireEvent.click(within(footer).getByRole('link', { name: pl.legal.pages[page] }))
    expect(await screen.findByRole('heading', { level: 2, name: pl.legal.pages[page] })).toBeTruthy()
    expect(await screen.findByRole('heading', { name: `Tekst ${page}?lang=pl` })).toBeTruthy()
  }
})

test('przy zakładaniu konta trzeba zaakceptować regulamin, a zmieniony w trakcie jeszcze raz', async () => {
  let version = 3
  more['POST /api/join/check'] = () => Response.json({ email: 'ola@example.test', termsVersion: version })
  more['POST /api/join'] = (body) => {
    if (body.terms !== version) return Response.json({ error: { code: 'terms_changed' } }, { status: 409 })
    user = person
    return Response.json({ csrfToken: 'token' })
  }
  open('/join#dobry')
  fireEvent.change(await screen.findByLabelText(new RegExp(`^${pl.displayName}`)), { target: { value: 'Ola' } })
  fireEvent.change(screen.getByLabelText(new RegExp(`^${pl.newPassword.label}`)), { target: { value: 'dlugie haslo 1' } })
  fireEvent.change(screen.getByLabelText(pl.newPassword.repeat), { target: { value: 'dlugie haslo 1' } })
  // Link otwiera nową kartę, więc nie gubi formularza.
  const links = screen.getByRole('navigation', { name: pl.legal.beforeAccount })
  expect(within(links).getByRole('link', { name: pl.legal.pages.terms }).getAttribute('target')).toBe('_blank')
  click(pl.join.submit)
  expect(sent.some(([key]) => key === 'POST /api/join')).toBe(false)

  version = 4
  fireEvent.click(screen.getByLabelText(pl.legal.accept))
  click(pl.join.submit)
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.terms_changed)
  await waitFor(() => expect((screen.getByLabelText(pl.legal.accept) as HTMLInputElement).checked).toBe(false))
  fireEvent.click(screen.getByLabelText(pl.legal.accept))
  click(pl.join.submit)
  await waitFor(() => expect(sent.filter(([key]) => key === 'POST /api/join').map(([, body]) => (body as { terms: number }).terms)).toEqual([3, 4]))
})

test('portal pyta o regulamin zamiast każdego ekranu, ale konto i teksty zostają dostępne', async () => {
  ;[user, termsToAccept] = [person, 3]
  more['POST /api/account/terms'] = () => {
    termsToAccept = null
    return none()
  }
  open('/no-such-page')
  expect(await screen.findByRole('heading', { name: 'Zanim wejdziesz do portalu Kino' })).toBeTruthy()
  expect(await screen.findByRole('heading', { name: /^Tekst terms/ })).toBeTruthy()
  expect(screen.getByRole('link', { name: pl.legal.toAccount }).getAttribute('href')).toBe('/account')
  click(pl.legal.continue)
  expect(sent).toEqual([])
  fireEvent.click(screen.getByLabelText(pl.legal.accept))
  click(pl.legal.continue)
  expect(await screen.findByText(pl.failure.notFound)).toBeTruthy()
  expect(sent).toEqual([['POST /api/account/terms', { version: 3 }]])

  cleanup()
  termsToAccept = 3
  open('/privacy')
  expect(await screen.findByRole('heading', { level: 2, name: pl.legal.pages.privacy })).toBeTruthy()
  expect(screen.queryByLabelText(pl.legal.accept)).toBeNull()
})

test('administrator widzi przypomnienie, wpisuje dane i zmienia tekst w jednym języku', async () => {
  user = admin
  more['PUT /api/admin/legal/operator'] = (body) => {
    legal = { ...legal, operator: body, incomplete: false }
    return none()
  }
  more['POST /api/admin/legal/preview/en'] = (body) => Response.json({ html: `${body.html}<p>Podgląd</p>`, removed: [{ kind: 'tag', name: 'script', count: 2 }] })
  more['PUT /api/admin/legal/texts/terms/en'] = (body) => {
    legal = { ...legal, texts: texts.map((text) => (text.page === 'terms' && text.language === 'en' ? { ...text, html: body.html, updatedAt: '2026-12-31T10:00:00Z' } : text)) }
    return none()
  }
  more['DELETE /api/admin/legal/texts/terms/en'] = () => {
    legal = { ...legal, texts }
    return none()
  }
  more['POST /api/admin/legal/ask-again'] = none
  open('/no-such-page')
  fireEvent.click(await screen.findByRole('link', { name: pl.legal.fillIn }))
  for (const [label, value] of [[pl.legal.name, 'Jan Zmyślony'], [pl.legal.address, 'ul. Zmyślona 1'], [pl.legal.contact, 'jan@example.test']])
    fireEvent.change(await screen.findByLabelText(new RegExp(`^${label}`)), { target: { value } })
  click(pl.legal.save)
  expect(await screen.findByText(pl.legal.saved)).toBeTruthy()
  expect(sent[0]).toEqual(['PUT /api/admin/legal/operator', { name: 'Jan Zmyślony', address: 'ul. Zmyślona 1', contact: 'jan@example.test' }])

  click(pl.legal.pages.terms)
  click(pl.newsletter.languages.en)
  const box = () => screen.getByLabelText(/^Treść \(HTML\)/) as HTMLTextAreaElement
  expect(box().value).toBe('<p>terms en</p>')
  fireEvent.change(box(), { target: { value: '<p>New</p>' } })
  click(pl.legal.preview)
  expect(await screen.findByText('Podgląd', { selector: 'p' })).toBeTruthy()
  expect(screen.getByText('script')).toBeTruthy()
  click(pl.legal.saveText)
  fireEvent.click(await screen.findByRole('button', { name: pl.legal.reset }))
  click(pl.legal.resetSure)
  await waitFor(() => expect(box().value).toBe('<p>terms en</p>'))

  // Ponowne pytanie wymaga potwierdzenia.
  click(pl.legal.askAgainButton)
  expect(sent.some(([key]) => key.endsWith('ask-again'))).toBe(false)
  click(pl.legal.askAgainSure)
  await waitFor(() => expect(sent.at(-1)).toEqual(['POST /api/admin/legal/ask-again', { version: 3 }]))
})

test('oba języki mają te same teksty', () => {
  const keys = (value: object): string[] => Object.entries(value).flatMap(([key, item]) => (typeof item === 'object' ? keys(item).map((inner) => `${key}.${inner}`) : [key.replace(/_(few|many)$/, '_other')]))
  for (const group of ['legal', 'statistics'] as const) expect([...new Set(keys(en[group]))].sort()).toEqual([...new Set(keys(pl[group]))].sort())
})
