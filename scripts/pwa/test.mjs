// Uruchamia go scripts/test_pwa.sh. Steruje Chromium przez jego protokół, bez dodatkowych paczek.
import { execFileSync } from 'node:child_process'
import { cpSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs'

const [site, browser, work, web, pictures] = process.argv.slice(2)
// Ten sam portal widziany z przeglądarki, która jest w sieci kontenera.
const local = 'http://localhost:8080'
const pause = (ms) => new Promise((done) => setTimeout(done, ms))
let failed = 0
const check = (name, ok, details = '') => {
  if (!ok) failed++
  console.log(`${ok ? 'OK  ' : 'BŁĄD'} ${name}${ok ? '' : ` ${typeof details === 'string' ? details : JSON.stringify(details)}`}`)
}
async function until(ask, wanted = Boolean, tries = 60) {
  let last
  for (let turn = 0; turn < tries; turn++) {
    last = await ask().catch((error) => String(error))
    if (wanted(last)) return last
    await pause(200)
  }
  return last
}
const reachable = () => until(() => fetch(`${site}/api/info`).then((reply) => reply.ok), (ok) => ok === true)
// Awaria: nginx zamyka połączenie bez odpowiedzi.
const nginx = (command) => execFileSync('docker', ['exec', web, 'sh', '-c', `cd /etc/nginx/conf.d && ${command} && nginx -s reload`], { stdio: 'ignore' })
const disconnect = async () => {
  nginx(`cp default.conf /tmp/ && echo 'server { listen 8080; return 444; }' > default.conf`)
  // nginx przełącza się chwilę po poleceniu.
  await until(() => fetch(`${site}/version.json`).then(() => 'działa', () => 'przerwane'), (state) => state === 'przerwane')
  await pause(500)
}
const connect = async () => (nginx('cp /tmp/default.conf default.conf'), await reachable())
const deploy = (version) => {
  for (const file of readdirSync(`${work}/www`)) rmSync(`${work}/www/${file}`, { recursive: true })
  cpSync(`${work}/${version}`, `${work}/www`, { recursive: true })
}
const buildOf = (version) => JSON.parse(readFileSync(`${work}/${version}/version.json`, 'utf8')).build

const problems = []
async function open({ script, agent, width = 1280, height = 800 } = {}) {
  const socket = async (address) => {
    const link = new WebSocket(address)
    await new Promise((done, stop) => ((link.onopen = done), (link.onerror = stop)))
    let id = 0
    const waiting = new Map()
    link.onmessage = ({ data }) => {
      const message = JSON.parse(data)
      if (message.id) waiting.get(message.id)?.(message)
      // Polityka bezpieczeństwa strony zgłasza naruszenia w konsoli.
      const text = message.params?.entry?.text ?? message.params?.exceptionDetails?.exception?.description
      if (text && /Content Security Policy|Error:|manifest/i.test(text)) problems.push(text)
    }
    return (method, params = {}) => new Promise((done, stop) => {
      waiting.set(++id, (message) => (message.error ? stop(new Error(`${method}: ${message.error.message}`)) : done(message.result)))
      link.send(JSON.stringify({ id, method, params }))
    })
  }
  const root = await socket((await (await fetch(`${browser}/json/version`)).json()).webSocketDebuggerUrl)
  // Osobny profil, jak u innej osoby.
  const { browserContextId } = await root('Target.createBrowserContext')
  const { targetId } = await root('Target.createTarget', { url: 'about:blank', browserContextId })
  const send = await socket(`${browser.replace('http', 'ws')}/devtools/page/${targetId}`)
  await Promise.all(['Page.enable', 'Runtime.enable', 'Log.enable', 'Network.enable'].map((method) => send(method)))
  await send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: width < 700 })
  // Portal wybiera język przeglądarki, a teksty w teście są po polsku.
  await send('Emulation.setLocaleOverride', { locale: 'pl-PL' }).catch(() => undefined)
  await send('Page.addScriptToEvaluateOnNewDocument', { source: `localStorage.getItem('language') ?? localStorage.setItem('language', 'pl'); ${script ?? ''}` })
  if (agent) await send('Emulation.setUserAgentOverride', { userAgent: agent })
  const run = async (expression) => {
    const { result, exceptionDetails } = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true, userGesture: true })
    if (exceptionDetails) throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text)
    return result.value
  }
  const go = async (path) => {
    await send('Page.navigate', { url: local + path }).catch(() => undefined)
    await pause(300)
  }
  const text = (wanted) => until(() => run('document.body.innerText'), (found) => found.includes?.(wanted))
  const click = (label) => run(`[...document.querySelectorAll('button, a')].find((item) => item.innerText.trim() === ${JSON.stringify(label)} || item.getAttribute('aria-label')?.startsWith(${JSON.stringify(label)})).click()`)
  const picture = async (name) => {
    if (!pictures) return
    mkdirSync(pictures, { recursive: true })
    writeFileSync(`${pictures}/${name}.png`, Buffer.from((await send('Page.captureScreenshot')).data, 'base64'))
  }
  return { send, run, go, text, click, picture, close: () => root('Target.disposeBrowserContext', { browserContextId }) }
}

