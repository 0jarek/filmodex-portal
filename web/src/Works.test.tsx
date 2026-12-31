import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { OtherAdaptations } from './components/OtherAdaptations'
import { WikidataCard } from './components/WikidataCard'
import i18n from './i18n'
import en from './locales/en.json'
import pl from './locales/pl.json'
import { Work } from './screens/Work'
import { Works } from './screens/Works'
import { describeWork, workLine } from './works'

const movie = { mediaId: 'm1', type: 'movie', title: 'Scrooge', originalTitle: null, year: 1951, genres: [], genreKeys: [], serverCount: 1, best: null, onVod: false, rating: null, coverUrl: null, isAnnouncement: false, isHidden: false, saved: false, seen: null, myRating: null, community: null, ask: null }
const part = (itemId: number, title: string, year: number, more: object = {}) => ({ itemId, type: 'movie', title, year, original: false, released: null, state: 'missing', watched: false, movie: null, link: `https://www.themoviedb.org/movie/${itemId}`, canTrack: true, ...more })
const work = { workId: 5, title: 'Opowieść wigilijna', author: 'Charles Dickens', kind: 'book', year: 1843, total: 3, owned: 1, isOriginal: false, parts: [
  part(9, 'Wigilijny serial', 2019, { type: 'series', link: 'https://www.themoviedb.org/tv/7' }),
  part(8, 'Tylko z IMDb', 1960, { link: 'https://www.imdb.com/title/tt0000014/', canTrack: false }),
  part(7, 'Scrooge', 1951, { state: 'here', movie, link: null, canTrack: false, original: true }),
] }
const details = { work: { titlePl: null, titleEn: null, author: null, kind: null, hidden: false, source: { titlePl: 'Opowieść wigilijna', titleEn: 'A Christmas Carol', author: 'Charles Dickens', kind: 'book', link: 'https://www.wikidata.org/wiki/Q62879' } },
  titles: [{ itemId: 7, title: 'Scrooge', year: 1951, mediaId: 'm1', broken: false, shown: true, original: false, manual: false }, { itemId: 6, title: 'Zły', year: null, mediaId: null, broken: true, shown: false, original: false, manual: false }], joined: [{ workId: 12, title: 'Kolęda prozą', author: 'Dickens' }] }

let sent: string[]
let answers: Record<string, unknown>
beforeEach(async () => {
  await i18n.changeLanguage('pl')
  sent = []
  answers = {
    '/api/works/5?lang=pl': work,
    '/api/works?lang=pl&page=1': { total: 1, page: 1, pageSize: 48, works: [{ ...work, coverUrls: [] }, { ...work, workId: 6, title: 'Funny Games', author: null, kind: 'film', coverUrls: [] }] },
    '/api/movies/m1/adaptations?lang=pl': { works: [work] },
    '/api/admin/works/5': details,
    '/api/admin/wikidata': { enabled: false, error: null, errorAt: null, pausedUntil: null, lastSuccessAt: null, titles: { checked: 0, total: 40 }, works: 0 },
  }
  vi.stubGlobal('fetch', vi.fn(async (path: string, init: RequestInit) => {
    if (init.method !== 'GET') sent.push(`${init.method} ${path} ${init.body}`)
    if (init.method === 'POST' && path === '/api/admin/works') return Response.json({ workId: 77 })
    if (init.method !== 'GET') return new Response(null, { status: 204 })
    return path in answers ? Response.json(answers[path]) : Response.json({ error: { code: 'not_found', message: '', details: [] } }, { status: 404 })
  }))
})
afterEach(cleanup)

const open = (path: string, canModerate = false) => render(<MemoryRouter initialEntries={[path]}><Routes><Route path="/works" element={<Works canModerate={canModerate} />} /><Route path="/works/:workId" element={<Work canModerate={canModerate} />} /></Routes></MemoryRouter>)

