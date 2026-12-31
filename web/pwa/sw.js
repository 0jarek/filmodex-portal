// Service worker portalu. Wstawia go do budowania wtyczka web/pwa/plugin.ts.
// Przechowuje wyłącznie stronę „Brak połączenia” z jej plikami. Odpowiedzi API, okładki, adresy i dane osób nigdy tu nie trafiają,
// bo z jednego urządzenia może korzystać kilka osób. Nie dodawaj tu zapisu niczego innego.
const cacheName = 'offline-__BUILD__'
const files = __FILES__

self.addEventListener('install', (event) => {
  // Z pominięciem zwykłej pamięci przeglądarki, żeby nie zapisać poprzedniej wersji.
  const saved = caches.open(cacheName).then((cache) => cache.addAll(files.map((file) => new Request(file, { cache: 'reload', credentials: 'omit' }))))
  // Nie ma tu plików aplikacji, więc nowa wersja może od razu zastąpić starą.
  event.waitUntil(saved.then(() => self.skipWaiting()))
})

self.addEventListener('activate', (event) => {
  const cleaned = caches.keys().then((names) => Promise.all(names.filter((name) => name !== cacheName).map((name) => caches.delete(name))))
  event.waitUntil(cleaned.then(() => self.clients.claim()))
})

async function page(request) {
  try {
    // Przy zmianie sieci, na przykład z Wi-Fi na komórkową, pierwsza próba bywa przerwana, a druga już działa.
    return await fetch(request).catch(() => new Promise((done) => setTimeout(done, 500)).then(() => fetch(request)))
  } catch {
    return (await caches.match('/offline.html')) ?? Response.error()
  }
}

self.addEventListener('fetch', (event) => {
  const { method, mode, url } = event.request
  const { origin, pathname } = new URL(url)
  if (method !== 'GET' || origin !== self.location.origin || /^\/api(\/|$)/i.test(pathname)) return
  // Strona zawsze pochodzi z serwera. Zapasowa jest dopiero wtedy, gdy nie ma połączenia.
  if (mode === 'navigate') event.respondWith(page(event.request))
  else if (pathname !== '/offline.html' && files.includes(pathname)) event.respondWith(caches.match(pathname).then((saved) => saved ?? fetch(event.request)))
})