/** Wszystko, co strona zapisała w przeglądarce. */
const stored = `(async () => {
  const caches_ = {}
  for (const name of await caches.keys()) caches_[name] = (await (await caches.open(name)).keys()).map((request) => new URL(request.url).pathname).sort()
  return { caches: caches_, workers: (await navigator.serviceWorker.getRegistrations()).map((one) => one.scope), databases: (await indexedDB.databases()).length, local: Object.keys(localStorage).sort(), session: Object.keys(sessionStorage) }
})()`
const onlyOffline = (state) => Object.keys(state.caches).length === 1 && Object.values(state.caches)[0].includes('/offline.html') && Object.values(state.caches)[0].every((path) => /^\/(offline\.html|assets\/(offline|icon)-[\w-]+\.(js|css|svg))$/.test(path))

await until(() => fetch(`${browser}/json/version`).then((reply) => reply.ok), (ok) => ok === true)
await reachable()

// Nagłówki.
const headers = async (path) => (await fetch(site + path)).headers
const entry = readdirSync(`${work}/first/assets`).find((file) => /^index-.*\.js$/.test(file))
for (const path of ['/', '/calendar', '/sw.js', '/version.json', '/manifest.pl.webmanifest', '/manifest.en.webmanifest', '/offline.html'])
  check(`${path}: przeglądarka sprawdza za każdym razem`, (await headers(path)).get('cache-control') === 'no-cache')
check('plik ze skrótem w nazwie zostaje na stałe', (await headers(`/assets/${entry}`)).get('cache-control').includes('immutable'))
const missing = await fetch(`${site}/assets/brak.js`)
check('brakujący plik nie zostaje w przeglądarce', missing.status === 404 && !missing.headers.has('cache-control'))
check('manifest ma swój typ', (await headers('/manifest.pl.webmanifest')).get('content-type').startsWith('application/manifest+json'))
check('o odpowiedziach API decyduje API', (await headers('/api/info')).get('cache-control') === 'no-store')
const policy = "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'"
for (const path of ['/', '/sw.js', '/offline.html', '/manifest.pl.webmanifest']) check(`${path}: CSP bez zmian`, (await headers(path)).get('content-security-policy') === policy)

// Instalacja.
const page = await open()
await page.go('/')
await page.text('Zaloguj')
await until(() => page.run('navigator.serviceWorker.ready.then(() => !!navigator.serviceWorker.controller)'))
const manifest = await page.send('Page.getAppManifest')
check('Chromium przyjmuje manifest', manifest.errors.length === 0 && manifest.url.endsWith('/manifest.pl.webmanifest'), manifest)
const { installabilityErrors } = await page.send('Page.getInstallabilityErrors')
// Profil testowy jest jak okno prywatne, a w nim przeglądarka nie instaluje niczego.
check('Chromium uznaje portal za możliwy do zainstalowania', installabilityErrors.every(({ errorId }) => errorId === 'in-incognito'), installabilityErrors)
for (const icon of JSON.parse(manifest.data).icons) {
  const size = await page.run(`(async () => { const image = new Image(); image.src = '${icon.src}'; await image.decode(); return image.naturalWidth + 'x' + image.naturalHeight })()`)
  check(`ikona ${icon.sizes} ${icon.purpose}`, size === icon.sizes, size)
}
check('zapisana jest tylko strona „Brak połączenia”', onlyOffline(await page.run(stored)), await page.run(stored))

