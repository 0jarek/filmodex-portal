import { readFileSync } from 'node:fs'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import sources from '../../src/Filmodex.Api/Ratings/RatingSource.cs?raw'
import { Rating } from './components/Rating'
import { RatingSignsCard } from './components/RatingSignsCard'
import { SourceScore } from './components/SourceSign'
import i18n from './i18n'
import en from './locales/en.json'
import pl from './locales/pl.json'
import { refreshSigns, signs } from './signs'

const image = 'data:image/webp;base64,AAAA'
let own: { source: string; image: string }[]
let asked: string[]
let refusal: Response | undefined
beforeEach(async () => {
  await i18n.changeLanguage('pl')
  own = []
  asked = []
  refusal = undefined
  vi.stubGlobal('fetch', vi.fn(async (path: string, init: RequestInit) => {
    asked.push(`${init.method} ${path}`)
    if (path === '/api/ratings/signs') return Response.json({ maxBytes: 100, signs: own })
    if (refusal) return refusal
    const source = path.split('/')[5]
    own = own.filter((sign) => sign.source !== source)
    if (init.method === 'POST') own.push({ source, image })
    return new Response(null, { status: 204 })
  }))
  await refreshSigns()
  asked = []
})
afterEach(cleanup)

test('każde źródło, które zna portal, ma znak, nazwę w obu językach i kolor', () => {
  const known = [...sources.split('RatingSource[] All')[1].split('];')[0].matchAll(/new\("(\w+)"/g)].map(([, name]) => name)
  expect(known.length).toBeGreaterThan(10)
  expect([...Object.keys(signs), 'tmdb'].sort()).toEqual([...known].sort())
  for (const texts of [pl, en]) expect(Object.keys(texts.ratingSources).sort()).toEqual([...known, 'jellyfin'].sort())
  const variables = readFileSync('src/styles/variables.css', 'utf8')
  for (const { color } of Object.values(signs)) expect(variables).toContain(`${color.slice(4, -1)}: #`)
  // Dwa źródła nigdy nie mają tego samego rysunku.
  expect(new Set(Object.values(signs).map((sign) => sign.shapes.join())).size).toBe(Object.keys(signs).length)
})

const score = (source: string) => ({ source, value: 8, scale: 10, votes: 1200 })

test('znak stoi obok oceny i nazwy, a logo TMDB samo jest nazwą', () => {
  const { container } = render(<><p><SourceScore rating={score('popcorn')} votes /></p><p><SourceScore rating={score('tmdb')} /></p><Rating rating={{ value: 7, source: 'tmdb', votes: 1200 }} /><p><SourceScore rating={score('nowe')} /></p></>)
  const [popcorn, tmdb, unknown] = container.querySelectorAll('p')
  expect(popcorn.textContent!.replace(/\s/g, ' ')).toBe(`80%${pl.ratingSources.popcorn}, 1200 głosów`)
  expect(popcorn.querySelector('[aria-hidden] svg path')!.getAttribute('d')).toBe(signs.popcorn.shapes[0])
  expect([tmdb.textContent, tmdb.querySelector('img')!.alt]).toEqual(['8,0/10', 'TMDB'])
  expect(unknown.textContent).toBe('8,0/10nowe')
  expect(screen.getByText('Ocena:').parentElement!.textContent!.replace(/\s/g, ' ')).toBe('Ocena:7,01200 głosów')
})

test('administrator wgrywa obrazek i wraca do znaku portalu', async () => {
  const { container } = render(<RatingSignsCard />)
  expect(screen.getByText(pl.ratingSigns.rights)).toBeTruthy()
  fireEvent.change(screen.getByLabelText(pl.ratingSigns.source), { target: { value: 'tmdb' } })
  expect(screen.queryByRole('button', { name: pl.ratingSigns.remove })).toBeNull()

  fireEvent.change(container.querySelector('input[type=file]')!, { target: { files: [new File(['x'.repeat(101)], 'duzy.png')] } })
  await screen.findByText(pl.errors.avatar_too_large)
  expect(asked).toEqual([])

  fireEvent.change(container.querySelector('input[type=file]')!, { target: { files: [new File(['x'], 'logo.png')] } })
  await screen.findByText(pl.ratingSigns.saved)
  expect(asked).toEqual(['POST /api/admin/ratings/signs/tmdb/file', 'GET /api/ratings/signs'])
  expect(container.querySelector('img[data-source=tmdb]')!.getAttribute('src')).toBe(image)
  // Wgrany obrazek może nie mieć napisu, więc wraca nazwa.
  const { container: name } = render(<SourceScore rating={score('tmdb')} />)
  expect(name.textContent).toBe('8,0/10TMDB')

  fireEvent.click(screen.getByRole('button', { name: pl.ratingSigns.remove }))
  await screen.findByText(pl.ratingSigns.removed)
  expect(name.textContent).toBe('8,0/10')
})

test('odrzucony plik niczego nie zmienia', async () => {
  const { container } = render(<RatingSignsCard />)
  refusal = Response.json({ error: { code: 'invalid_image' } }, { status: 422 })
  fireEvent.change(container.querySelector('input[type=file]')!, { target: { files: [new File(['x'], 'zly.png')] } })
  await waitFor(() => expect(screen.getByRole('alert').textContent).toContain(pl.errors.invalid_image))
  expect(container.querySelector('img[src^="data:"]')).toBeNull()
  expect(screen.getByText(pl.ratingSigns.ours)).toBeTruthy()
})