test('lista odróżnia książkę od wersji filmu zdaniem, a nie tylko ikoną', async () => {
  open('/works')
  expect((await screen.findByText('Na podstawie: Opowieść wigilijna, Charles Dickens')).closest('a')!.getAttribute('href')).toBe('/works/5')
  const film = screen.getByText('Wersje filmu: Funny Games')
  const shape = (element: Element) => element.closest('b')!.querySelector('path')!.getAttribute('d')
  expect(shape(film)).not.toBe(shape(screen.getByText(/^Na podstawie: /)))
  expect(screen.getByRole('link', { name: pl.works.seriesTab }).getAttribute('href')).toBe('/collections')
  expect(screen.queryByText(pl.works.edit.new)).toBeNull()
  // Nowa nazwa, oznaczenie beta w nagłówku i zakładce oraz zastrzeżenie pod nagłówkiem.
  expect(screen.getByRole('heading', { name: 'Ekranizacje i remaki' })).toBeTruthy()
  expect(screen.getByRole('link', { name: 'Ekranizacje i remaki beta' }).getAttribute('href')).toBe('/works')
  expect(screen.getAllByText('beta')).toHaveLength(2)
  expect(screen.getByText(pl.works.warning)).toBeTruthy()
})

test('strona dzieła: brakujący tytuł można śledzić i o niego poprosić, a oryginał jest oznaczony', async () => {
  open('/works/5')
  await screen.findByRole('heading', { name: 'Opowieść wigilijna' })
  const rows = screen.getAllByRole('listitem').filter((row) => within(row).queryByText(/Wigilijny serial|Tylko z IMDb|Scrooge/))
  expect(rows).toHaveLength(3)
  expect(within(rows[0]).getByText(pl.works.series)).toBeTruthy()
  expect(within(rows[0]).getByRole('link', { name: /Wigilijny serial/ }).getAttribute('href')).toBe(`/requests/new?${new URLSearchParams({ link: 'https://www.themoviedb.org/tv/7' })}`)
  expect(within(rows[1]).queryByRole('button')).toBeNull()
  expect(within(rows[2]).getByText(pl.works.original)).toBeTruthy()
  expect(within(rows[2]).queryByText(pl.requests.send)).toBeNull()
  fireEvent.click(within(rows[0]).getByRole('button', { name: `${pl.tracking.start}: Wigilijny serial` }))
  await within(rows[0]).findByText(pl.works.tracked)
  expect(sent).toEqual(['PUT /api/tracking {"workItem":9}'])
  expect(screen.queryByText(pl.works.edit.title)).toBeNull()
})

test('wiersz na stronie tytułu prowadzi do całej kolekcji, a bez adaptacji go nie ma', async () => {
  const { container } = render(<MemoryRouter><OtherAdaptations mediaId="m1" /></MemoryRouter>)
  expect((await screen.findByRole('link', { name: 'Pokaż wszystkie 3 tytuły' })).getAttribute('href')).toBe('/works/5')
  cleanup()
  answers['/api/movies/m1/adaptations?lang=pl'] = { works: [] }
  render(<MemoryRouter><OtherAdaptations mediaId="m1" /></MemoryRouter>)
  await new Promise((done) => setTimeout(done, 20))
  expect(container.textContent).toBe('')
  expect(screen.queryByText(pl.works.others)).toBeNull()
})