// Logowanie, przeglądanie i wylogowanie.
await page.run(`fetch('/api/test/in')`)
await page.go('/')
await page.text('Kalendarz')
await page.run(`(async () => { for (const path of ['/api/covers/1', '/api/covers/1', '/api/session', '/api/home']) await fetch(path) })()`)
await page.go('/calendar')
await page.text('Kalendarz')
check('po przeglądaniu nic nie doszło', onlyOffline(await page.run(stored)), await page.run(stored))
await page.go('/api/google/callback?code=x')
await until(() => page.run('location.pathname'), (path) => path === '/ranking')
check('powrót z Google trafia do portalu', (await page.run('location.pathname')) === '/ranking' && onlyOffline(await page.run(stored)))
await page.text('Kalendarz')
await page.click('Menu użytkownika')
await pause(300)
check('bez zgody przeglądarki nie ma „Zainstaluj aplikację”', !(await page.run('document.body.innerText')).includes('Zainstaluj aplikację'))
await page.run(`(() => { const event = new Event('beforeinstallprompt', { cancelable: true }); event.prompt = async () => { window.asked = true; return { outcome: 'accepted' } }; window.dispatchEvent(event); window.stopped = event.defaultPrevented })()`)
await page.text('Zainstaluj aplikację')
check('przeglądarka nie pokaże zachęty sama', await page.run('window.stopped === true && window.asked === undefined'))
await page.picture('menu')
await page.click('Zainstaluj aplikację')
await pause(200)
check('przycisk otwiera okno instalacji i znika', await page.run(`window.asked === true && !document.body.innerText.includes('Zainstaluj aplikację')`))
const before = Date.now()
await page.click('Wyloguj')
await page.text('Zaloguj')
console.log(`     wylogowanie trwało ${Date.now() - before} ms`)
const after = await page.run(stored)
check('po wylogowaniu nie ma niczego o osobie', onlyOffline(after) && after.databases === 0 && after.local.join() === 'language' && after.session.length === 0, after)
await page.run(`fetch('/api/covers/1')`)
const covers = await page.run(`fetch('/api/test/covers').then((reply) => reply.json())`)
check('okładka znika z pamięci przeglądarki', covers.join() === 'nowa,sprawdzona,nowa', covers)

// Bez połączenia.
await disconnect()
await page.go('/calendar?m=2027-01')
// Drugi język chowa styl, który też musi pochodzić z zapisanych plików.
const offline = await until(() => page.run('document.body.innerText'), (found) => found.includes('Brak połączenia z portalem') && !found.includes('Try again'))
check('bez połączenia jest strona po polsku', offline.includes('Spróbuj ponownie') && !offline.includes('Try again'), offline)
check('adres zostaje', (await page.run('location.pathname + location.search')) === '/calendar?m=2027-01')
await page.picture('brak-polaczenia')
await page.run(`localStorage.setItem('language', 'en')`)
await page.click('Spróbuj ponownie')
await until(() => page.run('document.body.innerText'), (found) => found.includes('Try again') && !found.includes('Spróbuj'))
check('bez połączenia jest strona po angielsku', (await page.run('document.body.innerText')).includes('No connection to the portal'))
await page.run(`localStorage.setItem('language', 'pl')`)
await connect()
await page.click('Try again')
check('po powrocie połączenia działa ponowna próba', (await page.text('Zaloguj')).includes('Zaloguj'), await page.run(`performance.getEntriesByType('resource').map((one) => new URL(one.name).pathname + ' ' + one.responseStatus)`))

// Zmiana wersji.
await page.run(`fetch('/api/test/in')`)
await page.go('/')
await page.text('Kalendarz')
const build = `document.querySelector('meta[name=build]').content`
check('otwarta jest pierwsza wersja', (await page.run(build)) === buildOf('first'))
deploy('second')
// Strona sprawdza wersję najwyżej co 5 minut, więc przesuwamy jej zegar.
const later = `(() => { const now = Date.now.bind(Date), shift = (window.shift = (window.shift ?? 0) + 6 * 60000); Date.now = () => now() + (window.shift === shift ? 6 * 60000 : 0); document.dispatchEvent(new Event('visibilitychange')) })()`
await page.run(`(() => { const field = document.querySelector('main').appendChild(document.createElement('input')); field.dispatchEvent(new Event('input', { bubbles: true })); field.remove() })()`)
await page.run(later)
await pause(1000)
check('przy wypełnianym formularzu nie ma komunikatu', !(await page.run('document.body.innerText')).includes('nowa wersja'))
await page.click('Ranking')
await until(() => page.run(build), (found) => found === buildOf('second'))
check('przejście na inny ekran wczytuje nową wersję', (await page.run(build)) === buildOf('second') && (await page.run('location.pathname')) === '/ranking')
deploy('first')
await page.run(later)
check('jest informacja o nowej wersji', (await page.text('Jest nowa wersja portalu.')).includes('Odśwież'))
await page.picture('nowa-wersja')
await page.click('Odśwież')
await until(() => page.run(build), (found) => found === buildOf('first'))
check('„Odśwież” wczytuje nową wersję', (await page.run(build)) === buildOf('first'))
deploy('second')
await page.go('/')
await until(() => page.run(stored), (state) => Object.keys(state.caches ?? {}).join() === `offline-${buildOf('second')}`)
const updated = await page.run(stored)
check('nowy service worker usuwa pliki starego', onlyOffline(updated) && Object.keys(updated.caches)[0] === `offline-${buildOf('second')}`, updated)
await disconnect()
await page.go('/')
check('strona „Brak połączenia” też jest nowa', (await page.text('Wersja druga')).includes('Wersja druga'))
await connect()

