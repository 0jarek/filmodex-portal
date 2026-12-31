import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import type { Plugin } from 'vite'

const read = (path: string) => readFileSync(new URL(path, import.meta.url))

/** Nazwy ikon w src/assets/pwa. Maskowana ma tło do krawędzi, bo telefon sam przycina ją do swojego kształtu. */
const icons = [
  { file: 'icon-192.png', sizes: '192x192', purpose: 'any' },
  { file: 'icon-512.png', sizes: '512x512', purpose: 'any' },
  { file: 'icon-maskable-512.png', sizes: '512x512', purpose: 'maskable' },
]

const texts = {
  pl: { description: 'Filmy i seriale: co jest na Twoich serwerach, co obejrzeć i kiedy premiery.', shortcuts: { '/search': 'Szukaj', '/calendar': 'Kalendarz', '/suggestions': 'Co obejrzeć' } },
  en: { description: 'Films and series: what is on your servers, what to watch and upcoming premieres.', shortcuts: { '/search': 'Search', '/calendar': 'Calendar', '/suggestions': 'What to watch' } },
}

/**
 * Pliki aplikacji instalowanej z przeglądarki: manifest po polsku i angielsku, service worker i numer wersji.
 * SERVICE_WORKER=off buduje w miejsce service workera plik, który wycofuje go z przeglądarek.
 */
export function pwa(): Plugin {
  const enabled = process.env.SERVICE_WORKER !== 'off'
  return {
    name: 'filmodex-pwa',
    apply: 'build',
    enforce: 'post',
    generateBundle(_, bundle) {
      const page = bundle['index.html']
      const offline = bundle['offline.html']
      if (page?.type !== 'asset' || offline?.type !== 'asset') throw new Error('Brak index.html albo offline.html w wyniku budowania.')

      const images = icons.map(({ file, ...icon }) => ({ ...icon, type: 'image/png', src: `/${this.getFileName(this.emitFile({ type: 'asset', name: file, source: read(`../src/assets/pwa/${file}`) }))}` }))
      const manifests = Object.entries(texts).map(([lang, { description, shortcuts }]) => [`manifest.${lang}.webmanifest`, JSON.stringify({
        id: '/', start_url: '/', scope: '/', display: 'standalone', name: 'Filmodex', short_name: 'Filmodex', lang, dir: 'ltr', description,
        // Kolory ikony. Pasek systemowy w kolorze skórki ustawia strona (theme-color).
        background_color: '#2a0a16', theme_color: '#2a0a16', categories: ['entertainment'], icons: images,
        shortcuts: Object.entries(shortcuts).map(([url, name]) => ({ name, url, icons: [images[0]] })),
      })] as const)

      const offlineHtml = String(offline.source)
      const files = ['/offline.html', ...new Set(offlineHtml.match(/\/assets\/[\w.-]+/g))]
      const worker = String(read(enabled ? './sw.js' : './sw-off.js'))
      // Nazwy plików zawierają skrót treści, więc razem mówią, czy cokolwiek się zmieniło.
      const build = createHash('sha256').update(JSON.stringify([Object.keys(bundle).sort(), String(page.source), offlineHtml, manifests, worker])).digest('hex').slice(0, 16)

      page.source = String(page.source).replace('__BUILD__', build).replace('__SERVICE_WORKER__', enabled ? 'on' : 'off')
      for (const [fileName, source] of manifests) this.emitFile({ type: 'asset', fileName, source })
      this.emitFile({ type: 'asset', fileName: 'version.json', source: JSON.stringify({ build }) })
      this.emitFile({ type: 'asset', fileName: 'sw.js', source: worker.replace('__BUILD__', build).replace('__FILES__', JSON.stringify(files)) })
    },
  }
}
