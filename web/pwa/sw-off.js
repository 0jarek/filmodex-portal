// Wycofuje service worker: kasuje to, co zapisał, i wyrejestrowuje się. Samo usunięcie pliku sw.js zostawiłoby stary w przeglądarkach.
self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', (event) => {
  event.waitUntil(caches.keys().then((names) => Promise.all(names.map((name) => caches.delete(name)))).then(() => self.registration.unregister()))
})