// Wycofanie.
deploy('off')
await page.go('/')
await page.text('Kalendarz')
const removed = await until(() => page.run(stored), (state) => state.workers?.length === 0 && Object.keys(state.caches).length === 0)
check('wycofany service worker znika razem z plikami', removed.workers?.length === 0 && Object.keys(removed.caches).length === 0, removed)
await page.go('/ranking')
await page.text('Ranking')
await pause(1000)
check('i nie wraca', (await page.run(stored)).workers.length === 0)
await page.close()
deploy('first')

// Kolor paska systemowego.
for (const [skin, color] of [['cinema', 'rgb(42, 10, 22)'], ['poster', 'rgb(33, 56, 214)'], ['archive', 'rgb(238, 241, 236)']]) {
  await fetch(`${site}/api/test/skin/${skin}`)
  const view = await open({ width: 360 })
  await view.go('/')
  await view.text('Zaloguj')
  const bar = await until(() => view.run(`document.querySelector('meta[name=theme-color]').content`), (found) => found === color, 15)
  check(`pasek systemowy: ${skin}`, bar === color, bar)
  if (skin === 'archive') {
    await view.send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: 'dark' }] })
    const dark = await until(() => view.run(`document.querySelector('meta[name=theme-color]').content`), (found) => found === 'rgb(16, 26, 23)', 15)
    check('pasek systemowy: archive w ciemnym trybie', dark === 'rgb(16, 26, 23)', dark)
  }
  await view.close()
}
await fetch(`${site}/api/test/skin/cinema`)

// iPhone. To tylko udawany iPhone w Chromium: sprawdza nasz kod, a nie Safari.
const iphone = 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1'
const phone = await open({ agent: iphone, width: 360 })
await phone.go('/')
await phone.run(`fetch('/api/test/in')`)
await phone.go('/')
await phone.text('Menu')
await phone.click('Menu użytkownika')
check('iPhone: krótka instrukcja', (await phone.text('Zainstaluj aplikację')).includes('Zainstaluj aplikację') && (await phone.run(`document.querySelector('summary + p').textContent`)).includes('Do ekranu początkowego'))
await phone.picture('iphone')
await phone.close()
const app = await open({ agent: iphone, width: 360, script: `Object.defineProperty(navigator, 'standalone', { value: true })` })
await app.go('/')
await app.run(`fetch('/api/test/in')`)
await app.go('/')
await app.text('Menu')
const back = `document.querySelector('header button[aria-label="Wstecz"]')`
check('iPhone, aplikacja: na stronie głównej nie ma „Wstecz”', await app.run(`${back} === null`))
await app.click('Menu')
await app.click('Ranking')
await until(() => app.run(`!!${back}`))
await app.picture('iphone-aplikacja')
await app.run(`${back}.click()`)
await until(() => app.run('location.pathname'), (path) => path === '/')
check('iPhone, aplikacja: „Wstecz” wraca', (await app.run('location.pathname')) === '/')
await app.click('Menu użytkownika')
await pause(300)
check('w zainstalowanej nie ma „Zainstaluj aplikację”', !(await app.run('document.body.innerText')).includes('Zainstaluj aplikację'))
await app.close()

check('brak błędów CSP i skryptów', problems.length === 0, problems.slice(0, 3))
console.log(failed ? `Nie przeszło: ${failed}` : 'Wszystko przeszło.')
process.exit(failed ? 1 : 0)
