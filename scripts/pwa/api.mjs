// Atrapa API do testu aplikacji: tylko tyle, ile potrzebuje logowanie, wylogowanie i strona główna. Zmyślone dane.
import http from 'node:http'
const user = { email: 'a@example.org', displayName: 'Ala', isMainAdmin: false, canModerate: false, managesServers: false, testAdminEnabled: false, isTestAccount: false, avatar: null }
let skin = 'cinema'
let covers = []
http.createServer((q, r) => {
  const p = q.url.split('?')[0]; const signed = (q.headers.cookie ?? '').includes('s=1')
  const json = (o, h = {}, c = 200) => { r.writeHead(c, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store', ...h }); r.end(o === null ? undefined : JSON.stringify(o)) }
  if (p === '/api/skin.js') { r.writeHead(200, { 'Content-Type': 'text/javascript', 'Cache-Control': 'no-store' }); return r.end(`document.documentElement.dataset.skin='${skin}'`) }
  if (p.startsWith('/api/test/skin/')) { skin = p.split('/').pop(); return json({}) }
  if (p === '/api/test/in') { return json({}, { 'Set-Cookie': 's=1; Path=/' }) }
  // Powrót z Google: API odsyła na ekran portalu.
  if (p === '/api/google/callback') { r.writeHead(302, { Location: '/ranking' }); return r.end() }
  if (p === '/api/info') return json({ name: 'Filmodex' })
  if (p === '/api/setup') return json({ needsAdmin: false, google: false, passwordReset: false, publicRegistration: false })
  if (p === '/api/session' && q.method === 'DELETE') { return json(null, { 'Set-Cookie': 's=; Path=/; Max-Age=0', 'Clear-Site-Data': '"cache"' }, 204) }
  if (p === '/api/session') return json({ user: signed ? user : null, skin: { own: skin, default: skin }, csrfToken: 'x' })
  if (p === '/api/home') return json({ hasTitles: true, hasServer: true, featured: null, sections: [] })
  if (p === '/api/notices/count' || p === '/api/notices/unread') return json({ unread: 0, newRequests: 0 })
  if (p === '/api/test/covers') return json(covers)
  if (p.startsWith('/api/covers/')) {
    covers.push(q.headers['if-none-match'] ? 'sprawdzona' : 'nowa')
    r.writeHead(q.headers['if-none-match'] ? 304 : 200, { 'Content-Type': 'image/svg+xml', 'Cache-Control': 'private, no-cache', ETag: '"1"' }); return r.end(q.headers['if-none-match'] ? undefined : '<svg xmlns="http://www.w3.org/2000/svg"/>') }
  json({ error: { code: 'not_found', message: '', details: [] } }, {}, 404)
}).listen(8080)
