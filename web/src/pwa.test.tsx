import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { NewVersion } from './components/NewVersion'
import i18n from './i18n'
import en from './locales/en.json'
import pl from './locales/pl.json'

// Resztę (service worker, manifest, wylogowanie) sprawdza scripts/test_pwa.sh w prawdziwym Chromium.
const reload = vi.fn()
let latest: string
beforeEach(async () => {
  await i18n.changeLanguage('pl')
  vi.useFakeTimers()
  sessionStorage.clear()
  reload.mockReset()
  latest = 'nowa'
  document.head.innerHTML = '<meta name="build" content="stara">'
  vi.spyOn(window.location, 'reload').mockImplementation(reload)
  vi.stubGlobal('fetch', vi.fn(async () => Response.json({ build: latest })))
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.restoreAllMocks()
  document.head.innerHTML = ''
})

const view = (path: string) => (
  <>
    <NewVersion screen={path} />
    <main>
      <input aria-label="pole" />
    </main>
  </>
)
const wait = () => act(() => vi.advanceTimersByTimeAsync(6 * 60_000))

test('ta sama wersja nic nie pokazuje', async () => {
  latest = 'stara'
  render(view('/'))
  await wait()
  expect(fetch).toHaveBeenCalled()
  expect(screen.queryByText(pl.install.refresh)).toBeNull()
})

test('nowa wersja czeka na koniec wypełniania, a przejście dalej wczytuje ją samo', async () => {
  const { rerender } = render(view('/account'))
  fireEvent.input(screen.getByLabelText('pole'), { target: { value: 'x' } })
  await wait()
  expect(screen.queryByText(pl.install.refresh)).toBeNull()
  expect(reload).not.toHaveBeenCalled()
  rerender(view('/movies'))
  expect(reload).toHaveBeenCalledTimes(1)
})

test('odświeżenie, które nic nie dało, nie powtarza się w kółko', async () => {
  render(view('/'))
  await wait()
  fireEvent.click(screen.getByText(pl.install.refresh))
  expect(reload).toHaveBeenCalledTimes(1)
  cleanup()
  render(view('/'))
  await wait()
  expect(screen.queryByText(pl.install.refresh)).toBeNull()
})

test('oba języki mają te same teksty', () => expect(Object.keys(en.install)).toEqual(Object.keys(pl.install)))