test('moderator ukrywa tytuł, poprawia opis i wydziela kolekcję', async () => {
  open('/works/5', true)
  fireEvent.click(await screen.findByText(pl.works.edit.title))
  fireEvent.click(screen.getByRole('button', { name: `${pl.works.edit.remove}: Scrooge (1951)` }))
  await waitFor(() => expect(sent).toEqual(['POST /api/admin/works/5/titles {"mediaId":"m1","itemId":7,"shown":false}']))
  expect(screen.getByText(pl.works.edit.broken)).toBeTruthy()
  fireEvent.change(screen.getAllByLabelText(pl.works.fields.author)[0], { target: { value: 'Dickens' } })
  fireEvent.click(screen.getByRole('button', { name: pl.works.edit.save }))
  await waitFor(() => expect(sent[1]).toBe('PUT /api/admin/works/5 {"titlePl":null,"titleEn":null,"author":"Dickens","kind":null,"hidden":false}'))
  fireEvent.click(screen.getByRole('button', { name: `${pl.works.edit.unjoin}: Kolęda prozą` }))
  await waitFor(() => expect(sent[2]).toBe('POST /api/admin/works/5/unjoin {"workId":12}'))
  fireEvent.click(screen.getByRole('checkbox', { name: 'Scrooge (1951)' }))
  fireEvent.change(screen.getAllByLabelText(pl.works.fields.titlePl)[1], { target: { value: 'Osobna' } })
  fireEvent.click(screen.getByRole('button', { name: pl.works.edit.splitSave }))
  await waitFor(() => expect(sent[3]).toBe('POST /api/admin/works {"titlePl":"Osobna","titleEn":null,"author":null,"kind":"book","from":5,"items":[7]}'))
})

test('ukrytą kolekcję moderator nadal może otworzyć i pokazać', async () => {
  delete answers['/api/works/5?lang=pl']
  answers['/api/admin/works/5'] = { ...details, work: { ...details.work, hidden: true } }
  open('/works/5', true)
  fireEvent.click(await screen.findByRole('button', { name: pl.works.edit.show, hidden: true }))
  await waitFor(() => expect(sent).toEqual(['PUT /api/admin/works/5 {"titlePl":null,"titleEn":null,"author":null,"kind":null,"hidden":false}']))
})

test('zgoda na Wikidatę mówi, co i dokąd wychodzi, i na początku jej nie ma', async () => {
  render(<WikidataCard onSaved={async () => undefined} />)
  const box = await screen.findByRole('checkbox', { name: pl.wikidata.enabled })
  expect((box as HTMLInputElement).checked).toBe(false)
  expect(screen.getByText(pl.wikidata.sent).textContent).toContain('query.wikidata.org')
  fireEvent.click(box)
  fireEvent.click(screen.getByRole('button', { name: pl.wikidata.save }))
  await waitFor(() => expect(sent).toEqual(['PUT /api/admin/wikidata {"enabled":true}']))
})

test('historia zmian nazywa zmianę kolekcji po ludzku', () => {
  const state = (set: Record<string, string | boolean | number | null>, titles: string[] = []) => ({ name: 'Drakula', titles, set })
  const text = (before: object, after: object, titles?: string[]) => describeWork(i18n.t, state(before as never, titles), state(after as never, titles))
  expect(text({ '5.item.7': null }, { '5.item.7': false }, ['Nosferatu'])).toBe('Kolekcja „Drakula”: usunięto Nosferatu')
  expect(text({ '5.item.7': false }, { '5.item.7': null }, ['Nosferatu'])).toBe('Kolekcja „Drakula”: dodano Nosferatu')
  expect(text({ '9.hidden': true, '5.item.7': null, '9.item.7': null }, { '9.hidden': false, '5.item.7': false, '9.item.7': true }, ['Nosferatu'])).toBe('Kolekcja „Drakula”: przeniesiono Nosferatu; pokazano')
  expect(text({ '6.joinedTo': null }, { '6.joinedTo': 5 })).toBe('Kolekcja „Drakula”: połączono z inną kolekcją')
  expect(text({ '5.kind': null }, { '5.kind': 'comic' })).toBe('Kolekcja „Drakula”: Rodzaj: z Wikidaty → komiks')
})

test('oba języki mają te same teksty', () => {
  const keys = (value: unknown, path = ''): string[] => (typeof value === 'object' && value ? Object.entries(value).flatMap(([key, inner]) => keys(inner, `${path}.${key}`)) : [path.replace(/_(one|few|many|other)$/, '')])
  for (const group of ['works', 'wikidata'] as const) expect(new Set(keys(en[group]))).toEqual(new Set(keys(pl[group])))
  expect(workLine(i18n.t, { title: 'X', author: null, kind: 'play' })).toBe('Na podstawie: X')
})
