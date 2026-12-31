import { act, renderHook } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { useLoad } from './useAction'

/** Pytania w kolejności wysłania. Test sam decyduje, które odpowiada pierwsze. */
let asked: { path: string; answer: (data: string) => Promise<void>; fail: () => Promise<void> }[] = []

beforeEach(() => {
  asked = []
  vi.stubGlobal('fetch', (path: string) => new Promise((resolve) => {
    const send = (status: number, body: unknown) => act(async () => resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })))
    asked.push({ path, answer: (data) => send(200, data), fail: () => send(500, { error: { code: 'unknown' } }) })
  }))
})
afterEach(() => vi.unstubAllGlobals())

const load = (keep: boolean) => renderHook(({ path }) => useLoad<string>(path, keep), { initialProps: { path: '/a' } })

test.each([true, false])('spóźnione odświeżenie poprzedniego adresu nie zmienia widoku (keep: %s)', async (keep) => {
  const { result, rerender } = load(keep)
  await asked[0].answer('A')
  let finished = 0
  act(() => void result.current.reload().then(() => finished++))
  rerender({ path: '/b' })
  await asked[2].answer('B')
  expect(result.current.data).toBe('B')
  await asked[1].answer('stare A')
  expect(result.current.data).toBe('B')
  // Kto czekał na odświeżenie, nie zawiśnie.
  expect(finished).toBe(1)
})

test.each([true, false])('z dwóch odpowiedzi spod jednego adresu zostaje nowsza (keep: %s)', async (keep) => {
  const { result } = load(keep)
  await asked[0].answer('pierwsze')
  const ends: string[] = []
  act(() => void result.current.reload().then(() => ends.push('starsze')))
  act(() => void result.current.reload().then(() => ends.push('nowsze')))
  await asked[2].answer('nowsze')
  await asked[1].fail()
  expect(result.current.data).toBe('nowsze')
  expect(result.current.alert).toBe(false)
  expect(ends).toEqual(['nowsze', 'starsze'])
})

test('odświeżenie zaczęte przy poprzednim adresie pyta już o nowy, a jego błąd dostaje ten, kto o nie prosił', async () => {
  const { result, rerender } = load(false)
  await asked[0].answer('A')
  const old = result.current.reload
  rerender({ path: '/b' })
  await asked[1].answer('B')
  let problem: unknown
  act(() => void old().catch((error) => (problem = error)))
  expect(asked[2].path).toBe('/b')
  await asked[2].fail()
  expect(problem).toBeTruthy()
  expect(result.current.data).toBe('B')
})
