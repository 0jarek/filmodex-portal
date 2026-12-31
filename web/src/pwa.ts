import { useEffect, useRef, useState, useSyncExternalStore } from 'react'
import i18n from './i18n'

/** Okno instalacji, które podaje Chrome i Edge. TypeScript go nie zna. */
interface InstallPrompt extends Event {
  prompt: () => Promise<{ outcome: 'accepted' | 'dismissed' }>
}

const build = () => document.querySelector<HTMLMetaElement>('meta[name=build]')

/** Czy portal działa we własnym oknie, a nie w karcie przeglądarki. */
const isInstalled = () => ('standalone' in navigator && navigator.standalone === true) || window.matchMedia('(display-mode: standalone)').matches
/** iPad przedstawia się jako Mac, ale ma ekran dotykowy. */
const isApple = () => /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1)

/** Na iPhonie i iPadzie zainstalowana aplikacja nie ma przycisku Wstecz. */
export const needsBack = () => isInstalled() && isApple()

let prompt: InstallPrompt | null = null
const listeners = new Set<() => void>()
const setPrompt = (next: InstallPrompt | null) => {
  prompt = next
  listeners.forEach((listener) => listener())
}

/** Raz, przy starcie strony: język manifestu, zgoda na instalację i service worker. */
export function startPwa() {
  const showManifest = () => {
    const link = document.querySelector<HTMLLinkElement>('link[rel=manifest]') ?? document.head.appendChild(Object.assign(document.createElement('link'), { rel: 'manifest' }))
    link.href = `/manifest.${i18n.language}.webmanifest`
  }
  showManifest()
  i18n.on('languageChanged', showManifest)

  window.addEventListener('beforeinstallprompt', (event) => {
    // Bez tego przeglądarka sama pokazałaby zachętę.
    event.preventDefault()
    setPrompt(event as InstallPrompt)
  })
  window.addEventListener('appinstalled', () => setPrompt(null))

  // Przeglądarka daje service worker tylko przy HTTPS i na localhost. W trybie programisty nie ma pliku sw.js.
  if (!('serviceWorker' in navigator) || !build()?.dataset.serviceWorker?.match(/^(on|off)$/)) return
  const { serviceWorker } = navigator
  const keep = async () => {
    // Wycofany service worker sam się wyrejestruje, trzeba go tylko pobrać tam, gdzie był poprzedni.
    if (build()?.dataset.serviceWorker === 'on' || (await serviceWorker.getRegistration('/'))) await serviceWorker.register('/sw.js', { scope: '/', updateViaCache: 'none' })
  }
  // Bez service workera portal działa tak samo, brakuje tylko strony „Brak połączenia”.
  window.addEventListener('load', () => void keep().catch(() => undefined))
}

/** Jak można tu zainstalować portal: oknem przeglądarki, ręcznie (iPhone i iPad) albo wcale (null). */
export function useInstall() {
  const ready = useSyncExternalStore((listener) => {
    listeners.add(listener)
    return () => listeners.delete(listener)
  }, () => prompt)
  if (isInstalled()) return null
  if (ready) {
    return async () => {
      // Okna można użyć tylko raz. Po rezygnacji przeglądarka sama zdecyduje, kiedy dać następne.
      setPrompt(null)
      await ready.prompt()
    }
  }
  return isApple() && window.isSecureContext ? ('manual' as const) : null
}

const tried = 'filmodex.build'
const checkEvery = 5 * 60_000

/**
 * Czy serwer ma już nowszą wersję strony niż ta otwarta. Wtedy przejście na inny ekran wczytuje ją samo.
 * Wartość jest false, dopóki ktoś wypełnia formularz.
 */
export function useNewVersion(screen: string) {
  const [found, setFound] = useState<string>()
  const [editing, setEditing] = useState(false)
  const checked = useRef(Date.now())
  const shown = useRef(screen)

  useEffect(() => {
    const mine = build()?.content
    // Przy uruchomieniu bez budowania nie ma numeru.
    if (!mine || mine.startsWith('__')) return
    const check = async () => {
      if (document.hidden || Date.now() - checked.current < checkEvery) return
      checked.current = Date.now()
      try {
        const reply = await fetch('/version.json', { cache: 'no-store' })
        const { build: latest } = (await reply.json()) as { build?: unknown }
        // Gdy odświeżenie nie dało tej wersji, bo coś po drodze trzyma starą stronę, kolejne też jej nie da.
        if (typeof latest === 'string' && sessionStorage.getItem(tried) !== latest) setFound(latest === mine ? undefined : latest)
      } catch {
        // Brak połączenia albo właśnie trwa wdrożenie. Następne sprawdzenie za chwilę.
      }
    }
    const timer = setInterval(() => void check(), checkEvery)
    document.addEventListener('visibilitychange', check)
    return () => {
      clearInterval(timer)
      document.removeEventListener('visibilitychange', check)
    }
  }, [])

  useEffect(() => {
    // Wpisany tekst, zaznaczone pole i wybrany plik. Ekran uznajemy za wypełniany do przejścia na inny.
    const typing = (event: Event) => event.target instanceof Element && event.target.closest('main') && setEditing(true)
    document.addEventListener('input', typing)
    document.addEventListener('change', typing)
    return () => {
      document.removeEventListener('input', typing)
      document.removeEventListener('change', typing)
    }
  }, [])

  const refresh = () => {
    if (found) sessionStorage.setItem(tried, found)
    window.location.reload()
  }

  useEffect(() => {
    if (shown.current === screen) return
    shown.current = screen
    setEditing(false)
    if (found) refresh()
  }, [screen])

  return { ready: !!found && !editing, refresh }
}
