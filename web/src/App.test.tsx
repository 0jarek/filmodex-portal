import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import type { InstanceStatus, User } from './api'
import { App } from './App'
import { readyAvatars } from './avatars'
import { addDays, addMonths, weeksOf } from './calendar'
import i18n from './i18n'
import en from './locales/en.json'
import current from './version.json'
import pl from './locales/pl.json'
import { skins } from './skins'
import { sortCrew } from './crew'
import { doubtText, parse, sentence, type Filter } from './files'
import { formatDuration, formatLength, rangeName } from './format'

const admin: User = { email: 'admin@example.test', displayName: 'Szef', managesServers: true, isMainAdmin: true, canModerate: true, testAdminEnabled: false, isTestAccount: false, avatar: null }

const tile = { mediaId: 'm-1', type: 'movie', title: 'Diuna', originalTitle: 'Dune', year: 2021, genres: ['Sci-Fi'], genreKeys: ['science_fiction'], serverCount: 2, best: { server: 'Salon', width: 3840, height: 1600 }, onVod: true, rating: { value: 8.1, source: 'tmdb', votes: 12000 }, coverUrl: null, isAnnouncement: false, isHidden: false, saved: false }

/** Strona główna z jednym tytułem w każdej części. */
const home = {
  hasTitles: true, hasServer: true, featured: null as object | null,
  sections: [
    { id: 'newMovies', items: [{ movie: tile, addedAt: new Date().toISOString(), episodes: null }, { movie: { ...tile, mediaId: 'm-9', title: 'Druga nowość', rating: { value: 6.4, source: 'tmdb', votes: 10 } }, addedAt: new Date().toISOString(), episodes: null }] },
    { id: 'newSeries', items: [{ movie: { ...tile, mediaId: 's-1', type: 'series', title: 'Seans' }, addedAt: '2020-01-02T12:00:00Z', episodes: { count: 1, all: false, season: 2, number: 3 } }] },
    { id: 'watchlist', items: [{ movie: { ...tile, mediaId: 'm-7', title: 'Wymarzony', saved: true }, addedAt: new Date().toISOString(), episodes: null }] },
    { id: 'zNowszegoApi', items: [{ movie: tile, addedAt: null, episodes: null }] },
    { id: 'elsewhere', items: [{ movie: { ...tile, mediaId: 'm-8', title: 'Cudzy', best: null, serverCount: 0, onVod: false }, addedAt: new Date().toISOString(), episodes: null }] },
  ],
}

const movie = {
  mediaId: 'm-1',
  type: 'movie',
  endYear: null,
  seriesStatus: null,
  seasons: null as object[] | null,
  saved: false,
  title: 'Diuna',
  originalTitle: 'Dune',
  year: 2021,
  coverUrl: '/api/covers/abc',
  runtimeMinutes: 155,
  rating: { value: 7.8, source: 'jellyfin', votes: null } as object,
  countries: ['PL', 'SUHH', 'Kraina Czarów'],
  detailsLanguage: 'en',
  overview: 'Spice.',
  genres: ['Sci-Fi', 'Kino drogi'], genreKeys: ['science_fiction', 'kino drogi'],
  ageRating: null,
  people: [{ personId: 5, name: 'Denis', role: 'director', character: null }, { personId: null, name: 'Zendaya', role: 'actor', character: 'Chani' }, { personId: null, name: 'Ola Puder', role: 'crew', character: 'Makeup Artist' }],
  collection: { collectionId: 7, name: 'Diuny' },
  trailer: { service: 'youtube', url: 'https://www.youtube.com/watch?v=abcdefg', language: 'pl' },
  vod: {
    status: 'available', country: 'PL', checkedAt: '2026-12-26T10:00:00Z', link: 'https://www.themoviedb.org/movie/1/watch?locale=PL',
    offers: [{ kind: 'flatrate', services: [{ name: 'Serwis A', logoUrl: '/api/vod-logos/a.jpg' }, { name: 'Serwis B', logoUrl: null }] }, { kind: 'buy', services: [{ name: 'Serwis C', logoUrl: null }] }],
  } as object,
  servers: [{
    instanceId: 'id-2', name: 'Strych', lastSyncAt: null, stale: false, displayOrder: null,
    copies: [{ id: 0, library: 'Stare', width: null, height: null, videoRange: 'SDR', videoCodec: null, edition: null, audio: [], subtitles: [] }],
  }, {
    instanceId: 'id-1', name: 'Salon', lastSyncAt: '2026-12-20T10:00:00Z', stale: true, displayOrder: null,
    copies: [{
      id: 1, library: 'Filmy', width: 3840, height: 1600, videoRange: 'HDR10', videoCodec: 'hevc', edition: null,
      audio: [
        { language: 'eng', codec: 'truehd', channels: 8 }, { language: 'pol', codec: 'ac3', channels: 6 },
        { language: 'pol', codec: 'aac', channels: 2 }, { language: null, codec: 'wma-x', channels: 3 },
      ],
      subtitles: [{ language: 'eng' }, { language: null }, { language: 'pol' }, { language: 'eng' }],
    }],
  }],
}

const group = {
  instanceId: 'id-1', instanceName: 'Salon', key: 'title::plik', type: 'movie', reason: 'missing_id', title: 'Plik.1080p', originalTitle: null,
  year: null, language: 'pl', ids: { imdb: null, tmdb: null, tvdb: null }, copies: 2, decided: false,
}

const entry = {
  historyId: 'h-1', at: '2026-12-26T10:00:00Z', user: 'admin@example.test', instance: null, mediaId: 'm-1', movieTitle: 'Diuna', action: 'edit',
  field: 'year', language: '', old: { value: 2020, manual: false }, new: { value: 2021, manual: true }, undone: false, canUndo: true,
}

const tmdb = {
  paused: false, batchLimit: 100, error: null, errorAt: null, pausedUntil: null, lastSuccessAt: '2026-12-26T10:00:00Z',
  titles: { total: 20, done: 5, unknown: 1, failed: 0, noId: 1, waiting: 15 }, logos: { total: 4, ready: 3 }, scans: [] as object[],
}

const backups = {
  settings: { enabled: false, weekday: null, hour: 3, minute: 0, timeZone: 'Europe/Warsaw', daily: 7, weekly: 4, monthly: 6 },
  folder: { status: 'ok', freeBytes: 5_000_000_000, totalBytes: 9_000_000_000, sameDisk: false, accepting: false }, problem: null as string | null, nextAt: null, keysSaved: true, runs: [] as object[],
  pictures: { kind: 'folder', problem: null as string | null, count: 3, bytes: 300_000, waiting: 0 },
}

const rankingChoice = {
  sources: [{ source: 'imdb', movie: 4000, series: 400, fromMdblist: { movie: false, series: false } }, { source: 'community', movie: 2, series: 0, fromMdblist: { movie: false, series: false } }, { source: 'trakt', movie: 30, series: 5, fromMdblist: { movie: true, series: true } }],
  total: { movie: 5000, series: 500 }, by: ['imdb'], minVotes: null as number | null, communityVotes: 3,
}
const imdbFile = { enabled: false, result: null as string | null, triedAt: null as string | null, checkedAt: null as string | null, nextAt: '2026-12-26T10:00:00Z', titles: 0, withId: 20 }
const mdblist = {
  enabled: false, paused: false, error: null, errorAt: null, pausedUntil: null, lastSuccessAt: '2026-12-26T10:00:00Z', queueLimit: 0, reserveLimit: 200, minHours: 24,
  defaults: { queueLimit: 0, reserveLimit: 200, minHours: 24 }, accountLimit: 1000, accountLeft: 950, resetsAt: '2026-12-27T00:00:00Z', queueUsed: 0, reserveUsed: 12, otherUsed: 38,
  titles: { total: 20, noId: 1, checked: 8, found: 7, waiting: 2 },
}

/** Teksty wspólne dla TMDB i TVDB. */
const filled = (text: string, service = 'TMDB') => text.replaceAll('{{service}}', service)

const seriesNumbers = { type: 'series', titles: 3, files: 60, withoutOverview: 0, withoutCover: 0 }
const numbers = (titles: number, files: number, pending = 0) => ({ types: [{ type: 'movie', titles, files, withoutOverview: 1, withoutCover: 2 }], pending, ignored: 0, waitingForSeries: 0, changedAt: null })
const libraries = {
  libraries: [{ libraryId: 'b-1', name: 'Filmy', numbers: numbers(4, 5, 2) }, { libraryId: 'b-2', name: 'Dla dzieci', numbers: numbers(0, 0) },
    { libraryId: 'b-3', name: 'Seriale', numbers: { ...numbers(0, 0), types: [seriesNumbers], waitingForSeries: 7 } }],
  total: numbers(4, 5, 2), covers: { total: 4, ready: 1, rejected: 1 }, descriptions: false, inCatalog: true,
  lastSync: { runningSince: null, startedAt: '2026-12-26T10:00:00Z', finishedAt: '2026-12-26T10:01:00Z', isComplete: true, hasDetails: true, received: 9, accepted: 5, pending: 2, outdated: 0, removed: 0, removalSkipped: false, skipped: { unsupported_type: 1, cos_nowego: 1 } },
}

const scan = {
  scanId: 's-1', server: 'Salon', state: 'stopped', mode: 'normal', dailyLimit: null, hourFrom: null, hourTo: null, reason: 'rate_limited',
  stoppedAt: '2026-12-26T10:00:00Z', resumeAt: null, total: 5000, left: 3000, finishedAt: null, secondsLeft: 1560, isMeasured: false,
  estimates: { normal: 1560, slow: 3000, very_slow: 30000 },
}

const ownSubscriptions = { enabled: true, country: 'PL', visibility: 'me', free: false, services: [] as object[], own: [] as string[], gone: [] as object[] }
const premiereSettings = {
  tmdb: true, enabled: true, countries: [] as string[], vodCountry: 'PL', allCountries: ['DE', 'PL'], months: 6, movieLimit: 40, seriesLimit: 30,
  platforms: [{ id: 'netflix', name: 'Netflix', enabled: true }, { id: 'prime', name: 'Prime Video', enabled: false }],
  found: { movies: 12, series: 3, searchedAt: null, waiting: 0 }, cost: { searches: 11, refreshes: 90, perCountry: 4, titles: 490 },
}
const avatarState = { kind: null as string | null, visibility: 'me', maxBytes: 10 * 1024 * 1024, google: 'off', download: null as string | null }
const mine = { history: null, parts: [], linkedServers: [], hearts: [], rating: null, community: null, people: { count: 0, names: [], ids: [] } }
const seen = { watched: false, inProgress: false, episodes: 0, total: null, listed: false, percent: null, playedAt: null, lastAt: null }
const linkedServer = { instanceId: 'id-1', name: 'Salon', link: { linkId: 'l-1', linkedAt: '2026-12-26T10:00:00Z', byServer: true, notice: true }, past: [] }

function serve(options: { user?: User | null; setup?: boolean; mail?: boolean; extra?: object; tmdb?: object; alert?: string; tvdb?: object; tvdbAlert?: string; confirmed?: boolean; status?: InstanceStatus; skin?: string | null; refresh?: object; libraries?: object; instance?: object; groups?: object[]; home?: object; backups?: { problem?: string | null; pictures?: { problem?: string | null; [key: string]: unknown }; [key: string]: unknown }; phrase?: object; rescue?: object; movies?: object; searches?: { saved: object[]; recent: object[] }; mine?: object; links?: object[]; entries?: object[]; more?: Record<string, (body: any) => Response> }) {
  let searches = options.searches ?? { saved: [], recent: [] }
  let links = options.links ?? []
  let status = options.status
  let assigned = false
  const skin = { own: options.skin ?? null, default: 'cinema' }
  let vod = { enabled: false, country: 'PL' }
  let fields = ['genres']
  let user = options.user ?? null
  let secondStep = false
  let watched = [{ ...tile, saved: true }, { ...tile, mediaId: 'm-2', title: 'Ukryty', serverCount: 0, best: null, onVod: false, isHidden: true, saved: true }]
  const security = { hasPassword: true, totp: false, recoveryCodesLeft: 0, googleEmail: null, passkeys: [], confirmed: options.confirmed ?? false }
  let groups: object[] = options.groups ?? [{ item: group, candidates: [] }]
  const handlers: Record<string, (body: any) => Response> = {
    'GET /api/info': () => Response.json({ name: 'Nazwa z API' }),
    'GET /api/setup': () => Response.json({ required: options.setup ?? false, publicRegistration: false, passwordReset: options.mail ?? false, google: false, passkeys: false, publicUrl: location.origin, ...options.extra }),
    'GET /api/session': () => Response.json({ user, secondStep, skin, csrfToken: user ? 'token' : undefined }),
    'POST /api/session': (body) => {
      if (body.password === 'dwa kroki') {
        secondStep = true
        return Response.json({ secondStep })
      }
      if (body.password !== 'dobre') return Response.json({ error: { code: 'invalid_credentials' } }, { status: 401 })
      user = admin
      return Response.json({ csrfToken: 'token' })
    },
    'POST /api/session/second-step': (body) => {
      if (body.code !== '123456') return Response.json({ error: { code: 'wrong_code' } }, { status: 422 })
      user = admin
      return Response.json({ csrfToken: 'token' })
    },
    'DELETE /api/session/second-step': () => {
      secondStep = false
      return new Response(null, { status: 204 })
    },
    'POST /api/google/start': () => Response.json({ error: { code: 'google_unavailable' } }, { status: 503 }),
    'GET /api/account': () => Response.json({ email: admin.email, displayName: 'Szef', verified: true, canVerify: false, canMail: true, isTestAccount: false }),
    'POST /api/account/email': () => new Response(null, { status: 202 }),
    'DELETE /api/account': () => new Response(null, { status: 204 }),
    'GET /api/account/avatar': () => Response.json(avatarState),
    'POST /api/avatars': (body) => Response.json({ avatars: body.people.includes('p-1') ? [{ personId: 'p-1', ready: 'ghost', image: null }] : [] }),
    'GET /api/account/subscriptions': () => Response.json(ownSubscriptions),
    'PUT /api/account/subscriptions': () => new Response(null, { status: 204 }),
    'PUT /api/account/subscriptions/settings': () => new Response(null, { status: 204 }),
    'POST /api/subscriptions': () => Response.json({ subscriptions: [] }),
    'GET /api/admin/premieres': () => Response.json(premiereSettings),
    'POST /api/admin/premieres/cost': () => Response.json(premiereSettings.cost),
    'PUT /api/admin/premieres': () => new Response(null, { status: 204 }),
    'GET /api/account/sessions': () => Response.json([]),
    'GET /api/account/security': () => Response.json(security),
    'POST /api/account/confirm': () => {
      security.confirmed = true
      return new Response(null, { status: 204 })
    },
    'POST /api/account/totp': () => Response.json({ secret: 'ABCDEFGH', qrPath: 'M0,0h1v1h-1z', qrSize: 41 }),
    'POST /api/account/totp/confirm': () => {
      security.totp = true
      return Response.json({ recoveryCodes: ['AAAA-BBBB-CCCC-DDDD'] })
    },
    'POST /api/admin/users/u-1/disable-mfa': () =>
      security.confirmed ? new Response(null, { status: 204 }) : Response.json({ error: { code: 'confirm_required' } }, { status: 403 }),
    'GET /api/admin/google': () => Response.json({ clientId: 'klient', redirectUri: 'http://portal.test/api/google/callback', allowed: true }),
    'POST /api/join/check': (body) =>
      body.token === 'dobry' ? Response.json({ email: 'nowy@example.test', termsVersion: 1 }) : Response.json({ error: { code: 'link_invalid' } }, { status: 410 }),
    'POST /api/join': () => {
      user = { ...admin, displayName: 'Nowy', isMainAdmin: false, managesServers: false, canModerate: false }
      return Response.json({ csrfToken: 'token' })
    },
    'POST /api/password-reset/request': () => new Response(null, { status: 202 }),
    'GET /api/admin/users': () => Response.json([{
      userId: 'u-1', email: 'widz@example.test', displayName: 'Widz', verified: true, isMainAdmin: false, isModerator: false, blocked: false,
      isTestAccount: false, lastSeenAt: null, instances: [], mfa: true,
    }]),
    'PUT /api/admin/users/u-1/roles': () => new Response(null, { status: 204 }),
    'GET /api/admin/invitations': () => Response.json([]),
    'POST /api/admin/invitations': () => Response.json({ link: 'http://portal.test/join#abc', expiresAt: '2026-12-27T10:00:00Z' }),
    'GET /api/together': () => Response.json(together),
    'GET /api/notices/summary': () => Response.json({ unread: 0, newRequests: 0, language: i18n.language }),
    'GET /api/notices': () => Response.json([]),
    'POST /api/notices/read': () => new Response(null, { status: 204 }),
    'PUT /api/account/language': () => new Response(null, { status: 204 }),
    'GET /api/account/newsletter': () => Response.json({ canMail: false, verified: true, enabled: false, agreedAt: null }),
    'GET /api/account/mail': () => Response.json({ canMail: false, verified: true, available: ['requests'], topics: ['requests'], daily: false, stopped: false }),
    'GET /api/account/titles': () => Response.json({ order: null }),
    'GET /api/admin/mail': () => Response.json({ settings: null, log: [] }),
    'POST /api/admin/instances/id-1/users': () => Response.json({ error: { code: 'no_such_account' } }, { status: 404 }),
    'GET /api/admin/instances': () =>
      Response.json(status ? [{ instanceId: 'id-1', name: 'Salon', status, createdAt: '2026-12-26T10:00:00Z', lastSeenAt: null, lastSyncAt: null, copyCount: 3, pendingCount: 2, ...options.instance }] : []),
    'POST /api/admin/instances/id-1/status': (body) => {
      status = body.status
      return new Response(null, { status: 204 })
    },
    'GET /api/admin/instances/id-1/users': () => Response.json([{ userId: 'u-1', displayName: 'Widz', email: 'widz@example.test', assigned }]),
    'PUT /api/admin/instances/id-1/users/u-1': () => {
      assigned = true
      return new Response(null, { status: 204 })
    },
    'GET /api/movies': () => Response.json(options.movies ?? { total: 50, page: 1, pageSize: 48, movies: [tile] }),
    'GET /api/movies/suggest': () => Response.json({ total: 7, movies: [
      { mediaId: 'm-1', type: 'movie', title: 'Diuna', year: 2021, coverUrl: null, person: null }, { mediaId: 'm-3', type: 'series', title: 'Obcy film', year: null, coverUrl: null, person: 'Zendaya' },
    ], people: [{ personId: 9, name: 'Zendaya' }] }),
    'GET /api/movies/phrase': () => (options.phrase ? Response.json(options.phrase) : new Response(null, { status: 503 })),
    'GET /api/movies/rescue': () => Response.json(options.rescue ?? { remove: [], similar: [] }),
    'GET /api/searches': () => Response.json(searches),
    'POST /api/searches': () => new Response(null, { status: 204 }),
    'DELETE /api/searches/recent': () => {
      searches = { ...searches, recent: [] }
      return new Response(null, { status: 204 })
    },
    'GET /api/home': () => Response.json(options.home ?? home),
    'PUT /api/account/skin': (body) => {
      skin.own = body.skin
      return new Response(null, { status: 204 })
    },
    'PUT /api/admin/skin': (body) => {
      skin.default = body.skin
      return new Response(null, { status: 204 })
    },
    'GET /api/movies/filters': () => Response.json({
      genres: [{ key: 'science_fiction', name: 'Sci-Fi', count: 3 }, { key: 'kino drogi', name: 'Kino drogi', count: 1 }],
      countries: [{ code: 'PL', count: 2 }, { code: 'US', count: 5 }], years: [2021, 2000, 1999], rating: true, runtime: false, state: true, hdr: false, vod: true, types: { movie: 1200, series: 3 },
      resolutions: [{ value: '4K', count: 2 }, { value: 'SD', count: 0 }], audio: [{ value: 'pol', count: 4 }, { value: 'eng', count: 1 }], subtitles: [], libraries: [{ value: 'id-1.b-1', name: 'Filmy', server: 'Salon', count: 4 }],
    }),
    'GET /api/movies/m-1/mine': () => Response.json({ ...mine, ...options.mine }),
    'GET /api/movies/s-1/mine': () => Response.json({ ...mine, ...options.mine }),
    'PUT /api/history': () => new Response(null, { status: 204 }),
    'DELETE /api/history': () => new Response(null, { status: 204 }),
    'GET /api/history': () => Response.json({ total: options.entries?.length ?? 0, page: 1, pageSize: 48, entries: options.entries ?? [] }),
    'GET /api/history/visibility': () => Response.json({ visibility: 'me' }),
    'PUT /api/history/visibility': () => new Response(null, { status: 204 }),
    'PUT /api/favorites': () => new Response(null, { status: 202 }),
    'PUT /api/ratings': () => new Response(null, { status: 204 }),
    'GET /api/account/links': () => Response.json({ servers: links }),
    'POST /api/account/links/check': (body) => (body.code === 'ABCDE-23456' ? Response.json({ instanceId: 'id-1', name: 'Salon', linked: false }) : Response.json({ error: { code: 'invalid_link_code' } }, { status: 422 })),
    'POST /api/account/links': () => {
      links = [linkedServer]
      return new Response(null, { status: 204 })
    },
    'DELETE /api/account/links/l-1': () => new Response(null, { status: 204 }),
    'GET /api/account/links/l-1/titles': () => Response.json({ titles: 3 }),
    'DELETE /api/account/links/l-1/history': () => new Response(null, { status: 204 }),
    'POST /api/account/links/l-1/notice': () => new Response(null, { status: 204 }),
    'GET /api/watchlist': () => Response.json({ total: watched.length, page: 1, pageSize: 48, movies: watched }),
    'PUT /api/watchlist': (body) => {
      watched = watched.filter((item) => body.saved || item.mediaId !== body.mediaId)
      return new Response(null, { status: 204 })
    },
    'GET /api/admin/integrations': () => Response.json({ mail: true, google: false, traffic: { tmdb: true, tvdb: false, imdb: false, mdblist: false, wikidata: false, mail: true, s3: false, google: false, googlePicture: false, cloudflare: false }, keys: [{ service: 'tmdb', hint: '1234', updatedAt: '2026-12-26T10:00:00Z' }, { service: 'tvdb', hint: null, updatedAt: null }, { service: 'tvdb-pin', hint: null, updatedAt: null }, { service: 'mdblist', hint: null, updatedAt: null }] }),
    'GET /api/movies/m-1/ratings': () => Response.json({ ratings: [], waiting: false }),
    'GET /api/movies/s-1/ratings': () => Response.json({ ratings: [], waiting: false }),
    'GET /api/ranking': () => Response.json(rankingChoice),
    'PUT /api/ranking': () => new Response(null, { status: 204 }),
    'GET /api/admin/wikidata': () => Response.json({ enabled: false, error: null, errorAt: null, pausedUntil: null, lastSuccessAt: null, titles: { checked: 0, total: 0 }, works: 0 }),
    'GET /api/admin/imdb': () => Response.json(imdbFile),
    'PUT /api/admin/imdb': () => new Response(null, { status: 204 }),
    'GET /api/admin/mdblist/alert': () => Response.json({ alert: null }),
    'GET /api/admin/mdblist': () => Response.json(mdblist),
    'PUT /api/admin/mdblist': () => new Response(null, { status: 204 }),
    'GET /api/admin/vod': () => Response.json({ sixMonths: false, old: { titles: 0, pictures: 0 }, ...vod, countries: ['DE', 'PL'] }),
    'GET /api/admin/data-age': () => Response.json({ newHours: 24, openDays: 7, oldDays: 30, cost: { tmdb: 143, tvdb: 12 } }),
    'POST /api/admin/data-age/cost': (body) => Response.json({ tmdb: Math.ceil((143 * 30) / body.oldDays), tvdb: 6 }),
    'PUT /api/admin/data-age': () => new Response(null, { status: 204 }),
    'POST /api/people/faces': () => Response.json({ faces: [], waiting: false }),
    'GET /api/admin/tmdb': () => Response.json({ ...tmdb, enabled: vod.enabled, ...options.tmdb }),
    'PUT /api/admin/tmdb': () => new Response(null, { status: 204 }),
    'GET /api/admin/tmdb/alert': () => Response.json({ alert: options.alert ?? null }),
    'GET /api/admin/backups/alert': () => Response.json({ alert: options.backups?.problem ?? null, pictures: options.backups?.pictures?.problem ?? null }),
    'GET /api/admin/backups': () => Response.json({ ...backups, ...options.backups }),
    'PUT /api/admin/backups': () => new Response(null, { status: 204 }),
    'POST /api/admin/backups/preview': () => Response.json({ count: 14, oldest: '2026-07-31T01:00:00Z', bytes: 14_000_000_000, toRemove: 2 }),
    'POST /api/admin/backups/run': () => new Response(null, { status: 202 }),
    'POST /api/admin/backups/folder': () => new Response(null, { status: 202 }),
    'POST /api/admin/backups/keys': () => new Response(null, { status: 204 }),
    'GET /api/admin/tvdb/alert': () => Response.json({ alert: options.tvdbAlert ?? null }),
    'GET /api/admin/tvdb': () => Response.json({ ...tmdb, logos: null, enabled: !!options.tvdb, ...options.tvdb }),
    'GET /api/admin/tmdb/no-id': () => Response.json([{ mediaId: 'm-1', title: 'Bez ID', year: 2001 }]),
    'POST /api/admin/tmdb/scans/s-1': () => new Response(null, { status: 204 }),
    'POST /api/admin/integrations/tmdb/tests': () => Response.json({ testId: 't-1' }),
    'GET /api/admin/integrations/tmdb/tests/t-1': () => Response.json({ result: 'account_blocked' }),
    'PUT /api/admin/vod': (body) => {
      if (!options.mail) return Response.json({ error: { code: 'no_tmdb_key' } }, { status: 409 })
      vod = body
      return new Response(null, { status: 204 })
    },
    'PUT /api/admin/integrations/tvdb': () => Response.json({ error: { code: 'invalid_key' } }, { status: 422 }),
    'GET /api/movies/m-1': options.more?.['GET /api/movies/m-1'] ?? (() => Response.json(movie)),
    ...options.more,
    'GET /api/admin/import-settings': () => Response.json({ fields, autoAdd: true, available: ['descriptions', 'genres'] }),
    'PUT /api/admin/import-settings': (body) => {
      fields = body.fields
      return new Response(null, { status: 204 })
    },
    'GET /api/admin/moderation': () => Response.json({ total: groups.length, page: 1, pageSize: 50, groups }),
    'GET /api/admin/movies': () => Response.json([{ mediaId: 'm-1', title: 'Diuna', year: 2021 }]),
    'POST /api/admin/moderation/decisions': () => {
      groups = []
      return Response.json({ mediaId: 'm-1' })
    },
    'GET /api/admin/movies/m-1': () => Response.json({
      movie: {
        type: 'movie', endYear: null, seriesStatus: null, originalTitle: 'Dune', year: 2021, runtimeMinutes: 155, countries: ['US', 'PL'], announcement: false, hidden: false, manualFields: ['year'], ids: { imdb: 'tt1160419' },
        coverUrl: null, languages: [{ language: 'pl', title: 'Diuna', overview: null, genres: ['Sci-Fi'], manualFields: [] }],
      },
      sources: [{ ...group, reason: null }],
    }),
    'POST /api/admin/movies/m-1/changes': () => new Response(null, { status: 204 }),
    'GET /api/admin/history': () => Response.json({ hasMore: false, entries: [entry, {
      ...entry, historyId: 'h-2', field: 'cover', canUndo: false,
      old: { value: { sha256: 'a' }, manual: false }, new: { value: { sha256: 'b' }, manual: true },
    }] }),
    'POST /api/admin/history/h-1/undo': () => Response.json({ error: { code: 'changed_later' } }, { status: 409 }),
    'GET /api/admin/instances/id-1/libraries': () => Response.json(options.libraries ?? libraries),
    'POST /api/admin/instances/id-1/full-sync': () => Response.json({}),
    'GET /api/admin/instances/id-1/pending': () => Response.json({ hasMore: false, groups: [] }),
    'GET /api/admin/refresh/m-1': () => Response.json({ tmdbState: 'ready', tmdb: { hasId: true, waiting: false, checkedAt: null, failed: false, isNew: false }, tvdbState: 'ready', tvdb: null, fromTmdb: false, fields: ['descriptions'], servers: [], ...options.refresh }),
    'GET /api/admin/refresh': () => Response.json({ tmdb: 'ready', tvdb: 'disabled', fields: ['descriptions'], tmdbTitles: 1, tmdbSeconds: 60, servers: [{ name: 'Salon', files: 2 }], waiting: ['m-1'] }),
    'POST /api/admin/refresh': () => Response.json({ titles: 1, tmdb: 'ready', tmdbTitles: 1, servers: [], nowhere: 0, fresh: 0 }),
    'POST /api/admin/refresh/matching': () => Response.json({ titles: 50, tmdb: 'disabled', tmdbTitles: 0, servers: [], nowhere: 3, fresh: 5 }),
    'POST /api/admin/registration-codes': () => Response.json({ code: 'kod123', expiresAt: '2026-12-27T10:00:00Z' }),
  }
  const mock = vi.fn(async (path: string, init: RequestInit) =>
    handlers[`${init.method} ${path.split('?')[0]}`](init.body ? JSON.parse(init.body as string) : undefined))
  vi.stubGlobal('fetch', mock)
  return mock
}

const administration = () => fireEvent.click(screen.getByRole('button', { name: pl.nav.admin }))
const personal = i18n.getFixedT('pl')('menu.open', { name: 'Szef' })
const own = () => fireEvent.click(screen.getByRole('button', { name: personal }))
const open = (path = '/servers') => render(<MemoryRouter initialEntries={[path]}><App /></MemoryRouter>)

beforeEach(() => i18n.changeLanguage('pl'))
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

test('logowanie pokazuje błąd, a po poprawnym haśle listę serwerów', async () => {
  serve({})
  open()
  // Login testowego administratora nie jest adresem, więc pole nie może wymagać formatu e-mail.
  const login = (await screen.findByLabelText(pl.email)) as HTMLInputElement
  expect(login.type).toBe('text')
  fireEvent.change(login, { target: { value: 'admin' } })
  fireEvent.change(screen.getByLabelText(pl.password), { target: { value: 'zle' } })
  fireEvent.click(screen.getByRole('button', { name: pl.login.submit }))
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.invalid_credentials)

  fireEvent.change(screen.getByLabelText(pl.password), { target: { value: 'dobre' } })
  fireEvent.click(screen.getByRole('button', { name: pl.login.submit }))
  expect(await screen.findByText(pl.servers.empty)).toBeTruthy()
  expect(screen.queryByText(pl.testAdminWarning)).toBeNull()
})

test('pierwsze uruchomienie sprawdza powtórzone hasło', async () => {
  const mock = serve({ setup: true })
  open()
  fireEvent.change(await screen.findByLabelText(pl.setup.code), { target: { value: 'kod' } })
  fireEvent.change(screen.getByLabelText(pl.email), { target: { value: 'a@example.test' } })
  fireEvent.change(screen.getByLabelText(new RegExp(`^${pl.password}`)), { target: { value: 'dlugie haslo 1' } })
  fireEvent.change(screen.getByLabelText(pl.newPassword.repeat), { target: { value: 'dlugie haslo 2' } })
  fireEvent.click(screen.getByRole('button', { name: pl.setup.submit }))
  expect(await screen.findByText(pl.errors.password_mismatch)).toBeTruthy()
  expect(mock.mock.calls.some(([, init]) => init.method === 'POST')).toBe(false)

  fireEvent.click(screen.getByRole('button', { name: pl.setup.haveAccount }))
  expect(screen.getByRole('button', { name: pl.login.submit })).toBeTruthy()
})

test('administrator tworzy kod i zatwierdza serwer, z tokenem CSRF', async () => {
  const mock = serve({ user: { ...admin, testAdminEnabled: true }, status: 'pending' })
  open()
  expect(await screen.findByText(pl.testAdminWarning)).toBeTruthy()

  fireEvent.click(screen.getByRole('button', { name: pl.servers.add }))
  expect(await screen.findByText('kod123')).toBeTruthy()

  await waitFor(() => expect((screen.getByRole('button', { name: pl.servers.approve }) as HTMLButtonElement).disabled).toBe(false))
  fireEvent.click(screen.getByRole('button', { name: pl.servers.approve }))
  fireEvent.click(screen.getByRole('radio', { name: new RegExp(`^${pl.scan.modes.slow}`) }))
  fireEvent.click(screen.getByRole('button', { name: pl.servers.approveNow }))
  expect(await screen.findByText(pl.status.active)).toBeTruthy()
  const sent = mock.mock.calls.find(([path]) => path === '/api/admin/instances/id-1/status')
  expect(JSON.parse(String(sent![1].body))).toMatchObject({ status: 'active', scan: { mode: 'slow', dailyLimit: null, hourFrom: null } })
  for (const [, init] of mock.mock.calls.filter(([, call]) => call.method === 'POST'))
    expect((init.headers as Record<string, string>)['X-CSRF-Token']).toBe('token')
})

test('przełącza język i zgłasza brak połączenia', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => Promise.reject(new TypeError())))
  open()
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.network)
  fireEvent.change(screen.getByRole('combobox'), { target: { value: 'en' } })
  expect(await screen.findByText(en.errors.network)).toBeTruthy()
  expect(document.documentElement.lang).toBe('en')
})

test.each(skins.map((skin) => skin.id))('katalog trzyma stronę i filtr w adresie i prowadzi do filmu: %s', async (skin) => {
  const mock = serve({ skin, user: { ...admin, isMainAdmin: false, managesServers: false, canModerate: false } })
  open('/movies')
  expect(await screen.findByText('50 tytułów')).toBeTruthy()
  const link = screen.getAllByRole('link', { name: /Diuna/ }).at(-1)!
  expect(link.textContent).toContain('4K Saloni jeszcze 1')
  expect(screen.getAllByText(pl.vod.source).length).toBeGreaterThan(0)
  expect(screen.queryByRole('link', { name: pl.nav.servers })).toBeNull()

  fireEvent.click(screen.getByRole('button', { name: pl.catalog.next }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path.includes('page=2'))).toBe(true))
  fireEvent.click(await screen.findByLabelText(pl.filters.available))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path.includes('page=1&available=true'))).toBe(true))

  fireEvent.click(await screen.findByRole('link', { name: /Diuna/ }))
  expect(await screen.findByText(pl.movie.where)).toBeTruthy()
})

/** Czeka na zapytanie o listę. Liczniki mają dostać dokładnie te same filtry. */
const listed = (mock: ReturnType<typeof serve>, query: string) =>
  waitFor(() => {
    const paths = mock.mock.calls.map(([path]) => path)
    expect(paths.findLast((path) => path.startsWith('/api/movies?'))).toBe(`/api/movies?lang=pl&${query}`)
    expect(paths.findLast((path) => path.startsWith('/api/movies/filters'))).toMatch(`/api/movies/filters?lang=pl&${query}`)
  })
const chips = () => within(screen.getByRole('list', { name: pl.filters.active })).getAllByRole('button').map((chip) => chip.textContent)
const filter = (label: string) => screen.findByRole('button', { name: new RegExp(`^${label} `) })
const rows = (label: string) => within(screen.getByRole('group', { name: label })).getAllByRole('listitem').map((row) => row.querySelector('label')!.textContent)

test('wyszukiwanie i filtry trafiają do adresu zapytania', async () => {
  const mock = serve({ user: admin })
  open('/movies?page=3&genre=nieznany')
  await listed(mock, 'page=3&genre=nieznany&type=movie&announcements=hide')
  // Lata działają od razu, a jeden rok wybiera się jednym przyciskiem.
  const options = (label: string) => [...(screen.getByLabelText(label) as HTMLSelectElement).options].map((option) => option.text)
  fireEvent.change(await screen.findByLabelText(pl.filters.from), { target: { value: '2000' } })
  await listed(mock, 'page=1&genre=nieznany&from=2000&type=movie&announcements=hide')
  expect(options(pl.filters.to)).toEqual([pl.filters.any, '2021', '2000'])
  fireEvent.click(screen.getByRole('button', { name: 'Tylko rok 2000' }))
  fireEvent.change(screen.getByLabelText(pl.filters.rating), { target: { value: '7' } })
  await listed(mock, 'page=1&genre=nieznany&from=2000&to=2000&rating=7&type=movie&announcements=hide')
  // Filtry bez danych, biblioteka, gdy jest jedna, i stan serialu przy filmach się nie pokazują.
  for (const label of [pl.filters.hdr, pl.filters.runtime, pl.filters.state]) expect(screen.queryByLabelText(label)).toBeNull()
  for (const label of [pl.filters.subtitles, pl.filters.library]) expect(screen.queryByRole('button', { name: new RegExp(`^${label}`) })).toBeNull()
  expect(screen.getByRole('button', { name: `${pl.filters.more} (1)` })).toBeTruthy()

  // Wyszukiwanie zachowuje filtry i szuka też seriali, a etykiety nad wynikami można zdejmować osobno.
  const search = screen.getByRole('combobox', { name: pl.search.label }) as HTMLInputElement
  fireEvent.change(search, { target: { value: ' 100% ' } })
  fireEvent.click(screen.getByRole('button', { name: pl.search.submit }))
  await listed(mock, 'page=1&q=100%25&genre=nieznany&from=2000&to=2000&rating=7&type=all')
  expect(chips()).toEqual(['Szukasz: 100% ✕', 'Gatunek: nieznany ✕', 'Rok od: 2000 ✕', 'Rok do: 2000 ✕', 'Ocena od: 7 i więcej ✕', pl.filters.clear])
  fireEvent.click(screen.getByRole('button', { name: 'Usuń filtr: Gatunek: nieznany' }))
  await listed(mock, 'page=1&q=100%25&from=2000&to=2000&rating=7&type=all')

  fireEvent.click(screen.getByRole('button', { name: pl.filters.clear }))
  await waitFor(() => expect(search.value).toBe(''))
  expect(screen.queryByRole('list', { name: pl.filters.active })).toBeNull()
})

test('w filtrze można wybrać kilka wartości, wymagać wszystkich i wykluczać', async () => {
  const mock = serve({ user: admin })
  open('/movies?genre=nieznany')
  const button = await filter(pl.filters.genre)
  fireEvent.click(button)
  // Wartość z adresu nie znika i jest na górze, a znany gatunek ma nazwę w języku strony i liczbę tytułów.
  await waitFor(() => expect(rows(pl.filters.genre)).toEqual(['nieznany', 'Kino drogi (1)', `${pl.genres.science_fiction} (3)`]))
  fireEvent.click(screen.getByRole('checkbox', { name: 'Kino drogi (1)' }))
  await listed(mock, 'page=1&genre=nieznany&genre=kino+drogi&type=movie&announcements=hide')
  // Lista zostaje otwarta, a wiersze nie zmieniają miejsc.
  expect(button.getAttribute('aria-expanded')).toBe('true')
  expect(rows(pl.filters.genre)).toEqual(['nieznany', 'Kino drogi (1)', `${pl.genres.science_fiction} (3)`])
  fireEvent.click(screen.getByRole('radio', { name: pl.filters.modeAll }))
  await listed(mock, 'page=1&genre=nieznany&genre=kino+drogi&genreMode=all&type=movie&announcements=hide')
  expect(chips()).toEqual(['Gatunek: nieznany ✕', 'Gatunek: Kino drogi ✕', 'Gatunek: wszystkie naraz ✕', pl.filters.clear])

  // Wykluczenie zdejmuje wybór tej samej wartości, a przy jednej wartości przełącznik znika.
  const no = screen.getByRole('button', { name: 'Bez: Kino drogi' })
  fireEvent.click(no)
  await listed(mock, 'page=1&genre=nieznany&noGenre=kino+drogi&type=movie&announcements=hide')
  expect(no.getAttribute('aria-pressed')).toBe('true')
  expect(screen.queryByRole('radio')).toBeNull()
  expect(chips()).toEqual(['Gatunek: nieznany ✕', 'Bez: Kino drogi ✕', pl.filters.clear])
  expect(button.textContent).toBe('nieznany +1')
  fireEvent.click(screen.getByRole('checkbox', { name: 'Kino drogi (1)' }))
  await listed(mock, 'page=1&genre=nieznany&genre=kino+drogi&type=movie&announcements=hide')

  // Strzałki chodzą po liście, a Escape zamyka ją i oddaje fokus.
  fireEvent.keyDown(button, { key: 'ArrowDown' })
  expect(document.activeElement).toBe(screen.getByRole('checkbox', { name: 'nieznany' }))
  fireEvent.keyDown(document.activeElement!, { key: 'ArrowDown' })
  expect(document.activeElement).toBe(screen.getByRole('checkbox', { name: 'Kino drogi (1)' }))
  fireEvent.keyDown(document.activeElement!, { key: 'Escape' })
  expect([button.getAttribute('aria-expanded'), document.activeElement === button]).toEqual(['false', true])

  // Wartość bez wyników jest na liście, ale nie da się jej wybrać. Kliknięcie obok zamyka listę.
  const quality = await filter(pl.filters.resolution)
  fireEvent.click(quality)
  expect((screen.getByRole('checkbox', { name: 'SD (0)' }) as HTMLInputElement).disabled).toBe(true)
  fireEvent.pointerDown(document.body)
  expect(quality.getAttribute('aria-expanded')).toBe('false')
  expect(screen.getByRole('button', { name: 'Pokaż 50 wyników' })).toBeTruthy()
})

test('długa lista ma szukanie, a zdjęcie etykiety zdejmuje też „wszystkie naraz”', async () => {
  const mock = serve({ user: admin })
  const answer = mock.getMockImplementation()!
  const codes = ['PL', 'US', 'FR', 'DE', 'IT', 'ES', 'JP', 'KR', 'GB', 'CZ', 'SE']
  mock.mockImplementation(async (path, init) => {
    const reply = await answer(path, init)
    return path.startsWith('/api/movies/filters') ? Response.json({ ...(await reply.json()), countries: codes.map((code) => ({ code, count: 1 })) }) : reply
  })
  open('/movies?country=PL&country=FR&countryMode=all')
  fireEvent.click(await filter(pl.filters.country))
  await waitFor(() => expect(rows(pl.filters.country).slice(0, 3)).toEqual(['Francja (1)', 'Polska (1)', 'Czechy (1)']))
  fireEvent.change(screen.getByLabelText(pl.filters.find), { target: { value: 'niem' } })
  expect(rows(pl.filters.country)).toEqual(['Niemcy (1)'])
  fireEvent.change(screen.getByLabelText(pl.filters.find), { target: { value: 'xyz' } })
  expect(screen.getByText(pl.filters.notOnList)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: 'Usuń filtr: Kraj produkcji: Francja' }))
  await listed(mock, 'page=1&country=PL&type=movie&announcements=hide')
})

test('zła wartość filtra w adresie daje zrozumiały błąd i da się ją zdjąć', async () => {
  const mock = serve({ user: admin })
  const answer = mock.getMockImplementation()!
  mock.mockImplementation(async (path, init) =>
    path.startsWith('/api/movies') && path.includes('8K') ? Response.json({ error: { code: 'invalid_filter' } }, { status: 400 }) : answer(path, init))
  open('/movies?resolution=8K')
  expect((await screen.findAllByText(pl.errors.invalid_filter)).length).toBe(1)
  fireEvent.click(screen.getByRole('button', { name: 'Usuń filtr: Jakość: 8K' }))
  expect(await screen.findByText('50 tytułów')).toBeTruthy()
  expect(screen.queryByText(pl.errors.invalid_filter)).toBeNull()
})

test('filmy i seriale są osobno, a wyniki wyszukiwania mają wybór rodzaju i podpisy', async () => {
  const mock = serve({ user: admin })
  open('/search?q=diu')
  await listed(mock, 'page=1&q=diu&type=all')
  expect(await screen.findByText('Film · 2021')).toBeTruthy()
  const kinds = () => within(screen.getByRole('group', { name: pl.kinds.choose }))
  await waitFor(() => expect(kinds().getAllByRole('button').map((button) => button.textContent)).toEqual([expect.stringMatching(/^Wszystko \(1.?203\)$/), expect.stringMatching(/^Filmy \(1.?200\)$/), 'Seriale (3)']))
  fireEvent.click(kinds().getByRole('button', { name: /^Seriale/ }))
  await listed(mock, 'page=1&q=diu&type=series')
  fireEvent.change(await screen.findByLabelText(pl.filters.state), { target: { value: 'ended' } })
  await listed(mock, 'page=1&q=diu&state=ended&type=series')
  expect(chips()).toContain('Stan serialu: Zakończony ✕')
  // Stan przy samych filmach nie dałby żadnego wyniku.
  fireEvent.click(kinds().getByRole('button', { name: /^Filmy/ }))
  await listed(mock, 'page=1&q=diu&type=movie')

  fireEvent.click(screen.getByRole('link', { name: pl.kinds.series }))
  await listed(mock, 'page=1&type=series&announcements=hide')
  expect(await screen.findByText(new RegExp(pl.filters.hintSeries))).toBeTruthy()
  fireEvent.click(screen.getByRole('link', { name: pl.kinds.movie }))
  await listed(mock, 'page=1&type=movie&announcements=hide')
  expect(screen.queryByText(new RegExp(pl.filters.hintSeries))).toBeNull()
})

test.each(skins.map((skin) => skin.id))('strona serialu pokazuje wspólną jakość sezonu raz, a różnice przy odcinkach: %s', async (skin) => {
  const mock = serve({ user: admin, skin })
  const answer = mock.getMockImplementation()!
  const episode = { numberEnd: null, airDate: null, title: null, runtimeMinutes: null, copies: [1], shared: [] as object[], state: 'here', parts: [], size: 1 }
  const seasons = [
    { number: 1, episodeCount: 3, owned: null, aired: null, episodes: [
      { ...episode, number: 1, title: 'Początek', airDate: '2008-01-20', runtimeMinutes: 48 }, { ...episode, number: 2, copies: [0, 1], shared: [{ copy: 0, number: 2, numberEnd: 3 }] },
      { ...episode, number: 4, numberEnd: 5 }, { ...episode, number: null, airDate: '2021-03-05' }, { ...episode, number: null },
    ] },
    { number: 0, episodeCount: 1, owned: null, aired: null, episodes: [{ ...episode, number: 1, title: 'Za kulisami' }] },
    { number: null, episodeCount: 400, owned: null, aired: null, episodes: Array.from({ length: 400 }, (_, index) => ({ ...episode, number: index + 1 })) },
  ]
  const show = { ...movie, type: 'series', title: 'Serial', year: 2008, endYear: 2013, seriesStatus: 'ended', runtimeMinutes: null, vod: { status: 'disabled' }, seasons, servers: [movie.servers[0], { ...movie.servers[1], displayOrder: 'dvd' }] }
  mock.mockImplementation(async (path, init) => (path.startsWith('/api/movies/s-1?') ? Response.json(show) : answer(path, init)))
  open('/movies/s-1')
  expect(await screen.findByRole('heading', { name: 'Serial' })).toBeTruthy()
  expect(screen.getByText('Serial · 2008–2013 · Zakończony · Science fiction, Kino drogi')).toBeTruthy()
  expect(screen.getByText(/Salon numeruje odcinki według wydania DVD/)).toBeTruthy()
  // Wspólna kopia sezonu jest raz, a przy odcinku 2 tylko dodatkowy plik i wspólny z odcinkiem 3.
  const first = screen.getByRole('button', { name: /^Sezon 1/ })
  expect(first.textContent).toBe('Sezon 1 3 odcinki · Salon, Strych')
  expect(screen.getAllByText('HDR10 · HEVC · Biblioteka: Filmy')).toHaveLength(1)
  expect(screen.getByText('Początek').closest('li')!.textContent).toBe('1Początek 20 sty 2008 · 48 minut')
  const second = screen.getByText('Odcinek 2').closest('li')!.textContent!
  expect(second.match(/Strych/g)).toHaveLength(2)
  expect(second).toContain('w jednym pliku z odcinkami 2–3')
  expect(second).not.toContain('Salon')
  for (const text of ['Odcinki 4–5', 'Odcinek: 5 mar 2021', 'Odcinek bez numeru']) expect(screen.getByText(text)).toBeTruthy()

  // Zwinięte sezony nie rysują odcinków.
  expect(screen.queryByText('Za kulisami')).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: /^Odcinki specjalne/ }))
  expect(screen.getByText('Za kulisami')).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: /^Bez numeru sezonu/ }))
  expect(screen.getByText('Odcinek 400')).toBeTruthy()
  fireEvent.click(first)
  expect(screen.queryByText('Początek')).toBeNull()
})

test('odcinek inny niż reszta sezonu ma pełną listę plików, a reszta nie powtarza jakości', async () => {
  const mock = serve({ user: admin })
  const answer = mock.getMockImplementation()!
  const episode = { numberEnd: null, airDate: null, title: null, runtimeMinutes: null, shared: [], state: 'here', parts: [], size: 1 }
  const seasons = [{ number: 1, episodeCount: 3, owned: null, aired: null, episodes: [{ ...episode, number: 1, copies: [0, 1] }, { ...episode, number: 2, copies: [0, 1] }, { ...episode, number: 3, copies: [1] }] }]
  const show = { ...movie, type: 'series', title: 'Serial', endYear: null, seriesStatus: null, vod: { status: 'disabled' }, seasons }
  mock.mockImplementation(async (path, init) => (path.startsWith('/api/movies/s-1?') ? Response.json(show) : answer(path, init)))
  open('/movies/s-1')
  expect(await screen.findByText(pl.series.commonMost)).toBeTruthy()
  expect(screen.queryByText(pl.series.common)).toBeNull()
  const row = (name: string) => screen.getByText(name).closest('li')!.textContent
  expect([row('Odcinek 1'), row('Odcinek 2')]).toEqual(['Odcinek 1 ', 'Odcinek 2 '])
  expect(row('Odcinek 3')).toContain(`${pl.series.differs}`)
  expect(row('Odcinek 3')).toContain('Salon')
  expect(row('Odcinek 3')).not.toContain('Strych')
})

test('serial edytuje się z rokiem zakończenia i stanem, a dodaje z wyborem rodzaju', async () => {
  const mock = serve({ user: admin })
  const answer = mock.getMockImplementation()!
  mock.mockImplementation(async (path, init) => {
    if (init.method === 'POST' && path === '/api/admin/movies') return Response.json({ mediaId: 'm-1' })
    const reply = await answer(path, init)
    if (path !== '/api/admin/movies/m-1') return reply
    const data = await reply.json()
    return Response.json({ ...data, movie: { ...data.movie, type: 'series', endYear: 2013, seriesStatus: 'ended' } })
  })
  open('/movies/new')
  fireEvent.change(await screen.findByLabelText(pl.kinds.choose), { target: { value: 'series' } })
  fireEvent.change(screen.getByLabelText(pl.edit.title), { target: { value: 'Nowy' } })
  fireEvent.click(screen.getByRole('button', { name: pl.edit.add }))
  fireEvent.change(await screen.findByLabelText(pl.history.fields.seriesStatus), { target: { value: 'continuing' } })
  expect(sent(mock, '/api/admin/movies')[0]).toMatchObject({ type: 'series', title: 'Nowy' })
  expect(screen.queryByLabelText(pl.edit.runtime)).toBeNull()
  expect(screen.getByRole('button', { name: pl.edit.hide_series })).toBeTruthy()
  fireEvent.change(screen.getByLabelText(pl.history.fields.endYear), { target: { value: '2020' } })
  fireEvent.click(screen.getAllByRole('button', { name: pl.edit.save })[0])
  await waitFor(() => expect(sent(mock, '/api/admin/movies/m-1/changes')).toEqual([{ changes: [{ field: 'endYear', value: 2020 }, { field: 'seriesStatus', value: 'continuing' }] }]))
})

test('podpowiedzi: jedno zapytanie po przerwie, strzałki, Enter i Escape', async () => {
  const mock = serve({ user: admin })
  open('/watchlist')
  const search = await screen.findByRole('combobox', { name: pl.search.label })
  // Listy wyboru też mają opcje, więc szukamy tylko w podpowiedziach.
  const list = () => within(screen.getByRole('listbox', { name: pl.search.suggestions }))
  const suggested = () => waitFor(() => list().getAllByRole('option'))
  const asked = () => mock.mock.calls.filter(([path]) => path.startsWith('/api/movies/suggest')).map(([path]) => path)
  for (const value of ['z', 'ze', 'zen']) fireEvent.change(search, { target: { value } })
  const options = await suggested()
  expect(asked()).toEqual(['/api/movies/suggest?lang=pl&q=zen'])
  expect(options.map((option) => option.textContent)).toEqual(['DiunaFilm · 2021', 'Obcy filmSerial · Zendaya', 'ZendayaOsoba', pl.search.all])
  expect(search.getAttribute('aria-expanded')).toBe('true')

  // Zapytanie, na które nikt już nie czeka, jest anulowane.
  fireEvent.change(search, { target: { value: 'zend' } })
  await waitFor(() => expect(asked()).toHaveLength(2))
  const { signal } = mock.mock.calls.findLast(([path]) => path.includes('/suggest'))![1]
  fireEvent.change(search, { target: { value: 'zenda' } })
  expect(signal!.aborted).toBe(true)

  await suggested()
  fireEvent.keyDown(search, { key: 'Escape' })
  expect(screen.queryByRole('listbox', { name: pl.search.suggestions })).toBeNull()
  fireEvent.keyDown(search, { key: 'ArrowDown' })
  await suggested()
  fireEvent.keyDown(search, { key: 'ArrowUp' })
  expect(list().getByRole('option', { selected: true }).textContent).toBe(pl.search.all)
  fireEvent.keyDown(search, { key: 'ArrowDown' })
  expect(search.getAttribute('aria-activedescendant')).toBeNull()
  fireEvent.keyDown(search, { key: 'ArrowDown' })
  expect(search.getAttribute('aria-activedescendant')).toBe(list().getByRole('option', { name: /Diuna/ }).id)
  fireEvent.submit(search)
  expect(await screen.findByRole('heading', { name: 'Diuna' })).toBeTruthy()

  // Bez wybranej podpowiedzi Enter pokazuje wyniki.
  fireEvent.change(search, { target: { value: 'zen' } })
  fireEvent.submit(search)
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/movies?lang=pl&page=1&q=zen&type=all')).toBe(true))
  expect(await screen.findByText('50 tytułów')).toBeTruthy()
  expect(document.querySelectorAll('input[type=search]')).toHaveLength(1)
})

const understood = { filters: { genre: ['horror'], country: ['FR'], from: ['2011'], language: ['pol'] }, text: 'Nolan', ignored: ['z'], corrected: ['hororr'], title: null, other: null }

test('fraza zamienia się na filtry, które można zdjąć, a dokładne szukanie jest obok', async () => {
  const mock = serve({ user: admin, phrase: understood })
  // Ręcznie wybrany filtr zostaje.
  open('/movies?hdr=true')
  const search = await screen.findByRole<HTMLInputElement>('combobox', { name: pl.search.label })
  fireEvent.change(search, { target: { value: 'hororr francuski' } })
  fireEvent.submit(search)
  const listed = () => mock.mock.calls.filter(([path]) => path.startsWith('/api/movies?')).at(-1)![0]
  await waitFor(() => expect(listed()).toContain('language=pol'))
  for (const part of ['q=Nolan', 'genre=horror', 'country=FR', 'from=2011', 'hdr=true']) expect(listed()).toContain(part)
  expect(listed()).not.toContain('phrase')
  expect(search.value).toBe('hororr francuski')
  expect(sent(mock, '/api/searches')).toMatchObject([{ phrase: 'hororr francuski' }])

  const note = await screen.findByRole('region', { name: pl.search.howRead })
  await waitFor(() => expect(note.textContent).toContain('Pominięte: „z”'))
  expect(note.textContent).toContain('Poprawiona literówka: „hororr”')
  fireEvent.click(await screen.findByRole('button', { name: 'Usuń filtr: Kraj produkcji: Francja' }))
  await waitFor(() => expect(listed()).not.toContain('country'))

  fireEvent.click(screen.getByRole('link', { name: pl.search.exact }))
  await waitFor(() => expect(listed()).toBe('/api/movies?lang=pl&page=1&q=hororr+francuski&type=all'))
  expect(screen.queryByRole('region', { name: pl.search.howRead })).toBeNull()

  // Następna fraza zastępuje poprzednią, razem z jej filtrami.
  fireEvent.submit(search)
  await waitFor(() => expect(listed()).toContain('genre=horror'))
  expect(listed()).not.toContain('hdr')
})

test('gdy wygrał tytuł, obok jest odczytanie jako filtry, a awaria nie blokuje szukania', async () => {
  const mock = serve({ user: admin, phrase: { filters: {}, text: '1917', ignored: [], corrected: [], title: '1917', other: { filters: { from: ['1917'], to: ['1917'] }, text: '' } } })
  open('/search?q=1917&phrase=1917')
  fireEvent.click(await screen.findByRole('link', { name: pl.search.asFilters }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/movies?lang=pl&page=1&from=1917&to=1917&type=all')).toBe(true))
  mock.mockImplementationOnce(() => Promise.reject(new Error('sieć')))
  const search = screen.getByRole('combobox', { name: pl.search.label })
  fireEvent.change(search, { target: { value: 'x' } })
  fireEvent.submit(search)
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/movies?lang=pl&page=1&q=x&type=all')).toBe(true))
})

test('powód trafienia, odcinek otwiera sezon, a pusty wynik podpowiada', async () => {
  const reason = (kind: string, text: string, season: number | null = null) => ({ kind, text, season })
  serve({ user: admin, movies: { total: 2, page: 1, pageSize: 48, movies: [{ ...tile, reason: reason('overview', 'O kosmosie') }, { ...tile, mediaId: 's-1', title: 'Seans', type: 'series', reason: reason('episode', 'Powrót', 2) }] } })
  open('/search?q=x')
  expect((await screen.findAllByText(/O kosmosie/)).length).toBeGreaterThan(0)
  expect(screen.getAllByRole('link', { name: /Seans/ })[0].getAttribute('href')).toBe('/movies/s-1?season=2')
  cleanup()

  const mock = serve({ user: admin, movies: { total: 0, page: 1, pageSize: 48, movies: [] }, rescue: { remove: [{ names: ['resolution'], count: 5 }, { names: ['type'], count: 3 }], similar: [{ mediaId: 'm-9', type: 'movie', title: 'Podobny', year: 2001, coverUrl: null }] } })
  open('/search?q=x&resolution=4K')
  expect((await screen.findByRole('link', { name: /Podobny/ })).getAttribute('href')).toBe('/movies/m-9')
  fireEvent.click(screen.getByRole('button', { name: 'Bez filtra „Jakość”: 5 tytułów' }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/movies?lang=pl&page=1&q=x&type=all')).toBe(true))
})

test('zapisane i ostatnie wyszukiwania: puste pole, lista, zapis i czyszczenie', async () => {
  const row = (id: string, name: string | null, phrase: string) => ({ id, name, phrase, query: `q=${id}&phrase=${phrase}` })
  const mock = serve({ user: admin, searches: { saved: [row('a', 'Na wieczór', 'horror')], recent: [row('b', null, 'komedia')] } })
  open('/search')
  const mine = await screen.findByRole('region', { name: pl.search.mine })
  expect(within(mine).getByText(pl.search.private)).toBeTruthy()
  fireEvent.focus(screen.getByRole('combobox', { name: pl.search.label }))
  const list = within(await screen.findByRole('listbox', { name: pl.search.suggestions }))
  expect((await list.findAllByRole('option')).map((option) => option.textContent)).toEqual([`Na wieczór${pl.search.savedOne}`, `komedia${pl.search.recentOne}`, pl.search.manage])
  fireEvent.click(within(mine).getByRole('button', { name: pl.search.clearRecent }))
  await waitFor(() => expect(within(mine).queryByText('komedia')).toBeNull())

  fireEvent.click(within(mine).getByRole('link', { name: 'Na wieczór' }))
  fireEvent.click(await screen.findByRole('button', { name: pl.search.save }))
  fireEvent.change(screen.getByRole('textbox', { name: pl.search.name }), { target: { value: 'Inna' } })
  fireEvent.click(screen.getByRole('button', { name: pl.search.saveNow }))
  expect(await screen.findByText(pl.search.savedNow)).toBeTruthy()
  expect(sent(mock, '/api/searches').at(-1)).toEqual({ query: 'q=a&phrase=horror', phrase: 'horror', name: 'Inna' })
})

test('dodawanie do listy, ukryty film bez linku i usuwanie', async () => {
  const mock = serve({ user: admin })
  open('/movies')
  const name = pl.watchlist.toggle.replace('{{title}}', 'Diuna')
  const add = (await screen.findAllByRole('button', { name })).at(-1)!
  expect(add.getAttribute('aria-pressed')).toBe('false')
  fireEvent.click(add)
  await waitFor(() => expect(add.getAttribute('aria-pressed')).toBe('true'))
  expect(mock.mock.calls.filter(([, init]) => init.method === 'PUT').map(([path, init]) => [path, init.body])).toEqual([
    ['/api/watchlist', JSON.stringify({ mediaId: 'm-1', saved: true })],
  ])

  own()
  fireEvent.click(screen.getByRole('link', { name: pl.nav.watchlist }))
  expect(await screen.findByText(pl.watchlist.hidden)).toBeTruthy()
  expect(screen.queryByRole('link', { name: /Ukryty/ })).toBeNull()
  fireEvent.click(screen.getByRole('button', { name }))
  await waitFor(() => expect(screen.queryByText('Diuna')).toBeNull())
  expect(screen.getByText('Ukryty')).toBeTruthy()
})

test('panel kluczy pokazuje stan i końcówkę, a nie klucz', async () => {
  serve({ user: admin })
  open('/settings/integrations')
  await screen.findByText(pl.dataAge.title)
  expect(await screen.findByText(/1234/)).toBeTruthy()
  expect(screen.getAllByText(pl.integrations.set)).toHaveLength(2)
  expect(screen.getAllByText(pl.integrations.notSet)).toHaveLength(3)
  fireEvent.change(screen.getByLabelText(pl.integrations.newKey.replace('{{name}}', 'TVDB')), { target: { value: 'x' } })
  fireEvent.click(screen.getAllByRole('button', { name: pl.integrations.save })[1])
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.invalid_key)
})

test('zmiana adresu i usunięcie konta dopiero po potwierdzeniu tożsamości', async () => {
  const mock = serve({ user: admin })
  open('/account')
  expect(await screen.findAllByText(pl.account.confirmFirst)).toHaveLength(2)
  fireEvent.change(await screen.findByLabelText(pl.password), { target: { value: 'haslo' } })
  fireEvent.click(screen.getByRole('button', { name: pl.confirm.submit }))

  fireEvent.change(await screen.findByLabelText(pl.emailChange.new), { target: { value: 'nowy@example.test' } })
  fireEvent.click(screen.getByRole('button', { name: pl.emailChange.submit }))
  expect(await screen.findByText(/nowy@example.test/)).toBeTruthy()

  fireEvent.click(screen.getByLabelText(pl.deleteAccount.agree))
  fireEvent.click(screen.getByRole('button', { name: pl.deleteAccount.submit }))
  await waitFor(() => expect(mock.mock.calls.some(([path, init]) => path === '/api/account?lang=pl' && init.method === 'DELETE')).toBe(true))
})

test('film pokazuje jakość, języki i ostrzeżenie o starych danych', async () => {
  serve({ user: admin })
  open('/movies/m-1')
  expect(await screen.findByRole('heading', { name: 'Diuna' })).toBeTruthy()
  for (const text of ['2021 · 155 minut · Science fiction, Kino drogi', '7,8/10', 'Dune', 'Polska, Związek Radziecki, Kraina Czarów', 'Salon', 'HDR10 · HEVC · Biblioteka: Filmy', 'Biblioteka: Stare', pl.movie.stale.old, pl.movie.noAudioData, pl.movie.noSubtitles, 'Spice.', 'Opis w innym języku: angielski',
    'Denis', 'Zendaya', 'Chani'])
    expect(screen.getByText(text)).toBeTruthy()
})

test('kopie są od najlepszej, a przy serwisach VOD jest wymagany podpis', async () => {
  serve({ user: admin })
  open('/movies/m-1')
  const rows = (await screen.findAllByRole('listitem')).map((row) => row.textContent)
  expect(rows.shift()).toBe('Jellyfin7,8/10')
  expect(rows[0]).toMatch(/^4K Ultra HDSalon/)
  expect(rows.find((row) => row?.includes('Strych'))).toMatch(/^\? nieznanaStrych/)
  expect(rows.filter((row) => row?.includes('Serwis'))).toEqual(['AbonamentSerwis B', 'Serwis B', 'KupnoSerwis C', 'Serwis C'])
  // Logo zamiast nazwy, a gdy się nie wczyta, nazwa wraca.
  const logo = screen.getByRole('img', { name: 'Serwis A' })
  expect([logo.getAttribute('src'), logo.title]).toEqual(['/api/vod-logos/a.jpg', 'Serwis A'])
  fireEvent.error(logo)
  expect(screen.getByText('Serwis A')).toBeTruthy()
  expect(screen.queryByRole('img', { name: 'Serwis A' })).toBeNull()
  expect(screen.getByText('W serwisach VOD: Polska')).toBeTruthy()
  expect(screen.getByText(pl.vod.source)).toBeTruthy()
  // „Gdzie obejrzeć” jest przed listą faktów.
  expect(screen.getByText(pl.movie.where).compareDocumentPosition(screen.getByText(pl.movie.directors)) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()

  fireEvent.click(screen.getByRole('link', { name: pl.about.title }))
  expect(await screen.findByText(/uses TMDB and the TMDB APIs but is not endorsed/)).toBeTruthy()
  expect(screen.getByAltText('TMDB')).toBeTruthy()
})

test('ścieżki: język strony pierwszy, każda w swoim wierszu, a napisy bez powtórzeń', async () => {
  serve({ user: admin })
  open('/movies/m-1')
  const lists = async (label: string) => {
    const [term] = await screen.findAllByText(label)
    return [...term.nextElementSibling!.querySelectorAll('li')].map((row) => row.textContent)
  }
  expect(await lists(pl.movie.audio)).toEqual(['polski 5.1 Dolby Digital', 'polski stereo AAC', 'angielski 7.1 Dolby TrueHD', 'nieznany język 3 kan. wma-x'])
  expect(await lists(pl.movie.subtitles)).toEqual(['polski', 'angielski', 'nieznany język'])
  own()
  fireEvent.change(screen.getByRole('combobox', { name: pl.language }), { target: { value: 'en' } })
  await waitFor(async () => expect((await lists(en.movie.audio))[0]).toBe('English 7.1 Dolby TrueHD'))
})

test('długa lista napisów rozwija się po kliknięciu', async () => {
  const copy = movie.servers[1].copies[0]
  const before = copy.subtitles
  copy.subtitles = ['eng', 'deu', 'fra', 'spa', 'ita', 'ces', 'slk', 'ukr', 'swe', 'pol'].map((language) => ({ language }))
  serve({ user: admin })
  open('/movies/m-1')
  expect(await screen.findByText('polski', { selector: 'li' })).toBeTruthy()
  expect(screen.queryByText('szwedzki')).toBeNull()
  const more = screen.getByRole('button', { name: 'Pokaż jeszcze 2' })
  expect(more.getAttribute('aria-expanded')).toBe('false')
  fireEvent.click(more)
  expect(screen.getByText('szwedzki')).toBeTruthy()
  copy.subtitles = before
})

test('własny i domyślny wygląd zapisują się i działają od razu', async () => {
  const mock = serve({ user: admin })
  const { container } = open('/account')
  const saved = () => mock.mock.calls.filter(([path]) => path.endsWith('/skin')).map(([path, init]) => [path, init.body])
  const shown = () => document.documentElement.dataset.skin
  expect(((await screen.findByLabelText('Domyślny (Sala kinowa)')) as HTMLInputElement).checked).toBe(true)
  expect(shown()).toBe('cinema')
  fireEvent.click(screen.getByLabelText('Plakatownia'))
  fireEvent.click(screen.getByRole('button', { name: pl.skin.save }))
  await waitFor(() => expect(shown()).toBe('poster'))
  fireEvent.click(screen.getByLabelText('Domyślny (Sala kinowa)'))
  fireEvent.click(screen.getByRole('button', { name: pl.skin.save }))
  await waitFor(() => expect(shown()).toBe('cinema'))

  administration()
  fireEvent.click(screen.getByRole('link', { name: pl.nav.settings }))
  fireEvent.click(await screen.findByLabelText('Archiwum'))
  fireEvent.click(screen.getByRole('button', { name: pl.skin.save }))
  await waitFor(() => expect(shown()).toBe('archive'))
  expect(saved()).toEqual([
    ['/api/account/skin', '{"skin":"poster"}'], ['/api/account/skin', '{"skin":null}'], ['/api/admin/skin', '{"skin":"archive"}'],
  ])
  expect(container.querySelector('[style]')).toBeNull()
})

test.each(skins.map((skin) => skin.id))('strona główna: nowości, lista i to, czego nie ma na moich serwerach: %s', async (skin) => {
  serve({ skin, user: { ...admin, isMainAdmin: false, managesServers: false, canModerate: false }, home: { ...home, featured: movie } })
  open('/')
  await screen.findAllByText('Wymarzony')
  const text = document.querySelector('main')!.textContent!
  const places = ['newMovies', 'newSeries', 'watchlist', 'elsewhere'].map((id) => text.indexOf(pl.home.sections[id as keyof typeof pl.home.sections]))
  expect(places).toEqual([...places].sort((a, b) => a - b))
  expect(places[0]).toBeGreaterThanOrEqual(0)
  // Tytuł z dużej karty nie powtarza się w rzędzie pod nią. W plakatach dużej karty nie ma.
  const news = within(skin === 'poster' ? screen.getByRole('list', { name: pl.home.sections.newMovies }) : screen.getByRole('region', { name: pl.home.sections.newMovies }))
  expect(news.queryAllByText('Diuna')).toHaveLength(skin === 'poster' ? 1 : 0)
  expect(news.getByText('6,4')).toBeTruthy()
  expect(text).toMatch(/dzisiaj/)
  expect(text).toContain('Sezon 2 · Odcinek 3')
  expect(text).toMatch(/2 sty 2020/)
  // Film spoza moich serwerów jest oznaczony, a część bez dalszego ciągu nie ma odnośnika.
  expect(screen.getAllByRole('link', { name: /Cudzy/ }).at(-1)!.textContent).toContain(pl.catalog.unavailable)
  expect(screen.queryByRole('link', { name: `Zobacz wszystkie: ${pl.home.sections.elsewhere}` })).toBeNull()
  expect(screen.getByRole('link', { name: `Zobacz wszystkie: ${pl.home.sections.newMovies}` }).getAttribute('href')).toBe('/movies?sort=added&available=true')
  expect(screen.getByText(pl.vod.source)).toBeTruthy()

  fireEvent.click(screen.getByRole('link', { name: pl.kinds.movie }))
  expect(await screen.findByText('50 tytułów')).toBeTruthy()
})

test.each(skins.map((skin) => skin.id))('strona główna mówi, co dalej, gdy portal jest pusty albo nie ma serwera: %s', async (skin) => {
  const viewer = { ...admin, isMainAdmin: false, managesServers: false, canModerate: false }
  const nothing = { hasTitles: false, hasServer: false, featured: null, sections: [] as object[] }
  const cases: [User, object, string, string | null][] = [
    [admin, nothing, pl.home.emptyAdmin, pl.home.openServers],
    [viewer, nothing, pl.home.emptyText, null],
    [viewer, { ...nothing, hasTitles: true, sections: home.sections.slice(4) }, pl.home.noServerText, pl.home.openCatalog],
    [viewer, { ...nothing, hasTitles: true, hasServer: true }, pl.home.nothingNewText, pl.home.openCatalog],
  ]
  for (const [user, data, text, link] of cases) {
    serve({ skin, user, home: data })
    open('/')
    expect(await screen.findByText(text)).toBeTruthy()
    if (link) expect(screen.getByRole('link', { name: link })).toBeTruthy()
    cleanup()
  }
})

test('stara zakładka z filtrem prowadzi do katalogu, a awaria ekranu nie zostawia pustej strony', async () => {
  const mock = serve({ user: admin })
  open('/?q=diuna')
  await listed(mock, 'page=1&q=diuna&type=movie')
  cleanup()
  const log = vi.spyOn(console, 'error').mockImplementation(() => undefined)
  serve({ user: admin, home: { hasTitles: true } })
  open('/')
  expect(await screen.findByText(pl.failure.crash)).toBeTruthy()
  fireEvent.click(screen.getByRole('link', { name: pl.kinds.movie }))
  expect(await screen.findByText('50 tytułów')).toBeTruthy()
  log.mockRestore()
})

test('nieznana zapisana skórka nie psuje strony, a skórka przed logowaniem jest domyślna', async () => {
  serve({ user: admin, skin: 'dawna-skorka' })
  open('/movies')
  expect(await screen.findByText('50 tytułów')).toBeTruthy()
  expect(document.documentElement.dataset.skin).toBe('cinema')
  cleanup()
  document.documentElement.dataset.skin = 'archive'
  vi.stubGlobal('fetch', vi.fn(() => new Promise(() => undefined)))
  open('/')
  expect(document.documentElement.dataset.skin).toBe('archive')
})

test('lista „Chcę obejrzeć” ma filtr serwisów VOD', async () => {
  const mock = serve({ user: admin, skin: 'archive' })
  open('/watchlist')
  fireEvent.click(await screen.findByLabelText(pl.filters.vod))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/watchlist?lang=pl&page=1&vod=true')).toBe(true))
})

test.each(['none', 'unchecked', 'unmatched', 'disabled'] as const)('serwisy VOD: stan %s', async (status) => {
  const before = movie.vod
  movie.vod = status === 'disabled' ? { status } : { status, country: 'PL', checkedAt: null, link: null, offers: [] }
  serve({ user: admin })
  open('/movies/m-1')
  await screen.findByRole('heading', { name: 'Diuna' })
  for (const other of ['none', 'unchecked', 'unmatched'] as const) expect(screen.queryAllByText(pl.vod[other])).toHaveLength(other === status ? 1 : 0)
  expect(screen.queryAllByText(pl.vod.source)).toHaveLength(status === 'disabled' ? 0 : 1)
  movie.vod = before
})

test('serwisy VOD włącza się w ustawieniach, a bez klucza jest wyjaśnienie', async () => {
  serve({ user: admin })
  open('/settings/integrations')
  fireEvent.click(await screen.findByLabelText(pl.vod.enabled))
  fireEvent.click(screen.getByRole('button', { name: pl.vod.save }))
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.no_tmdb_key)
  cleanup()

  const mock = serve({ user: admin, mail: true })
  open('/settings/integrations')
  fireEvent.click(await screen.findByLabelText(pl.vod.enabled))
  fireEvent.change(screen.getByLabelText(pl.vod.country), { target: { value: 'DE' } })
  fireEvent.click(screen.getByRole('button', { name: pl.vod.save }))
  expect(await screen.findByText('Sprawdzone tytuły: 5 z 20')).toBeTruthy()
  const sent = mock.mock.calls.find(([path, init]) => path === '/api/admin/vod' && init.method === 'PUT')
  expect(JSON.parse(String(sent![1].body))).toEqual({ enabled: true, country: 'DE' })
})

test('limit 6 miesięcy jest domyślnie wyłączony, a przed włączeniem widać, ilu danych dotyczy', async () => {
  const mock = serve({ user: admin, mail: true, more: { 'GET /api/admin/vod': () => Response.json({ enabled: true, country: 'PL', countries: ['PL'], sixMonths: false, old: { titles: 12, pictures: 340 } }) } })
  open('/settings/integrations')
  const box = (await screen.findByLabelText(pl.vod.sixMonths)) as HTMLInputElement
  expect(box.checked).toBe(false)
  expect(screen.getByText(/odpowiadasz za to jako administrator/)).toBeTruthy()
  expect(screen.getByText(/tytuły 12, zdjęcia i logotypy 340/)).toBeTruthy()
  expect(screen.getByRole('link', { name: pl.vod.sixMonthsTerms }).getAttribute('href')).toBe('https://www.themoviedb.org/api-terms-of-use')
  fireEvent.click(box)
  fireEvent.click(screen.getByRole('button', { name: pl.vod.save }))
  await waitFor(() => expect(sent(mock, '/api/admin/vod', 'PUT')).toEqual([{ enabled: true, country: 'PL', sixMonths: true }]))
})

test('wiek danych pokazuje liczbę zapytań przed zmianą i po niej', async () => {
  const mock = serve({ user: admin })
  open('/settings/integrations')
  const old = (await screen.findByLabelText(new RegExp(`^${pl.dataAge.oldDays.replace(/[()]/g, '.')}`))) as HTMLInputElement
  expect(screen.getByText(/dobę w tle: TMDB 143, TheTVDB 12\./).textContent).not.toContain('Po zmianie')
  fireEvent.change(old, { target: { value: '60' } })
  expect((await screen.findByText(/Po zmianie: TMDB 72, TheTVDB 6\./)).textContent).toContain('TMDB 143')
  fireEvent.click(screen.getByRole('button', { name: pl.dataAge.save }))
  expect(await screen.findByText(pl.dataAge.saved)).toBeTruthy()
  expect(sent(mock, '/api/admin/data-age', 'PUT')).toEqual([{ newHours: 24, openDays: 7, oldDays: 60 }])
})

const crowd = Array.from({ length: 15 }, (_, index) => ({ personId: index + 1, name: `Osoba ${index + 1}`, role: 'actor', character: `Rola ${index + 1}`, figure: 'female', faceUrl: index === 0 ? '/api/people/1/face?v=1' : null, mayAsk: index !== 0 && index !== 2 }))

test('strona prosi o zdjęcia tylko tych osób, które widać, a o resztę po rozwinięciu', async () => {
  let ready = false
  const mock = serve({ user: admin, more: {
    'GET /api/movies/m-1': () => Response.json({ ...movie, people: [{ ...crowd[1], role: 'director', character: null }, ...crowd] }),
    'POST /api/people/faces': () => Response.json(ready ? { faces: [{ personId: 13, faceUrl: '/api/people/13/face?v=2' }], waiting: false } : { faces: [{ personId: 2, faceUrl: '/api/people/2/face?v=2' }], waiting: false }),
  } })
  open('/movies/m-1')
  const cast = await screen.findByRole('region', { name: pl.movie.actors })
  const asked = () => mock.mock.calls.filter(([path]) => path === '/api/people/faces').map(([, init]) => JSON.parse(String(init.body)).personIds)
  // Bez osoby, której zdjęcie już jest, i tej, której TMDB zdjęcia nie ma. Reżyserka gra też w filmie, więc jest raz.
  await waitFor(() => expect(asked()).toEqual([[2, 4, 5, 6, 7, 8, 9, 10, 11, 12]]))
  const urls = () => [...cast.querySelectorAll('img')].map((image) => image.getAttribute('src'))
  await waitFor(() => expect(urls()).toEqual(['/api/people/1/face?v=1', '/api/people/2/face?v=2']))
  // Nazwisko jest obok, więc zdjęcie nie ma opisu, a link ma samo nazwisko.
  expect([...cast.querySelectorAll('img')].every((image) => image.alt === '' && image.getAttribute('loading') === 'lazy')).toBe(true)
  expect(within(cast).getByRole('link', { name: 'Osoba 3' })).toBeTruthy()
  ready = true
  fireEvent.click(within(cast).getByRole('button', { name: /15/ }))
  await waitFor(() => expect(asked()).toHaveLength(2))
  expect(asked()[1]).toEqual(expect.arrayContaining([13, 14, 15]))
  await waitFor(() => expect(urls()).toContain('/api/people/13/face?v=2'))
  // Strona rysuje się ponownie po każdej porcji zdjęć, a obsada ma być nadal jedna.
  expect(screen.getAllByRole('region', { name: pl.movie.actors })).toHaveLength(1)
  // Uszkodzony obraz znika, a rysunek pod nim zostaje.
  fireEvent.error(cast.querySelector('img')!)
  expect(urls()).not.toContain('/api/people/1/face?v=1')
})

test('moderator oznacza błędne zdjęcie osoby i może to cofnąć', async () => {
  let wrong = false
  const person = () => ({ personId: 5, name: 'Denis', photoUrl: wrong ? null : '/api/people/5/photo?v=1', photoIsWrong: wrong, figure: 'male', waiting: false, ready: true, biographyReady: true, titles: [], sameName: 0, people: [] })
  const more = {
    'GET /api/people/5': () => Response.json(person()),
    'PUT /api/admin/people/5/wrong-photo': () => ((wrong = true), new Response(null, { status: 204 })),
    'DELETE /api/admin/people/5/wrong-photo': () => ((wrong = false), new Response(null, { status: 204 })),
  }
  serve({ user: { ...admin, canModerate: false }, more })
  open('/people/5')
  expect(await screen.findByRole('img', { name: 'Denis' })).toBeTruthy()
  expect(screen.queryByRole('button', { name: pl.people.wrongPhoto })).toBeNull()
  cleanup()
  serve({ user: admin, more })
  open('/people/5')
  fireEvent.click(await screen.findByRole('button', { name: pl.people.wrongPhoto }))
  expect(await screen.findByText(pl.people.photoIsWrong)).toBeTruthy()
  expect(screen.queryByRole('img', { name: 'Denis' })).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: pl.people.undoWrong }))
  expect(await screen.findByRole('img', { name: 'Denis' })).toBeTruthy()
})

test('administrator widzi liczbę do moderacji i przypisuje użytkownika', async () => {
  serve({ user: admin, status: 'active' })
  open()
  expect(await screen.findByText('2 pozycje czekają na moderację')).toBeTruthy()
  fireEvent.click(screen.getByRole('link', { name: pl.servers.users }))
  const box = (await screen.findByLabelText('Widz (widz@example.test)')) as HTMLInputElement
  expect(box.checked).toBe(false)
  fireEvent.click(box)
  await waitFor(() => expect((screen.getByLabelText('Widz (widz@example.test)') as HTMLInputElement).checked).toBe(true))
})

test('okładka po błędzie pobierania znika, a zostaje zastępcza grafika', async () => {
  serve({ user: admin, skin: 'poster' })
  const { container } = open('/movies/m-1')
  await screen.findByRole('heading', { name: 'Diuna' })
  fireEvent.error(container.querySelector('img[src="/api/covers/abc"]')!)
  expect(container.querySelector('img[src^="/api/covers/"]')).toBeNull()
})

test('administrator włącza i wyłącza pola importu', async () => {
  const mock = serve({ user: admin })
  open('/settings')
  fireEvent.click(await screen.findByLabelText(pl.settings.fields.descriptions))
  await waitFor(() => expect((screen.getByLabelText(pl.settings.fields.descriptions) as HTMLInputElement).checked).toBe(true))
  fireEvent.click(screen.getByLabelText(pl.settings.fields.genres))
  await waitFor(() => expect((screen.getByLabelText(pl.settings.fields.genres) as HTMLInputElement).checked).toBe(false))
  const sent = mock.mock.calls.filter(([, init]) => init.method === 'PUT').map(([, init]) => JSON.parse(init.body as string))
  expect(sent).toEqual([{ fields: ['genres', 'descriptions'] }, { fields: ['descriptions'] }])
})

const sent = (mock: ReturnType<typeof serve>, path: string, method = 'POST') =>
  mock.mock.calls.filter(([url, init]) => url === path && init.method === method).map(([, init]) => JSON.parse(init.body as string))

test('moderator dopasowuje pozycję i tworzy film', async () => {
  const mock = serve({ user: { ...admin, isMainAdmin: false, managesServers: false } })
  open('/moderation')
  expect(await screen.findByText('Plik.1080p')).toBeTruthy()
  expect(screen.getByText('2 wersje')).toBeTruthy()
  administration()
  expect(screen.queryByRole('link', { name: pl.nav.servers })).toBeNull()

  fireEvent.click(screen.getByRole('button', { name: pl.moderation.decide }))
  fireEvent.change(screen.getByLabelText(pl.edit.title), { target: { value: 'Diuna' } })
  fireEvent.change(screen.getByLabelText('IMDb'), { target: { value: 'tt1160419' } })
  fireEvent.click(screen.getByRole('button', { name: pl.decision.save }))
  expect(await screen.findByText(pl.moderation.empty)).toBeTruthy()
  expect(sent(mock, '/api/admin/moderation/decisions')[0]).toEqual({
    instanceId: 'id-1', key: 'title::plik', action: 'create', title: 'Diuna', language: 'pl', year: null, ids: { imdb: 'tt1160419', tmdb: '', tvdb: '' },
  })
})

test('szukanie filmu do dopasowania', async () => {
  const mock = serve({ user: admin })
  open('/moderation')
  fireEvent.click(await screen.findByRole('button', { name: pl.moderation.decide }))
  fireEvent.change(screen.getByLabelText(pl.decision.search), { target: { value: 'diu' } })
  fireEvent.click(await screen.findByRole('button', { name: pl.decision.choose }))
  expect(await screen.findByText(pl.moderation.empty)).toBeTruthy()
  expect(sent(mock, '/api/admin/moderation/decisions')[0]).toMatchObject({ action: 'match', mediaId: 'm-1' })
})

test('edycja wysyła tylko zmienione pola', async () => {
  const mock = serve({ user: admin })
  open('/movies/m-1/edit')
  fireEvent.change(await screen.findByLabelText(pl.edit.title), { target: { value: 'Diuna: część pierwsza' } })
  fireEvent.click(screen.getAllByRole('button', { name: pl.edit.save })[1])
  const path = '/api/admin/movies/m-1/changes'
  await waitFor(() => expect(sent(mock, path)).toEqual([{ changes: [{ field: 'title', language: 'pl', value: 'Diuna: część pierwsza' }] }]))
  fireEvent.click(await screen.findByRole('button', { name: `${pl.history.fields.year} ✕` }))
  await waitFor(() => expect(sent(mock, path)[1]).toEqual({ changes: [{ field: 'year', useImport: true }] }))
})

test('historia pokazuje, kto i co zmienił, oraz powód odmowy cofnięcia', async () => {
  serve({ user: admin })
  open('/history')
  expect(await screen.findByText('Rok: 2020 → 2021')).toBeTruthy()
  expect(screen.getByText(`Okładka: ${pl.history.coverReplaced}`)).toBeTruthy()
  expect(screen.getAllByText(/· admin@example.test/)).toHaveLength(2)
  fireEvent.click(screen.getByRole('button', { name: pl.history.undoButton }))
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.changed_later)
})

test('zaproszenie zakłada konto i znika z paska adresu', async () => {
  const mock = serve({})
  open('/join#dobry')
  expect(((await screen.findByLabelText(pl.email)) as HTMLInputElement).value).toBe('nowy@example.test')
  fireEvent.change(screen.getByLabelText(new RegExp(`^${pl.displayName}`)), { target: { value: 'Nowy' } })
  fireEvent.change(screen.getByLabelText(new RegExp(`^${pl.newPassword.label}`)), { target: { value: 'dlugie haslo 1' } })
  fireEvent.change(screen.getByLabelText(pl.newPassword.repeat), { target: { value: 'dlugie haslo 1' } })
  fireEvent.click(screen.getByLabelText(pl.legal.accept))
  fireEvent.click(screen.getByRole('button', { name: pl.join.submit }))
  expect(await screen.findByRole('button', { name: i18n.t('menu.open', { name: 'Nowy' }) })).toBeTruthy()
  expect(sent(mock, '/api/join')).toEqual([{ token: 'dobry', displayName: 'Nowy', password: 'dlugie haslo 1', terms: 1 }])
})

test('zużyty link pokazuje powód', async () => {
  serve({})
  open('/join#zly')
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.link_invalid)
})

test('prośba o nowe hasło jest dostępna tylko z pocztą', async () => {
  serve({})
  open('/')
  expect(await screen.findByText(pl.login.noMail)).toBeTruthy()
  cleanup()

  serve({ mail: true })
  open('/')
  fireEvent.click(await screen.findByRole('link', { name: pl.forgot.title }))
  fireEvent.change(await screen.findByLabelText(pl.email), { target: { value: 'ktos@example.test' } })
  fireEvent.click(screen.getByRole('button', { name: pl.forgot.submit }))
  expect(await screen.findByText(pl.forgot.sent)).toBeTruthy()
})

test('zaproszenie bez poczty pokazuje link, a role zapisują się razem', async () => {
  const mock = serve({ user: admin, status: 'active' })
  open('/users')
  fireEvent.change(await screen.findByLabelText(pl.email), { target: { value: 'nowy@example.test' } })
  fireEvent.click(screen.getByRole('button', { name: pl.users.createInvitation }))
  expect(await screen.findByText('http://portal.test/join#abc')).toBeTruthy()
  expect(sent(mock, '/api/admin/invitations')[0]).toMatchObject({ email: 'nowy@example.test', send: false })

  fireEvent.click(await screen.findByRole('button', { name: pl.users.roles }))
  fireEvent.click(screen.getByLabelText(pl.users.moderatorHint))
  fireEvent.click(await screen.findByLabelText('Administrator serwera Salon'))
  fireEvent.click(screen.getByRole('button', { name: pl.users.saveRoles }))
  await waitFor(() => {
    const call = mock.mock.calls.find(([url]) => url === '/api/admin/users/u-1/roles')
    expect(JSON.parse(call![1].body as string)).toEqual({ isMainAdmin: false, isModerator: true, instances: ['id-1'] })
  })
})

test('administrator serwera nie zmienia jego stanu i dodaje osoby po adresie', async () => {
  serve({ user: { ...admin, isMainAdmin: false, canModerate: false }, status: 'active' })
  open('/servers')
  expect(await screen.findByText('Salon')).toBeTruthy()
  expect(screen.queryByRole('button', { name: pl.servers.add })).toBeNull()
  expect(screen.queryByRole('button', { name: pl.servers.block })).toBeNull()
  expect(screen.queryByRole('link', { name: pl.nav.users })).toBeNull()
  fireEvent.click(screen.getByRole('link', { name: pl.servers.users }))
  fireEvent.change(await screen.findByLabelText(pl.email), { target: { value: 'nikt@example.test' } })
  fireEvent.click(screen.getByRole('button', { name: pl.assignments.addButton }))
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.no_such_account)
})

test('drugi krok po haśle: zły kod, powrót i dobry kod', async () => {
  serve({})
  open()
  const signIn = async () => {
    fireEvent.change(await screen.findByLabelText(pl.email), { target: { value: 'a@example.test' } })
    fireEvent.change(screen.getByLabelText(pl.password), { target: { value: 'dwa kroki' } })
    fireEvent.click(screen.getByRole('button', { name: pl.login.submit }))
    return screen.findByLabelText(new RegExp(`^${pl.secondStep.code}`))
  }
  fireEvent.change(await signIn(), { target: { value: '000000' } })
  fireEvent.click(screen.getByRole('button', { name: pl.login.submit }))
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.wrong_code)
  fireEvent.click(screen.getByRole('button', { name: pl.backToLogin }))
  fireEvent.change(await signIn(), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: pl.login.submit }))
  expect(await screen.findByText(pl.servers.empty)).toBeTruthy()
})

test('passkeys i Google są tylko pod adresem portalu', async () => {
  serve({ extra: { google: true, passkeys: true } })
  open()
  expect(await screen.findByRole('button', { name: pl.passkey.use })).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.google.continue }))
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.google_unavailable)
  cleanup()
  serve({ extra: { google: true, passkeys: true, publicUrl: 'https://filmy.example.test' } })
  open()
  expect((await screen.findByRole('link', { name: 'https://filmy.example.test' })).getAttribute('href')).toBe('https://filmy.example.test')
  expect(screen.queryByRole('button', { name: pl.passkey.use })).toBeNull()
  expect(screen.queryByRole('button', { name: pl.google.continue })).toBeNull()
})

test('włączenie kodów wymaga potwierdzenia i pokazuje kody odzyskiwania', async () => {
  serve({ user: admin })
  open('/account')
  fireEvent.change(await screen.findByLabelText(pl.password), { target: { value: 'haslo' } })
  expect(screen.queryByRole('button', { name: pl.security.totpAdd })).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: pl.confirm.submit }))
  fireEvent.click(await screen.findByRole('button', { name: pl.security.totpAdd }))
  expect(await screen.findByRole('img', { name: pl.security.qr })).toBeTruthy()
  expect(screen.getByText('ABCDEFGH')).toBeTruthy()
  fireEvent.change(screen.getByLabelText(pl.security.totpCode), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: pl.security.totpConfirm }))
  expect(await screen.findByText('AAAA-BBBB-CCCC-DDDD')).toBeTruthy()
  expect(await screen.findByRole('button', { name: pl.security.totpRemove })).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.security.codesSaved }))
  expect(screen.queryByText('AAAA-BBBB-CCCC-DDDD')).toBeNull()
})

test('administrator potwierdza się i wyłącza komuś drugi krok', async () => {
  const mock = serve({ user: admin })
  open('/users')
  fireEvent.click(await screen.findByRole('button', { name: pl.users.disableMfa }))
  fireEvent.change(await screen.findByLabelText(pl.password), { target: { value: 'haslo' } })
  fireEvent.click(screen.getByRole('button', { name: pl.confirm.submit }))
  await waitFor(() => expect(mock.mock.calls.filter(([path]) => path === '/api/admin/users/u-1/disable-mfa')).toHaveLength(2))
  await waitFor(() => expect(screen.queryByLabelText(pl.password)).toBeNull())
})

test('Google: wynik nieudanego logowania i ustawienia bez pokazywania sekretu', async () => {
  serve({ user: admin })
  open('/google#google_link_first')
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.google_link_first)
  cleanup()
  open('/settings/google')
  expect(await screen.findByText('http://portal.test/api/google/callback')).toBeTruthy()
  expect((screen.getByLabelText(new RegExp(`^${pl.google.clientSecret}`)) as HTMLInputElement).value).toBe('')
})

test('kopie: folder, klucze i harmonogram z podglądem', async () => {
  const mock = serve({ user: admin, backups: { folder: { ...backups.folder, status: 'unconfirmed', sameDisk: true }, keysSaved: false,
    runs: [{ runId: 'r-1', kind: 'manual', status: 'failed', error: 'disk_full', bytes: null, createdAt: '2026-12-26T10:00:00Z', removedAt: null }] } })
  open('/settings/backups')
  expect(await screen.findByText(pl.backups.sameDisk)).toBeTruthy()
  expect(screen.getByText(pl.backups.keysText)).toBeTruthy()
  expect(screen.getByText(pl.backups.problems.disk_full)).toBeTruthy()
  // Bez potwierdzonego folderu nie da się zrobić kopii.
  expect((screen.getByRole('button', { name: pl.backups.now }) as HTMLButtonElement).disabled).toBe(true)
  expect(await screen.findByText(/Zostanie 14 kopii/)).toBeTruthy()
  expect(screen.getByText(pl.backups.previewTooBig)).toBeTruthy()

  fireEvent.click(screen.getByRole('checkbox', { name: pl.backups.enabled }))
  fireEvent.change(screen.getByLabelText(pl.backups.frequency), { target: { value: '7' } })
  fireEvent.change(screen.getByLabelText(new RegExp(`^${pl.backups.time}`)), { target: { value: '04:30' } })
  fireEvent.change(screen.getByLabelText(pl.backups.daily), { target: { value: '5' } })
  fireEvent.click(screen.getByRole('button', { name: pl.backups.save }))
  await screen.findByText(pl.backups.saved)
  const sent = mock.mock.calls.find(([path, init]) => path === '/api/admin/backups' && init?.method === 'PUT')
  expect(JSON.parse(sent![1]!.body as string)).toMatchObject({ enabled: true, weekday: 7, hour: 4, minute: 30, daily: 5, weekly: 4, monthly: 6 })
  fireEvent.click(screen.getByRole('button', { name: pl.backups.accept }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/admin/backups/folder')).toBe(true))
})

test('nieudane kopie ostrzegają na każdym ekranie, ale tylko głównego administratora', async () => {
  serve({ user: admin, backups: { problem: 'folder_missing' } })
  open('/watchlist')
  expect((await screen.findByText(new RegExp(pl.backups.alert))).textContent).toContain(pl.backups.open)
  cleanup()
  serve({ user: { ...admin, isMainAdmin: false }, backups: { problem: 'folder_missing' } })
  open('/watchlist')
  await screen.findByText(pl.watchlist.private)
  expect(screen.queryByText(new RegExp(pl.backups.alert))).toBeNull()
})

test('niedziałający magazyn obrazków ostrzega na każdym ekranie, a ekran kopii mówi, co sprawdzić', async () => {
  const pictures = { kind: 's3', problem: 'denied', count: 5, bytes: 1_000_000, waiting: 0 }
  serve({ user: admin, backups: { pictures } })
  open('/watchlist')
  await screen.findByText(new RegExp(pl.backups.pictures.alert))
  cleanup()
  serve({ user: admin, backups: { pictures } })
  open('/settings/backups')
  await screen.findByText(pl.backups.pictures.problems.denied)
  expect(screen.getByText(new RegExp(pl.backups.pictures.kinds.s3))).toBeTruthy()
})

test('ustawienia wymieniają wszystkie połączenia z Internetem', async () => {
  serve({ user: admin })
  open('/settings/integrations')
  for (const { name, text } of Object.values(pl.traffic.places)) {
    expect((await screen.findAllByText(name)).length).toBeGreaterThan(0)
    expect(screen.getByText(text)).toBeTruthy()
  }
})

test('zwykły użytkownik nie otworzy ekranu serwerów', async () => {
  serve({ user: { ...admin, isMainAdmin: false, managesServers: false, canModerate: false } })
  open('/servers')
  expect(await screen.findByText(pl.failure.notFound)).toBeTruthy()
})

test('oba języki mają te same klucze', () => {
  const keys = (value: object, prefix = ''): string[] =>
    Object.entries(value).flatMap(([key, child]) =>
      typeof child === 'object' ? keys(child, `${prefix}${key}.`) : [prefix + key])
  // Polski ma dodatkowe formy liczby mnogiej.
  const common = keys(pl).filter((key) => !/_(few|many)$/.test(key))
  expect(keys(en).sort()).toEqual(common.sort())
})

test('zatrzymany skan mówi dlaczego i proponuje wolniejsze tempo', async () => {
  const mock = serve({ user: admin, mail: true, alert: 'stopped', tmdb: { enabled: true, scans: [scan] } })
  open('/')
  // Ostrzeżenie widać poza ekranem integracji.
  expect(await screen.findByText(new RegExp(filled(pl.tmdb.alerts.stopped)))).toBeTruthy()
  fireEvent.click(screen.getByRole('link', { name: filled(pl.tmdb.open) }))
  expect(await screen.findByText(new RegExp(filled(pl.scan.reasons.rate_limited)))).toBeTruthy()
  expect(screen.queryByText(new RegExp(filled(pl.tmdb.alerts.stopped)))).toBeNull()
  expect(screen.getByText(/2000 z 5000|2\s000 z 5000/)).toBeTruthy()
  expect((await screen.findByRole('link', { name: 'Bez ID (2001)' })).getAttribute('href')).toBe('/movies/m-1/edit')
  fireEvent.click(screen.getByRole('button', { name: pl.scan.resume }))
  expect((screen.getByRole('radio', { name: new RegExp(`^${pl.scan.modes.slow}`) }) as HTMLInputElement).checked).toBe(true)
  expect(screen.getByText(/co najmniej 50 min/)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.scan.start }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/admin/tmdb/scans/s-1')).toBe(true))
  const sent = mock.mock.calls.find(([path]) => path === '/api/admin/tmdb/scans/s-1')
  expect(JSON.parse(String(sent![1].body))).toMatchObject({ action: 'start', options: { mode: 'slow' } })
})

test('przed końcem przerwy nie da się wznowić', async () => {
  serve({ user: admin, tmdb: { enabled: true, scans: [{ ...scan, resumeAt: new Date(Date.now() + 60_000).toISOString() }] } })
  open('/settings/integrations')
  expect(((await screen.findByRole('button', { name: pl.scan.resume })) as HTMLButtonElement).disabled).toBe(true)
})

test('klucz TMDB można sprawdzić przed zapisaniem', async () => {
  const mock = serve({ user: admin })
  open('/settings/integrations')
  fireEvent.change(await screen.findByLabelText(pl.integrations.newKey.replace('{{name}}', 'TMDB')), { target: { value: 'wpisany-klucz-123' } })
  fireEvent.click(screen.getAllByRole('button', { name: pl.keyTest.typed })[0])
  expect(await screen.findByText(filled(pl.keyTest.account_blocked), undefined, { timeout: 3000 })).toBeTruthy()
  const sent = mock.mock.calls.find(([path]) => path === '/api/admin/integrations/tmdb/tests')
  expect(JSON.parse(String(sent![1].body))).toEqual({ value: 'wpisany-klucz-123' })
})

test('ocena ma podpis źródła na kafelku i na stronie filmu', async () => {
  serve({ user: admin })
  open('/watchlist')
  expect((await screen.findAllByAltText('TMDB')).length).toBeGreaterThan(0)
  expect(screen.getAllByText('8,1').length).toBeGreaterThan(0)
})

test('serwer pokazuje biblioteki, wynik synchronizacji i prowadzi do zawężonych list', async () => {
  const mock = serve({ user: admin, status: 'active' })
  open()
  expect(await screen.findByRole('heading', { name: 'Dla dzieci' })).toBeTruthy()
  const library = screen.getByRole('heading', { name: 'Filmy' }).closest('li')!
  expect(within(library).getByRole('link', { name: '4' }).getAttribute('href')).toBe('/?library=id-1.b-1')
  // Pusta biblioteka też jest na liście, ale nie ma dokąd prowadzić.
  expect(within(screen.getByRole('heading', { name: 'Dla dzieci' }).closest('li')!).queryByRole('link')).toBeNull()
  expect(screen.getByText(/1 z 4/)).toBeTruthy()
  expect(screen.getByText(/Brakuje jeszcze 2 okładek/)).toBeTruthy()
  expect(screen.getByText(new RegExp(pl.lastSync.reasons.unsupported_type))).toBeTruthy()
  expect(screen.getByText(new RegExp(pl.lastSync.reasons.other))).toBeTruthy()
  fireEvent.click(within(library).getByRole('link', { name: '2' }))
  expect(await screen.findByRole('link', { name: pl.moderation.showAll })).toBeTruthy()
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/admin/moderation?ignored=false&page=1&instance=id-1&library=b-1')).toBe(true))
})

test('serwer liczy seriale i odcinki osobno, a sumę pokazuje od dwóch bibliotek', async () => {
  serve({ user: admin, status: 'active' })
  open()
  const library = within((await screen.findByRole('heading', { name: 'Seriale' })).closest('li')!)
  expect(library.getByText(pl.libraries.episodes).nextSibling!.textContent).toBe('60')
  expect(library.getByText(pl.libraries.waitingForSeries).nextSibling!.textContent).toBe('7')
  expect(screen.getByRole('heading', { name: pl.libraries.total })).toBeTruthy()
  cleanup()
  serve({ user: admin, status: 'active', libraries: { ...libraries, libraries: libraries.libraries.slice(0, 1) } })
  open()
  await screen.findByRole('heading', { name: 'Filmy' })
  expect(screen.queryByRole('heading', { name: pl.libraries.total })).toBeNull()
})

test('pierwszy import pokazuje postęp, a potem datę zakończenia', async () => {
  serve({ user: admin, status: 'active', libraries: { ...libraries, lastSync: null, firstImport: { completedAt: null, saved: 200, received: 900 } } })
  open()
  expect(await screen.findByText(pl.firstImport.running)).toBeTruthy()
  expect(screen.getByText(new RegExp(pl.firstImport.items)).textContent).toContain('200 z 900')
  cleanup()
  serve({ user: admin, status: 'active', libraries: { ...libraries, firstImport: { completedAt: '2026-12-26T10:00:00Z', saved: 0, received: 0 } } })
  open()
  expect(await screen.findByText(/Pierwszy import zakończony: 26 gru 2026/)).toBeTruthy()
  expect(screen.queryByText(pl.firstImport.running)).toBeNull()
})

test('decyzja o serialu szuka tylko seriali i tak o nich mówi', async () => {
  const mock = serve({ user: admin, groups: [{ item: { ...group, type: 'series' }, candidates: [] }] })
  open('/moderation')
  expect(await screen.findByText(pl.moderation.series)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.moderation.decide }))
  expect(await screen.findByText(pl.decision.match_series)).toBeTruthy()
  fireEvent.change(screen.getByRole('searchbox'), { target: { value: 'x' } })
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/admin/movies?type=series&query=x')).toBe(true))
})

test('administrator serwera idzie z biblioteki do listy tylko do odczytu', async () => {
  const mock = serve({ user: { ...admin, isMainAdmin: false, canModerate: false }, status: 'active' })
  open()
  const library = (await screen.findByRole('heading', { name: 'Filmy' })).closest('li')!
  fireEvent.click(within(library).getByRole('link', { name: '2' }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/admin/instances/id-1/pending?page=1&library=b-1')).toBe(true))
})

const server = { name: 'Salon', files: 1, pluginVersion: '0.1.2', lastSeenAt: '2026-12-26T10:00:00Z', finishedAt: null, state: 'idle', came: 0, missed: 0, gone: 0 }

test('częściowe odświeżenie mówi, ile plików przyszło, a ile nie', async () => {
  serve({ user: admin, refresh: { servers: [{ ...server, files: 3, state: 'partly', came: 1, missed: 2, gone: 1, finishedAt: '2026-12-26T10:00:00Z' }] } })
  open('/movies/m-1')
  const row = (await screen.findByText('Jellyfin (Salon):')).parentElement!
  expect(row.textContent).toContain('1 z 4 plików')
  expect(row.textContent).toContain('Danych 2 plików serwer nie przysłał na czas')
  expect(row.textContent).toContain('1 pliku nie ma już na serwerze')
})

test('odświeżenie filmu mówi, skąd przyjdą dane i na co czeka', async () => {
  const mock = serve({ user: admin, refresh: { servers: [{ ...server, state: 'waiting' }, { ...server, name: 'Stary', pluginVersion: '0.1.1', state: 'noReply' }] } })
  open('/movies/m-1')
  expect(await screen.findByText(pl.refresh.what)).toBeTruthy()
  // Wiersz na źródło: co przyjdzie, kiedy i co widać teraz. Zakres importu decyduje o tym, co da Jellyfin.
  const row = (name: string) => screen.getByText(`${name}:`).parentElement!.textContent
  expect(row('TMDB')).toBe(`TMDB: ${pl.refresh.gives.tmdb}Teraz: jeszcze nie pytano.`)
  expect(row('TheTVDB')).toBe('TheTVDB: tylko seriale.')
  expect(row('Jellyfin (Salon)')).toContain('Jellyfin (Salon): opis, okładka, jakość, dźwięk i napisy. Do 15 minut.Teraz: ')
  // Domyślnie zwinięte, ale widać, że coś trwa.
  expect(screen.getByText(pl.refresh.title).closest('details')!.open).toBe(false)
  expect(screen.getByText(pl.refresh.running)).toBeTruthy()
  expect(screen.getByText(new RegExp(pl.refresh.servers.waiting)).textContent).not.toContain('0.1.2')
  expect(screen.getByText(new RegExp(pl.refresh.servers.noReply)).textContent).toContain('plugin 0.1.1')
  fireEvent.click(screen.getByRole('button', { name: pl.refresh.button }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/admin/refresh')).toBe(true))
  expect(JSON.parse(String(mock.mock.calls.find(([path]) => path === '/api/admin/refresh')![1].body))).toEqual({ mediaIds: ['m-1'] })
})

test('przy serialu teksty o TMDB mówią o serialu i podają liczbę sezonów', async () => {
  const mock = serve({ user: admin, refresh: { tmdb: { hasId: false, waiting: false, checkedAt: null, failed: false } } })
  const answer = mock.getMockImplementation()!
  const show = { ...movie, type: 'series', endYear: null, seriesStatus: null, seasons: [], whole: { seasons: 5, episodes: 62 }, vod: { status: 'unmatched', country: 'PL', checkedAt: null, link: null, offers: [] } }
  mock.mockImplementation(async (path, init) => (path.startsWith('/api/movies/m-1?') ? Response.json(show) : answer(path, init)))
  open('/movies/m-1')
  expect(await screen.findByText(pl.vod.unmatched_series)).toBeTruthy()
  expect(screen.getByText('Według TMDB cały serial ma 5 sezonów i 62 odcinki, bez odcinków specjalnych.')).toBeTruthy()
  expect((await screen.findByText('TMDB:')).parentElement!.textContent).toBe(`TMDB: ${pl.refresh.tmdb.noId_series}`)
})

test('strona serialu pokazuje, czego brakuje, i podaje źródło listy', async () => {
  const mock = serve({ user: admin })
  const answer = mock.getMockImplementation()!
  const row = { numberEnd: null, airDate: '2020-01-02', runtimeMinutes: null, copies: [], shared: [], parts: [], size: 1 }
  const seasons = [
    { number: 1, episodeCount: 1, owned: 1, aired: 2, episodes: [{ ...row, number: 1, title: 'Pilot', copies: [1], state: 'here' }, { ...row, number: 2, title: 'Drugi', state: 'missing' }, { ...row, number: 3, title: null, state: 'upcoming', airDate: '2090-01-02' }] },
    { number: 2, episodeCount: 0, owned: 0, aired: 0, episodes: [{ ...row, number: 1, title: null, airDate: null, state: 'unknown' }] },
  ]
  const show = (change: object) => ({ ...movie, type: 'series', endYear: null, seriesStatus: null, seasons, whole: { seasons: 5, episodes: 62 }, comparison: 'same', ...change })
  let shown = show({})
  mock.mockImplementation(async (path, init) => (path.startsWith('/api/movies/m-1?') ? Response.json(shown) : answer(path, init)))
  open('/movies/m-1')
  expect(await screen.findByText('Masz 1 z 2 wyemitowanych odcinków.')).toBeTruthy()
  // Liczba z TMDB mogłaby się różnić, więc nie stoi obok.
  expect(screen.queryByText(/Według TMDB cały serial/)).toBeNull()
  expect(screen.getByRole('button', { name: /Sezon 1 Masz 1 z 2 · Salon/ })).toBeTruthy()
  expect(screen.getByRole('button', { name: /Sezon 2 Jeszcze nie wyemitowano/ })).toBeTruthy()
  expect(within(screen.getByText('Drugi').closest('li')!).getByText(pl.series.missing)).toBeTruthy()
  expect(within(screen.getByText('Odcinek 3').closest('li')!).getByText(pl.series.upcoming)).toBeTruthy()
  expect(within(screen.getByText('Pilot').closest('li')!).queryByText(pl.series.missing)).toBeNull()
  // „Cały sezon” byłoby nieprawdą, gdy czegoś brakuje.
  expect(screen.queryByText(pl.series.common)).toBeNull()
  expect(screen.getByRole('link', { name: 'TheTVDB.com' }).getAttribute('href')).toBe('https://thetvdb.com/')
  cleanup()
  shown = show({ comparison: 'different', seasons: [{ ...seasons[0], owned: null, aired: null, episodes: seasons[0].episodes.slice(0, 1) }] })
  open('/movies/m-1')
  expect(await screen.findByText(pl.series.different)).toBeTruthy()
  expect(screen.getByText(/Według TMDB cały serial/)).toBeTruthy()
  expect(screen.queryByRole('link', { name: 'TheTVDB.com' })).toBeNull()
})

test('TVDB ma własną kartę, test klucza, PIN i ostrzeżenie', async () => {
  const mock = serve({ user: admin, tvdb: { error: 'invalid_key' }, tvdbAlert: 'choice' })
  open('/settings/integrations')
  expect(await screen.findByRole('heading', { name: /Pobieranie z TVDB/ })).toBeTruthy()
  expect(screen.getByText(/TVDB nie przyjmuje zapisanego klucza/)).toBeTruthy()
  expect(screen.queryByText(pl.tmdb.logos)).toBeNull()
  expect(screen.getByText(pl.integrations.tvdbHint)).toBeTruthy()
  fireEvent.change(screen.getByLabelText(/^PIN/), { target: { value: 'abcd' } })
  fireEvent.click(screen.getByRole('button', { name: pl.integrations.savePin, hidden: true }))
  await waitFor(() => expect(mock.mock.calls.some(([path, init]) => path === '/api/admin/integrations/tvdb-pin' && String(init?.body).includes('abcd'))).toBe(true))
  cleanup()
  serve({ user: admin, tvdbAlert: 'choice' })
  open('/movies')
  expect(await screen.findByText(/jak pobrać dla nich dane z TVDB/)).toBeTruthy()
})

test('ekran serwerów odróżnia milczący serwer od odłączonego dysku', async () => {
  const at = new Date().toISOString()
  const server = { status: 'active', lastSeenAt: at, lastSyncAt: '2026-12-26T10:00:00Z', comparedAt: '2026-12-26T10:00:00Z' }
  serve({ user: admin, status: 'active', instance: { ...server, partialAt: at, isSilent: false } })
  open()
  expect(await screen.findByText(pl.servers.partial)).toBeTruthy()
  expect(screen.queryByText(pl.servers.silent)).toBeNull()
  expect(screen.getByText(/potwierdzona: 26 gru 2026.*porównanie nie znalazło różnic/)).toBeTruthy()
  cleanup()
  serve({ user: admin, status: 'active', instance: { ...server, comparedAt: null, partialAt: at, isSilent: true } })
  open()
  expect(await screen.findByText(pl.servers.silent)).toBeTruthy()
  expect(screen.queryByText(pl.servers.partial)).toBeNull()
  expect(screen.getByText(/potwierdzona: 26 gru 2026.*po pełnej synchronizacji/)).toBeTruthy()
})

test('prośba o pełną listę pokazuje stan, liczby i powód, dla którego nic nie zniknęło', async () => {
  const none = { state: 'none', requestedAt: null, finishedAt: null, received: 0, removed: 0, removalSkipped: false, blocked: null, nextAt: null }
  const at = '2026-12-26T10:00:00Z'
  const show = (change: object) => serve({ user: { ...admin, isMainAdmin: false, canModerate: false }, status: 'active', libraries: { ...libraries, fullSync: { ...none, ...change } } })
  const button = () => screen.getByRole('button', { name: pl.fullSync.button }) as HTMLButtonElement
  const mock = show({})
  open()
  expect(await screen.findByText(pl.fullSync.what)).toBeTruthy()
  fireEvent.click(button())
  await waitFor(() => expect(mock.mock.calls.some(([path, init]) => path === '/api/admin/instances/id-1/full-sync' && init?.method === 'POST')).toBe(true))
  for (const [change, text] of [
    [{ state: 'waiting', requestedAt: at, blocked: 'waiting' }, /czeka na plugin/],
    [{ state: 'partial', requestedAt: at, blocked: 'waiting' }, /niczego nie usunął: serwer nie mógł odczytać/],
    [{ state: 'done', finishedAt: at, received: 9, removed: 2, blocked: 'recent', nextAt: at }, /Przysłane pozycje: 9\. Usunięte.*: 2\./],
    [{ state: 'done', finishedAt: at, received: 9, removalSkipped: true, blocked: 'recent', nextAt: at }, /błędny identyfikator/],
  ] as const) {
    cleanup()
    show(change)
    open()
    expect(await screen.findByText(text)).toBeTruthy()
    expect(button().disabled).toBe(true)
  }
  cleanup()
  show({ state: 'done', finishedAt: at, received: 9 })
  open()
  expect(await screen.findByText(new RegExp(pl.fullSync.nothingRemoved))).toBeTruthy()
  expect(button().disabled).toBe(false)
})

test('zgodne porównanie po nieudanym przebiegu kończy ostrzeżenie', async () => {
  serve({ user: admin, status: 'active', libraries: { ...libraries, lastSync: { ...libraries.lastSync, isComplete: false, partial: true, removalSkipped: true, confirmedLater: true } } })
  open()
  expect(await screen.findByText(/W ostatniej pełnej synchronizacji \(26 gru 2026/)).toBeTruthy()
  expect(screen.queryByText(/nie udała się/)).toBeNull()
  expect(screen.queryByText(pl.lastSync.partial)).toBeNull()
})

test('niepełny import jest opisany na ekranie Serwery', async () => {
  serve({ user: admin, status: 'active', libraries: { ...libraries, lastSync: { ...libraries.lastSync, removalSkipped: true, partial: true } } })
  open()
  expect(await screen.findByText(pl.lastSync.partial)).toBeTruthy()
  expect(screen.queryByText(pl.lastSync.removalSkipped)).toBeNull()
})

test('bez źródła przycisk jest nieczynny, a zwykły użytkownik go nie widzi', async () => {
  serve({ user: admin, refresh: { tmdbState: 'disabled' } })
  open('/movies/m-1')
  expect((await screen.findByText('TMDB:')).parentElement!.textContent).toBe('TMDB: wyłączone.')
  expect((screen.getByRole('button', { name: pl.refresh.button }) as HTMLButtonElement).disabled).toBe(true)
  expect(screen.getByText('Jellyfin:').parentElement!.textContent).toBe(`Jellyfin: ${pl.refresh.noServer}`)
  cleanup()
  // Dane z ostatniej doby: nie ma po co pytać drugi raz.
  serve({ user: admin, refresh: { tmdb: { hasId: true, waiting: false, checkedAt: new Date().toISOString(), failed: false, isNew: true } } })
  open('/movies/m-1')
  expect((await screen.findByText('TMDB:')).parentElement!.textContent).toMatch(/Teraz: dane z: dzisiaj, \d\d:\d\d\. Są nowe/)
  expect((screen.getByRole('button', { name: pl.refresh.button }) as HTMLButtonElement).disabled).toBe(true)
  cleanup()
  const mock = serve({ user: { ...admin, isMainAdmin: false, managesServers: false, canModerate: false } })
  open('/movies/m-1')
  expect(await screen.findByText(pl.movie.where)).toBeTruthy()
  expect(screen.queryByText(pl.refresh.title)).toBeNull()
  expect(mock.mock.calls.some(([path]) => path.startsWith('/api/admin/refresh'))).toBe(false)
})

test.each(skins.map((skin) => skin.id))('zaznaczone i wszystkie pasujące filmy odświeża się z listy: %s', async (skin) => {
  const mock = serve({ user: admin, skin })
  open('/movies?q=diuna')
  fireEvent.click(await screen.findByRole('button', { name: pl.refresh.open }))
  fireEvent.click(await screen.findByLabelText('Zaznacz do odświeżenia: Diuna'))
  expect(await screen.findByText(pl.refresh.waiting)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: 'Odśwież zaznaczony (1)' }))
  await waitFor(() => expect(screen.getByText(/Przyjęto tytuły: 1/)).toBeTruthy())
  expect((screen.getByLabelText('Zaznacz do odświeżenia: Diuna') as HTMLInputElement).checked).toBe(false)

  vi.stubGlobal('confirm', () => true)
  fireEvent.click(screen.getByRole('button', { name: 'Odśwież wszystkie pasujące (50)' }))
  expect(await screen.findByText(/5 tytułów ma dane z ostatniej doby/)).toBeTruthy()
  expect(mock.mock.calls.some(([path, init]) => init.method === 'POST' && path === '/api/admin/refresh/matching?lang=pl&page=1&q=diuna&type=movie')).toBe(true)
  fireEvent.click(screen.getByRole('button', { name: pl.refresh.close }))
  expect(screen.queryByLabelText('Zaznacz do odświeżenia: Diuna')).toBeNull()
})

test('filtr biblioteki ma nazwę i da się go zdjąć', async () => {
  serve({ user: admin })
  open('/movies?library=id-1.b-1')
  expect(await screen.findByRole('button', { name: `Usuń filtr: ${pl.filters.library}: Filmy` })).toBeTruthy()
})

const sentTo = (mock: ReturnType<typeof serve>, method: string, path: string) =>
  mock.mock.calls.filter(([target, init]) => (target === path || target.split('?')[0] === path) && init.method === method).map(([, init]) => (init.body ? JSON.parse(String(init.body)) : null))

test('konto łączy się kodem dopiero po potwierdzeniu nazwy serwera', async () => {
  const mock = serve({ user: admin, links: [{ ...linkedServer, link: null }] })
  open('/account')
  const code = await screen.findByLabelText(new RegExp(`^${pl.links.code}`))
  fireEvent.change(code, { target: { value: 'zly' } })
  fireEvent.click(screen.getByRole('button', { name: pl.links.check }))
  expect(await screen.findByText(pl.errors.invalid_link_code)).toBeTruthy()
  fireEvent.change(code, { target: { value: 'ABCDE-23456' } })
  fireEvent.click(screen.getByRole('button', { name: pl.links.check }))
  expect(await screen.findByText('Połączyć konto z serwerem Salon?')).toBeTruthy()
  expect(sentTo(mock, 'POST', '/api/account/links')).toEqual([])
  fireEvent.click(screen.getByRole('button', { name: pl.links.link }))
  expect(await screen.findByText(pl.links.done)).toBeTruthy()
  expect(sentTo(mock, 'POST', '/api/account/links')).toEqual([{ code: 'ABCDE-23456' }])
  // Ostatni serwer jest połączony, więc formularz znika, a potwierdzenie zostaje.
  expect(screen.getByText(pl.links.done)).toBeTruthy()
  expect(screen.queryByLabelText(new RegExp(`^${pl.links.code}`))).toBeNull()
})

test('rozłączenie i cudze konto to dwa różne przyciski, a drugi najpierw mówi, ile tytułów zniknie', async () => {
  const mock = serve({ user: admin, links: [linkedServer, { instanceId: 'id-9', name: null, link: null, past: [{ linkId: 'l-1', linkedAt: '2026-01-01T10:00:00Z' }] }] })
  const confirm = vi.fn((_text: string) => false)
  vi.stubGlobal('confirm', confirm)
  open('/account')
  fireEvent.click(await screen.findByRole('button', { name: pl.links.disown }))
  await waitFor(() => expect(confirm).toHaveBeenCalledWith(pl.links.disownConfirm_few.replace('{{count}}', '3')))
  expect(sentTo(mock, 'DELETE', '/api/account/links/l-1/history')).toEqual([])
  confirm.mockReturnValue(true)
  fireEvent.click(screen.getByRole('button', { name: pl.links.disown }))
  await waitFor(() => expect(sentTo(mock, 'DELETE', '/api/account/links/l-1/history')).toHaveLength(1))
  expect(sentTo(mock, 'DELETE', '/api/account/links/l-1')).toEqual([])
  fireEvent.click(screen.getByRole('button', { name: pl.links.end }))
  await waitFor(() => expect(sentTo(mock, 'DELETE', '/api/account/links/l-1')).toHaveLength(1))
  // Historia z serwera, którego już nie widać, jest bez jego nazwy.
  expect(screen.getByText(pl.links.lostServer)).toBeTruthy()
  fireEvent.change(await screen.findByLabelText(pl.mine.visibility), { target: { value: 'everyone' } })
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/history/visibility')).toEqual([{ visibility: 'everyone' }]))
  fireEvent.click(screen.getByRole('button', { name: pl.mine.clear }))
  expect(await screen.findByText(pl.mine.cleared)).toBeTruthy()
})

test('połączenie zrobione przez administratora serwera widać na każdym ekranie', async () => {
  const mock = serve({ user: admin, links: [linkedServer] })
  open('/watchlist')
  expect(await screen.findByText(pl.links.notice.replace('{{server}}', 'Salon'))).toBeTruthy()
  expect(screen.getByRole('button', { name: pl.links.disown })).toBeTruthy()
  expect(screen.getByRole('button', { name: pl.links.end })).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.links.noticeOk }))
  await waitFor(() => expect(sentTo(mock, 'POST', '/api/account/links/l-1/notice')).toHaveLength(1))
})

test.each(skins.map((skin) => skin.id))('strona filmu ma moje oglądanie, serce na serwerze i dwie podpisane oceny: %s', async (skin) => {
  const mock = serve({
    user: admin, skin,
    mine: {
      history: { ...seen, watched: true, playedAt: '2026-12-20T10:00:00Z' }, parts: [{ part: '', watched: true, playedAt: null, servers: ['id-1'], percent: null }], linkedServers: ['id-1'],
      hearts: [{ instanceId: 'id-1', favorite: false, request: 'failed', wanted: true }, { instanceId: 'id-2', favorite: true, request: 'waiting', wanted: false }],
      rating: 7, community: { value: 7.5, votes: 2 }, people: { count: 2, names: ['Ania'], ids: ['p-9'] },
    },
  })
  open('/movies/m-1')
  expect(await screen.findByText('Obejrzane na: Salon')).toBeTruthy()
  expect(within(screen.getByRole('region', { name: pl.rate.title })).getByText('Społeczność portalu').parentElement!.textContent).toBe('Społeczność portalu · 2 głosy')
  expect(screen.getByText('Obejrzały 2 osoby. Historię udostępniają: Ania.')).toBeTruthy()
  // Nieudana prośba: ponowienie znaczy to samo co poprzednio. Czekającą można odwołać.
  expect(screen.getByText(new RegExp(pl.mine.requests.failed_add))).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.mine.retry }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/favorites')).toEqual([{ mediaId: 'm-1', instanceId: 'id-1', favorite: true }]))
  expect(screen.getByText(new RegExp(pl.mine.requests.waiting_remove))).toBeTruthy()
  expect(screen.getByRole('button', { name: 'Ulubione na serwerze Strych: Diuna' }).getAttribute('aria-pressed')).toBe('true')

  const scale = screen.getByRole('slider', { name: pl.rate.title })
  expect(scale.getAttribute('aria-valuetext')).toBe('7 z 10, dobry')
  fireEvent.keyDown(scale, { key: '9' })
  fireEvent.keyDown(scale, { key: 'Enter' })
  fireEvent.click(await screen.findByRole('button', { name: `${pl.rate.remove}: Diuna` }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/ratings')).toEqual([{ mediaId: 'm-1', value: 9 }, { mediaId: 'm-1', value: null }]))
  fireEvent.click(screen.getByRole('button', { name: 'Nie oglądałem: Diuna' }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/history')).toEqual([{ mediaId: 'm-1', watched: false }]))
})

test('bez połączonego konta zamiast serca jest wskazówka, a bez głosów nie ma oceny społeczności', async () => {
  serve({ user: admin })
  open('/movies/m-1')
  expect((await screen.findByRole('link', { name: pl.mine.howToLink })).getAttribute('href')).toBe('/account')
  expect(screen.queryByRole('button', { name: /^Ulubione na serwerze/ })).toBeNull()
  expect(screen.queryByText(/^Społeczność portalu/)).toBeNull()
  expect(screen.queryByText(/^Obejrzał/)).toBeNull()
})

test('serial liczy odcinki, a oznaczyć można odcinek, sezon i całość', async () => {
  const mock = serve({
    user: admin,
    mine: { history: { ...seen, inProgress: true, episodes: 1, total: 3 }, parts: [{ part: '1x1', watched: true, playedAt: null, servers: ['id-1'], percent: null }, { part: '1x3', watched: false, playedAt: null, servers: [], percent: 40 }] },
  })
  const answer = mock.getMockImplementation()!
  const row = { numberEnd: null, airDate: null, runtimeMinutes: null, copies: [1], shared: [], state: 'here', size: 1 }
  const seasons = [{ number: 1, episodeCount: 4, owned: null, aired: null, episodes: [
    { ...row, number: 1, title: 'Pilot', parts: ['1x1'] }, { ...row, number: 2, numberEnd: 3, title: 'Para', parts: ['1x2', '1x3'], size: 2 },
    { ...row, number: 4, title: 'Przyszły', parts: ['1x4'], state: 'upcoming', copies: [] },
  ] }]
  mock.mockImplementation(async (path, init) => (path.startsWith('/api/movies/s-1?') ? Response.json({ ...movie, mediaId: 's-1', type: 'series', seasons, whole: null, comparison: null }) : answer(path, init)))
  vi.stubGlobal('confirm', () => true)
  open('/movies/s-1')
  expect(await screen.findByText(/Obejrzane odcinki: 1 z 3/)).toBeTruthy()
  expect(screen.getByText(pl.mine.fromFiles)).toBeTruthy()
  expect(screen.getByText(/obejrzane: 1 z 2/)).toBeTruthy()
  const episode = (name: string) => screen.getByRole<HTMLInputElement>('checkbox', { name: `Obejrzane: ${name}` })
  expect([episode('Pilot').checked, episode('Para').checked]).toEqual([true, false])
  expect(screen.getByText('W trakcie: 40%')).toBeTruthy()
  // Odcinka, którego jeszcze nie było, nie da się oznaczyć.
  expect(screen.queryByRole('checkbox', { name: 'Obejrzane: Przyszły' })).toBeNull()
  fireEvent.click(episode('Para'))
  fireEvent.click(episode('Pilot'))
  fireEvent.click(screen.getByRole('button', { name: pl.mine.markSeason }))
  fireEvent.click(screen.getByRole('button', { name: 'Obejrzane: Diuna' }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/history')).toEqual([
    { mediaId: 's-1', watched: true, parts: ['1x2', '1x3'] }, { mediaId: 's-1', watched: false, parts: ['1x1'] },
    { mediaId: 's-1', watched: true, parts: ['1x1', '1x2', '1x3'] }, { mediaId: 's-1', watched: true },
  ]))
})

test('narzędzia administratora są w jednym menu, które zamyka Escape', async () => {
  serve({ user: admin })
  open('/watchlist')
  const button = await screen.findByRole('button', { name: pl.nav.admin })
  expect(screen.queryByRole('link', { name: pl.nav.users })).toBeNull()
  fireEvent.click(button)
  expect(button.getAttribute('aria-expanded')).toBe('true')
  for (const name of [pl.nav.moderation, pl.nav.history, pl.nav.servers, pl.nav.users, pl.nav.settings]) expect(screen.getByRole('link', { name })).toBeTruthy()
  fireEvent.keyDown(screen.getByRole('link', { name: pl.nav.users }), { key: 'Escape' })
  expect(screen.queryByRole('link', { name: pl.nav.users })).toBeNull()
  expect(document.activeElement).toBe(button)
  // Wybranie ekranu też zamyka menu.
  fireEvent.click(button)
  fireEvent.click(screen.getByRole('link', { name: pl.nav.history }))
  await waitFor(() => expect(button.getAttribute('aria-expanded')).toBe('false'))
})

test('z urządzeń widać pięć ostatnich, a resztę po kliknięciu', async () => {
  const mock = serve({ user: admin })
  const answer = mock.getMockImplementation()!
  const sessions = Array.from({ length: 7 }, (_, index) => ({ sessionId: `${index}`, userAgent: `Urządzenie ${index}`, createdAt: '2026-12-26T10:00:00Z', lastSeenAt: '2026-12-26T10:00:00Z', current: index === 0 }))
  mock.mockImplementation(async (path, init) => (path === '/api/account/sessions' ? Response.json(sessions) : answer(path, init)))
  open('/account')
  expect(await screen.findByText('Urządzenie 4')).toBeTruthy()
  expect(screen.queryByText('Urządzenie 5')).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: 'Pokaż wszystkie (7)' }))
  expect(screen.getByText('Urządzenie 6')).toBeTruthy()
})

test('moja historia ma postęp, wyszukiwanie i usuwanie wpisu', async () => {
  const mock = serve({ user: { ...admin, canModerate: false, isMainAdmin: false }, entries: [
    { movie: { ...tile, type: 'series', mediaId: 's-1', title: 'Seans', best: null }, history: { ...seen, inProgress: true, episodes: 12, total: 20, listed: true, percent: 35, lastAt: '2026-12-20T10:00:00Z' } },
    { movie: tile, history: { ...seen, watched: true } },
  ] })
  vi.stubGlobal('confirm', () => true)
  open('/')
  fireEvent.click(await screen.findByRole('button', { name: personal }))
  fireEvent.click(screen.getByRole('link', { name: pl.mine.history }))
  expect(await screen.findByText(/Obejrzane odcinki: 12 z 20/)).toBeTruthy()
  expect(screen.getByText(/35\s?%/)).toBeTruthy()
  expect(screen.getByText(pl.mine.noDate)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: 'Usuń z historii: Diuna' }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/history')).toEqual([{ mediaId: 'm-1', watched: false }]))
  const find = screen.getByLabelText(pl.mine.find)
  fireEvent.change(find, { target: { value: 'sean' } })
  fireEvent.submit(find.closest('form')!)
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/history?lang=pl&page=1&q=sean')).toBe(true))
  fireEvent.click(screen.getByRole('checkbox', { name: pl.mine.onlyStarted }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/history?lang=pl&page=1&q=sean&started=true')).toBe(true))
})

test.each(skins.map((skin) => skin.id))('kafelek mówi, że tytuł jest obejrzany, i podpisuje obie oceny: %s', async (skin) => {
  const mock = serve({ user: admin, skin, movies: { total: 1, page: 1, pageSize: 48, movies: [{ ...tile, seen: 'watched', community: { value: 9, votes: 1 } }] } })
  open('/movies?history=watched&favorites=true')
  expect(await screen.findByText(pl.mine.watched)).toBeTruthy()
  expect(screen.getByText(pl.rating.community_short)).toBeTruthy()
  expect(screen.getByAltText(pl.rating.tmdb)).toBeTruthy()
  expect(chips()).toEqual(expect.arrayContaining(['Moja historia: obejrzane ✕', 'Moje ulubione ✕']))
  fireEvent.change(screen.getByLabelText(pl.filters.history), { target: { value: 'unwatched' } })
  await listed(mock, 'page=1&history=unwatched&favorites=true&type=movie&announcements=hide')
})

const person = {
  personId: 5, name: 'Denis Reżyser', department: 'Directing', birthday: '1967-10-03', deathday: null, birthplace: 'Kanada', biography: { text: 'Krótki opis.', language: 'en' }, photoUrl: null,
  waiting: false, ready: true, biographyReady: true, sameName: 2, people: [],
  titles: [{ movie: tile, roles: [{ role: 'actor', character: 'Przechodzień' }, { role: 'director', character: null }] }, { movie: { ...tile, mediaId: 'm-2', title: 'Drugi', serverCount: 0, best: null }, roles: [{ role: 'director', character: null }] }],
}

test('na stronie filmu nazwiska, kolekcja i zwiastun są linkami, a ekipa jest poza obsadą', async () => {
  serve({ user: admin })
  open('/movies/m-1')
  expect((await screen.findByRole('link', { name: 'Denis' })).getAttribute('href')).toBe('/people/5')
  const cast = within(screen.getByRole('region', { name: pl.movie.actors }))
  expect(cast.getByRole('link', { name: 'Zendaya' }).getAttribute('href')).toBe('/people?name=Zendaya')
  expect(cast.queryByText(/Puder/)).toBeNull()
  // Mniej ważna ekipa jest dopiero na pełnej liście.
  expect(screen.queryByRole('link', { name: 'Ola Puder' })).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: 'Pokaż całą ekipę (1)' }))
  expect(screen.getByRole('link', { name: 'Ola Puder' }).parentElement!.textContent).toBe('Ola Pudercharakteryzacja')
  expect(screen.getByRole('link', { name: 'Diuny' }).getAttribute('href')).toBe('/collections/7')
  const trailer = screen.getByRole('link', { name: /^Zwiastun/ })
  expect([trailer.getAttribute('href'), trailer.getAttribute('target'), trailer.getAttribute('rel')]).toEqual(['https://www.youtube.com/watch?v=abcdefg', '_blank', 'noopener noreferrer'])
  expect(screen.getByText('YouTube, polski')).toBeTruthy()
  // Żadnego odtwarzacza ani obrazka z cudzej strony.
  expect(document.querySelector('iframe, video, script[src]')).toBeNull()
  expect([...document.querySelectorAll('img:not([data-source])')].every((image) => image.getAttribute('src')!.startsWith('/api/'))).toBe(true)
})

test('długa obsada pokazuje najpierw główne role', async () => {
  const people = Array.from({ length: 30 }, (_, index) => ({ personId: index + 1, name: `Aktor ${index + 1}`, role: 'actor', character: null }))
  serve({ user: admin, more: { 'GET /api/movies/m-1': () => Response.json({ ...movie, people, collection: null, trailer: null }) } })
  open('/movies/m-1')
  expect(await screen.findByRole('link', { name: 'Aktor 12' })).toBeTruthy()
  expect(screen.queryByRole('link', { name: 'Aktor 13' })).toBeNull()
  expect(screen.queryByRole('link', { name: /^Zwiastun/ })).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: 'Pokaż całą obsadę (30)' }))
  expect(screen.getByRole('link', { name: 'Aktor 30' })).toBeTruthy()
})

test.each(skins.map((skin) => skin.id))('strona osoby dzieli tytuły na reżyserię i aktorstwo: %s', async (skin) => {
  serve({ user: admin, skin, more: { 'GET /api/people/5': () => Response.json(person) } })
  open('/people/5')
  expect(await screen.findByRole('heading', { name: 'Denis Reżyser' })).toBeTruthy()
  expect(screen.getByText('Krótki opis.')).toBeTruthy()
  expect(screen.getByText(/ur\. 3 paź 1967/)).toBeTruthy()
  expect(within(screen.getByRole('region', { name: 'Reżyseria' })).getAllByRole('listitem')).toHaveLength(2)
  const acting = within(screen.getByRole('region', { name: 'Aktorstwo' }))
  expect(acting.getAllByRole('listitem')).toHaveLength(1)
  expect(acting.getByText('jako Przechodzień')).toBeTruthy()
  expect(screen.getByRole('link', { name: 'Zobacz je' }).getAttribute('href')).toBe('/people?name=Denis+Re%C5%BCyser')
})

test('strona osoby uzupełnia się sama, a strona według nazwiska ostrzega', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
  try {
    let asked = 0
    const mock = serve({
      user: admin,
      more: {
        'GET /api/people/5': () => Response.json(asked++ === 0 ? { ...person, biography: null, waiting: true, ready: false, biographyReady: false } : person),
        'GET /api/people': () => Response.json({ personId: null, name: 'Jan', waiting: false, ready: true, biographyReady: true, sameName: 0, people: [{ personId: 5, name: 'Jan', department: 'Acting' }], titles: [] }),
      },
    })
    open('/people/5')
    expect(await screen.findByText(pl.people.waiting)).toBeTruthy()
    await vi.advanceTimersByTimeAsync(2100)
    expect(await screen.findByText('Krótki opis.')).toBeTruthy()
    expect(screen.queryByText(pl.people.waiting)).toBeNull()
    await vi.advanceTimersByTimeAsync(10_000)
    expect(asked).toBe(2)
    cleanup()
    open('/people?name=Jan')
    expect(await screen.findByText(pl.people.byName)).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Jan' }).getAttribute('href')).toBe('/people/5')
    expect(mock.mock.calls.some(([path]) => path === '/api/people?lang=pl&name=Jan')).toBe(true)
  } finally {
    vi.useRealTimers()
  }
})

test.each([
  ['wygasła i wraca', { waiting: true, biographyReady: false }, pl.people.waitingBiography],
  ['wygasła, a TMDB nie odpowiada', { waiting: false, biographyReady: false }, pl.people.laterBiography],
  ['TMDB jej nie ma', { waiting: false, biographyReady: true }, pl.people.noBiography],
])('strona osoby mówi, dlaczego nie ma biografii: %s', async (_, state, text) => {
  serve({ user: admin, more: { 'GET /api/people/5': () => Response.json({ ...person, biography: null, ...state }) } })
  open('/people/5')
  expect(await screen.findByText(text)).toBeTruthy()
  const all = [pl.people.waiting, pl.people.waitingBiography, pl.people.later, pl.people.laterBiography, pl.people.noBiography]
  expect(all.filter((other) => screen.queryByText(other))).toEqual([text])
  // Reszta strony nie czeka.
  expect(screen.getByText(/ur\. 3 paź 1967/)).toBeTruthy()
  expect(screen.getByRole('region', { name: 'Reżyseria' })).toBeTruthy()
})

test.each(skins.map((skin) => skin.id))('strona kolekcji mówi, co mam, czego nie i co jest dopiero zapowiedziane: %s', async (skin) => {
  const part = { released: '2021-01-01', year: 2021, watched: false, movie: null }
  serve({ user: admin, skin, more: { 'GET /api/collections/7': () => Response.json({ collectionId: 7, name: 'Diuny', owned: 1, total: 3, watched: 1, ready: true, waiting: false, parts: [
    { ...part, title: 'Diuna', state: 'here', watched: true, movie: tile }, { ...part, title: 'Cudza', state: 'catalog', movie: { ...tile, mediaId: 'm-2', title: 'Cudza', serverCount: 0, best: null } },
    { ...part, title: 'Brakująca', state: 'missing' }, { ...part, title: 'Przyszła', state: 'announced', released: '2040-05-06' },
  ] }) } })
  open('/collections/7')
  expect(await screen.findByRole('heading', { name: 'Diuny' })).toBeTruthy()
  expect(screen.getByText(/Masz: 1 z 3/)).toBeTruthy()
  const rows = within(screen.getAllByRole('list').at(-1)!).getAllByRole('listitem')
  expect(rows.map((row) => [pl.collections.states.here, pl.collections.states.catalog, pl.collections.states.missing, pl.collections.states.announced].filter((text) => within(row).queryByText(text)))).toEqual([['Masz'], ['Nie na Twoich serwerach'], ['Nie masz'], ['Zapowiedź']])
  expect(within(rows[0]).getByText(pl.mine.watched)).toBeTruthy()
  expect(within(rows[2]).queryByRole('link')).toBeNull()
  expect(within(rows[3]).getByText('premiera 6 maj 2040')).toBeTruthy()
  expect(screen.getByText(/dopiero zapowiedziana/)).toBeTruthy()
})

test('lista kolekcji ma filtry w adresie', async () => {
  const mock = serve({ user: admin, more: { 'GET /api/collections': () => Response.json({ total: 2, page: 1, pageSize: 48, collections: [
    { collectionId: 7, name: 'Diuny', owned: 1, total: 3, watched: 1, announced: 2, ready: true, coverUrls: [] }, { collectionId: 8, name: 'Nowe', owned: 2, total: 2, watched: 0, announced: 0, ready: false, coverUrls: ['/api/covers/a'] },
  ] }) } })
  open('/')
  fireEvent.click(await screen.findByRole('link', { name: pl.collections.title }))
  expect(await screen.findByText('masz 1 z 3 · 1 obejrzany · 2 zapowiedzi')).toBeTruthy()
  // Bez listy części nie wiadomo, ile ich jest.
  expect(screen.getByText('masz 2 filmy')).toBeTruthy()
  fireEvent.change(screen.getByLabelText(pl.collections.show), { target: { value: 'incomplete' } })
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/collections?lang=pl&page=1&filter=incomplete')).toBe(true))
})

test.each(skins.map((skin) => skin.id))('powód trafienia i podpowiedź prowadzą do osoby: %s', async (skin) => {
  const found = [{ ...tile, reason: { kind: 'person', text: 'Zendaya', season: null, person: { personId: 9, name: 'Zendaya' }, collectionId: null } }, { ...tile, mediaId: 'm-2', reason: { kind: 'collection', text: 'Diuny', season: null, person: null, collectionId: 7 } }]
  serve({ user: admin, skin, movies: { total: 2, page: 1, pageSize: 48, movies: found }, more: { 'GET /api/people/9': () => Response.json({ ...person, personId: 9, name: 'Zendaya' }) } })
  open('/search?q=zen')
  expect((await screen.findByRole('link', { name: 'Zendaya' })).getAttribute('href')).toBe('/people/9')
  expect(screen.getByRole('link', { name: 'Diuny' }).getAttribute('href')).toBe('/collections/7')
  const box = screen.getByRole('combobox', { name: pl.search.label })
  fireEvent.focus(box)
  fireEvent.change(box, { target: { value: 'zenda' } })
  fireEvent.click(await screen.findByRole('option', { name: /Zendaya.*Osoba/ }))
  expect(await screen.findByRole('heading', { name: 'Zendaya' })).toBeTruthy()
})

const askedTitle = {
  askedId: 'a-1', status: 'found', waiting: false, type: 'movie', title: 'Matriks', year: 1999, posterUrl: '/api/requests/posters/a-1', link: 'https://www.themoviedb.org/movie/603', mediaId: null,
  seasons: [] as object[], servers: [{ instanceId: 'id-1', name: 'Salon', here: false, complete: [] as number[] }],
}
const card = (title: object = {}, more: object = {}) => ({ title: { ...askedTitle, ...title }, season: null, open: [], left: 10, ...more })
const request = { requestId: 'r-1', type: 'movie', seasons: [] as number[], state: 'new', reason: null as string | null, createdAt: new Date().toISOString(), changedAt: new Date().toISOString(), server: 'Salon', people: 2 }
const viewer: User = { ...admin, isMainAdmin: false, managesServers: false, canModerate: false }
const noContent = () => new Response(null, { status: 204 })

test.each(skins.map((skin) => skin.id))('prośba: zły link, czekanie na TMDB, karta tytułu i wysłanie: %s', async (skin) => {
  let ready = false
  const mock = serve({
    skin, user: viewer,
    more: {
      'POST /api/requests/check': () => (ready ? Response.json(card({}, { open: [{ requestId: 'r-9', instanceId: 'id-2', seasons: [], state: 'new', people: 3, mine: false }] })) : Response.json({ error: { code: 'invalid_title_link' } }, { status: 422 })),
      'POST /api/requests': () => Response.json({ requestId: 'r-1' }),
      'GET /api/requests': () => Response.json({ limit: 10, open: 1, servers: 1, requests: [{ request: { ...request, state: 'rejected', reason: 'Brak <b>miejsca</b>' }, title: { ...askedTitle } }] }),
      'DELETE /api/requests/r-1': noContent,
    },
  })
  open('/requests/new')
  fireEvent.change(await screen.findByLabelText(new RegExp(`^${pl.requests.link}`)), { target: { value: 'https://zly.example/movie/603' } })
  fireEvent.click(screen.getByRole('button', { name: pl.requests.check }))
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.invalid_title_link)

  ready = true
  fireEvent.click(screen.getByRole('button', { name: pl.requests.check }))
  expect(await screen.findByRole('heading', { name: 'Matriks' })).toBeTruthy()
  expect(screen.getByText(/1999/)).toBeTruthy()
  const link = screen.getByRole('link', { name: /TMDB/ })
  expect([link.getAttribute('href'), link.getAttribute('rel')]).toEqual([askedTitle.link, 'noopener noreferrer'])
  expect(document.querySelector('img[src="/api/requests/posters/a-1"]')).toBeTruthy()
  // Prośba na innym serwerze nie miesza się z tą.
  expect(screen.queryByRole('button', { name: pl.requests.join })).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: pl.requests.send }))

  expect(await screen.findByText(/^Prośba wysłana: Matriks/)).toBeTruthy()
  expect(sentTo(mock, 'POST', '/api/requests')).toEqual([{ askedId: 'a-1', instanceId: 'id-1', type: 'movie', seasons: [] }])
  // Powód to zwykły tekst.
  expect(await screen.findByText('Powód: Brak <b>miejsca</b>')).toBeTruthy()
  expect(screen.getByText(pl.requests.states.rejected)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: 'Usuń z listy: Matriks' }))
  await waitFor(() => expect(sentTo(mock, 'DELETE', '/api/requests/r-1')).toHaveLength(1))
})

test('prośba o sezony: posiadanych nie da się wybrać, a „Też chcę” dołącza', async () => {
  const mock = serve({
    user: viewer,
    more: {
      'POST /api/requests/check': () =>
        Response.json(card({
          type: 'series', title: 'Pakt', mediaId: 's-1', seasons: [{ number: 1, episodes: 2, aired: 2 }, { number: 2, episodes: 3, aired: 1 }, { number: 3, episodes: 4, aired: 0 }],
          servers: [{ instanceId: 'id-1', name: 'Salon', here: true, complete: [1] }, { instanceId: 'id-2', name: 'Strych', here: false, complete: [] }],
        }, { open: [{ requestId: 'r-9', instanceId: 'id-1', seasons: [3], state: 'new', people: 3, mine: false }] })),
      'GET /api/requests/titles/a-1': () => Response.json(card()),
      'POST /api/requests/r-9/people': noContent,
      'POST /api/requests': () => Response.json({ requestId: 'r-1' }),
      'GET /api/requests': () => Response.json({ limit: 10, open: 0, servers: 1, requests: [] }),
    },
  })
  open('/requests/new?media=s-1&season=2')
  const second = (await screen.findByLabelText('Sezon 2: 1 odcinek')) as HTMLInputElement
  expect(sentTo(mock, 'POST', '/api/requests/check')).toEqual([{ mediaId: 's-1' }])
  expect(second.checked).toBe(true)
  expect((screen.getByLabelText('Sezon 1: masz') as HTMLInputElement).disabled).toBe(true)
  // Część serialu już jest, więc bez sezonu nie ma o co prosić.
  const send = screen.getByRole('button', { name: pl.requests.send }) as HTMLButtonElement
  fireEvent.click(second)
  expect(send.disabled).toBe(true)
  fireEvent.click(second)
  fireEvent.click(screen.getByLabelText('Sezon 3: jeszcze nie wyszedł'))
  expect(screen.getByText('Proszą o to już 3 osoby')).toBeTruthy()
  fireEvent.change(screen.getByLabelText(pl.requests.server), { target: { value: 'id-2' } })
  expect(screen.queryByText('Proszą o to już 3 osoby')).toBeNull()
  fireEvent.click(send)
  await waitFor(() => expect(sentTo(mock, 'POST', '/api/requests')).toEqual([{ askedId: 'a-1', instanceId: 'id-2', type: 'series', seasons: [2, 3] }]))

  cleanup()
  open('/requests/new?media=s-1')
  fireEvent.click(await screen.findByRole('button', { name: pl.requests.join }))
  await waitFor(() => expect(sentTo(mock, 'POST', '/api/requests/r-9/people')).toHaveLength(1))
})

test('prośba: tytuł, który już jest, tytuł bez sprawdzenia, brak serwera i limit', async () => {
  const show = async (title: object, more: object = {}) => {
    cleanup()
    serve({ user: viewer, more: { 'POST /api/requests/check': () => Response.json(card(title, more)) } })
    open('/requests/new?movie=603')
    return screen.findByRole('button', { name: pl.requests.other })
  }
  await show({ mediaId: 'm-1', servers: [{ instanceId: 'id-1', name: 'Salon', here: true, complete: [] }] })
  expect(screen.getByRole('link', { name: pl.requests.openTitle }).getAttribute('href')).toBe('/movies/m-1')
  expect(screen.queryByRole('button', { name: pl.requests.send })).toBeNull()

  await show({ status: 'unverified', title: null, type: null, year: null, posterUrl: null, link: 'https://www.imdb.com/title/tt0133093' })
  expect(screen.getByText(pl.requests.unverified)).toBeTruthy()
  expect(screen.getByRole('heading', { name: 'Tytuł nr tt0133093' })).toBeTruthy()
  fireEvent.change(screen.getByLabelText(pl.requests.type), { target: { value: 'series' } })
  expect(screen.getByLabelText(pl.requests.numbers)).toBeTruthy()

  await show({ status: 'waiting', title: null, waiting: true })
  expect(screen.getByText(pl.requests.waiting)).toBeTruthy()
  expect(screen.queryByRole('button', { name: pl.requests.send })).toBeNull()

  await show({ servers: [] })
  expect(screen.getByText(pl.requests.noServers)).toBeTruthy()

  await show({}, { left: 0 })
  expect((screen.getByRole('button', { name: pl.requests.send }) as HTMLButtonElement).disabled).toBe(true)
  expect(screen.getByText(pl.errors.too_many_requests_open)).toBeTruthy()
})

test('prośba jest przy brakach: w kolekcji, w sezonie, przy filmie bez pliku i przy pustym wyniku', async () => {
  const parts = [
    { title: 'Diuna', year: 2021, released: null, state: 'here', watched: false, tmdbId: 1, movie: tile },
    { title: 'Druga', year: 2024, released: null, state: 'missing', watched: false, tmdbId: 2, movie: null },
    { title: 'Trzecia', year: 2030, released: '2030-01-01', state: 'announced', watched: false, tmdbId: 3, movie: null },
    { title: 'Z katalogu', year: 2001, released: null, state: 'catalog', watched: false, tmdbId: 4, movie: { ...tile, mediaId: 'm-4', title: 'Z katalogu', ask: 'others' } },
  ]
  const asks = () => screen.queryAllByRole('link', { name: /^(Poproś|Wyślij prośbę|Też chcę)/ }).map((link) => link.getAttribute('href'))
  for (const skin of skins) {
    cleanup()
    serve({ skin: skin.id, user: viewer, more: { 'GET /api/collections/7': () => Response.json({ name: 'Diuny', owned: 1, total: 3, watched: 0, ready: true, waiting: false, parts }) } })
    open('/collections/7')
    expect(await screen.findByRole('link', { name: 'Wyślij prośbę: Druga' })).toBeTruthy()
    expect(screen.getByRole('link', { name: 'Też chcę: Z katalogu' }).textContent).toBe('Też chcę')
    expect(asks()).toEqual(['/requests/new?movie=2', '/requests/new?movie=3', '/requests/new?media=m-4'])
  }

  cleanup()
  const episode = { number: 1, numberEnd: null, airDate: null, title: null, runtimeMinutes: null, copies: [], shared: [], state: 'missing', parts: [], size: 1 }
  serve({ user: viewer, more: { 'GET /api/movies/m-1': () => Response.json({ ...movie, type: 'series', comparison: 'same', whole: null, seasons: [{ number: 2, episodeCount: 1, owned: 0, aired: 1, episodes: [episode] }] }) } })
  open('/movies/m-1')
  expect(await screen.findByRole('link', { name: 'Poproś o brakujące odcinki, sezon 2' })).toBeTruthy()
  expect(asks()).toEqual(['/requests/new?media=m-1&season=2'])

  cleanup()
  serve({ user: viewer, mine: { ask: 'can' }, more: { 'GET /api/movies/m-1': () => Response.json({ ...movie, servers: [] }) } })
  open('/movies/m-1')
  expect((await screen.findByRole('link', { name: 'Wyślij prośbę: Diuna' })).getAttribute('href')).toBe('/requests/new?media=m-1')

  cleanup()
  serve({ user: viewer, movies: { total: 0, page: 1, pageSize: 24, movies: [] }, rescue: { remove: [], similar: [] } })
  open('/search?q=nieznany')
  expect((await screen.findByRole('link', { name: pl.requests.new })).getAttribute('href')).toBe('/requests/new')
})

test('administrator widzi liczbę nowych próśb, nazwiska i odrzuca z powodem', async () => {
  let newRequests = 2
  const mock = serve({
    user: admin, status: 'active',
    more: {
      'GET /api/notices/summary': () => Response.json({ unread: 0, newRequests, language: 'pl' }),
      'GET /api/admin/requests': () => Response.json({ page: 1, pageSize: 24, counts: { new: newRequests, accepted: 0, rejected: 0, done: 5 }, requests: newRequests ? [{ request, title: askedTitle, people: ['Ola', 'Jan'], personIds: ['p-1', 'p-2'] }] : [] }),
      'GET /api/admin/requests/settings': () => Response.json({ maxOpen: 10 }),
      'PUT /api/admin/requests/settings': noContent,
      'PUT /api/admin/requests/r-1': () => {
        newRequests = 0
        return noContent()
      },
    },
  })
  open('/requests/manage')
  expect(await screen.findByText('Proszą: Ola, Jan')).toBeTruthy()
  expect(await screen.findByRole('button', { name: new RegExp(`^${pl.nav.admin} ?2$`) })).toBeTruthy()
  expect([...(screen.getByLabelText(pl.requests.show) as HTMLSelectElement).options].map((option) => option.text)).toContain('Zrealizowane (5)')
  fireEvent.click(screen.getByRole('button', { name: 'Odrzuć prośbę: Matriks' }))
  fireEvent.change(screen.getByLabelText(new RegExp(`^${pl.requests.reasonLabel}`)), { target: { value: 'Brak miejsca' } })
  fireEvent.click(screen.getByRole('button', { name: pl.requests.reject }))
  expect(await screen.findByText(pl.requests.none.new)).toBeTruthy()
  expect(sentTo(mock, 'PUT', '/api/admin/requests/r-1')).toEqual([{ state: 'rejected', reason: 'Brak miejsca' }])
  expect(await screen.findByRole('button', { name: pl.nav.admin })).toBeTruthy()
  fireEvent.change(await screen.findByLabelText(new RegExp(`^${pl.requests.limitLabel}`)), { target: { value: '3' } })
  fireEvent.click(screen.getByRole('button', { name: pl.requests.limitSave }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/requests/settings')).toEqual([{ maxOpen: 3 }]))

  // Zwykła osoba nie ma tego ekranu.
  cleanup()
  serve({ user: viewer })
  open('/requests/manage')
  expect(await screen.findByText(pl.failure.notFound)).toBeTruthy()
})

test('dzwonek pokazuje liczbę, a otwarcie listy oznacza tylko to, co widać', async () => {
  let [unread, language] = [2, 'en']
  const item = { requestId: null, mediaId: 'm-1', title: 'Diuna', year: 2021, seasons: [], reason: null }
  const notice = { batch: 'b-1', kind: 'watchlist', createdAt: new Date().toISOString(), unread: true, happenedAt: null, amount: null, servers: ['Salon'], count: 30, items: Array(12).fill(item) }
  const mock = serve({
    user: viewer,
    more: {
      'GET /api/notices/summary': () => Response.json({ unread, newRequests: 0, language }),
      'GET /api/notices': () =>
        Response.json([
          notice,
          { ...notice, batch: 'b-2', kind: 'request_rejected', count: 1, items: [{ ...item, mediaId: null, title: 'Matriks', seasons: [2], reason: 'Brak <i>miejsca</i>' }] },
          { ...notice, batch: 'b-3', kind: 'moderation', unread: false, amount: 4, items: [], servers: [] },
          { ...notice, batch: 'b-4', kind: 'z_nowszego_api' },
        ]),
      'PUT /api/account/language': (body) => {
        language = body.language
        return noContent()
      },
      'POST /api/notices/read': () => {
        unread = 0
        return noContent()
      },
    },
  })
  open('/account')
  fireEvent.click(await screen.findByRole('link', { name: 'Powiadomienia, 2 nowe' }))
  expect(await screen.findByText('i jeszcze 18')).toBeTruthy()
  expect(screen.getByText(/Matriks.*sezon 2.*Powód: Brak <i>miejsca<\/i>/)).toBeTruthy()
  expect(screen.getByText('Tytuły czekające w moderacji: 4')).toBeTruthy()
  expect(await screen.findByRole('link', { name: pl.notices.title })).toBeTruthy()
  expect(sentTo(mock, 'POST', '/api/notices/read')).toEqual([{ batches: ['b-1', 'b-2', 'b-4'] }])
  // „Nowe” zostaje do wyjścia z ekranu.
  expect(screen.getAllByText(pl.notices.new)).toHaveLength(2)
  // Maile idą za językiem strony.
  expect(sentTo(mock, 'PUT', '/api/account/language')).toEqual([{ language: 'pl' }])
})

test('wybór maili jest tylko wtedy, gdy portal wysyła pocztę', async () => {
  serve({ user: viewer })
  open('/account')
  expect(await screen.findByText(pl.mailChoice.noMail)).toBeTruthy()
  expect(screen.queryByLabelText(pl.mailChoice.topics.requests)).toBeNull()

  cleanup()
  const mock = serve({
    user: viewer,
    more: {
      'GET /api/account/mail': () => Response.json({ canMail: true, verified: false, available: ['requests', 'watchlist'], topics: ['requests'], daily: false, stopped: false }),
      'PUT /api/account/mail': noContent,
    },
  })
  open('/account#notices')
  expect(((await screen.findByLabelText(pl.mailChoice.topics.requests)) as HTMLInputElement).checked).toBe(true)
  expect(screen.getByText(pl.mailChoice.unverified)).toBeTruthy()
  fireEvent.click(screen.getByLabelText(pl.mailChoice.topics.watchlist))
  fireEvent.change(screen.getByLabelText(pl.mailChoice.when), { target: { value: 'true' } })
  fireEvent.click(screen.getByRole('button', { name: pl.mailChoice.save }))
  expect(await screen.findByText(pl.mailChoice.saved)).toBeTruthy()
  expect(sentTo(mock, 'PUT', '/api/account/mail')[0]).toMatchObject({ topics: ['requests', 'watchlist'], daily: true, language: 'pl' })
})

test('link z maila wyłącza powiadomienia bez logowania, a przycisk je przywraca', async () => {
  const mock = serve({ user: null, more: { 'POST /api/unsubscribe/abc': noContent, 'POST /api/unsubscribe/abc/undo': noContent } })
  open('/unsubscribe#abc')
  expect(await screen.findByText(pl.unsubscribe.off)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.unsubscribe.undo }))
  expect(await screen.findByText(pl.unsubscribe.on)).toBeTruthy()
  expect(mock.mock.calls.filter(([path]) => path.startsWith('/api/unsubscribe'))).toHaveLength(2)

  cleanup()
  serve({ user: null, more: { 'POST /api/unsubscribe/urwany': () => new Response(null, { status: 404 }) } })
  open('/unsubscribe#urwany')
  expect(await screen.findByText(pl.unsubscribe.invalid)).toBeTruthy()
  expect(screen.queryByRole('button', { name: pl.unsubscribe.undo })).toBeNull()
})

const letter = {
  newsletterId: 'n-1', version: 3, kind: 'template', state: 'draft', scheduledAt: null, lastUntil: '2026-12-01T10:00:00Z', since: '2026-12-01T10:00:00Z', until: '2026-12-27T10:00:00Z', showMax: 20, whenEmpty: 'text', titles: ['m-2'],
  content: { pl: { subject: 'Nowości', intro: 'Cześć', outro: '', html: '' }, en: { subject: '', intro: '', outro: '', html: '' } }, check: { removed: [], missing: [], withList: true },
}
const news = (id: string, title: string, type = 'movie', servers = ['Salon']) => ({ mediaId: id, type, title, year: 2020, servers, episodes: type === 'series' ? 4 : 0, seasons: [], coverUrl: null, arrivedAt: '2026-12-20T10:00:00Z' })
const letterRow = { newsletterId: 'n-1', state: 'draft', subject: 'Nowości', changedAt: '2026-12-27T10:00:00Z', scheduledAt: null, startedAt: null, finishedAt: null, people: 0, sent: 0, failed: 0, skipped: 0, error: null }
const newsletter = (more: Record<string, (body: any) => Response> = {}, list: object = {}) => ({
  'GET /api/admin/newsletters': () => Response.json({ canMail: true, readers: 5, perMinute: 30, newsletters: [letterRow], ...list }),
  'GET /api/admin/newsletters/n-1': () => Response.json(letter),
  'GET /api/admin/newsletters/news': () => Response.json({ total: 3, titles: [news('m-1', 'Diuna'), news('m-2', 'Obcy', 'movie', ['Domek']), news('s-1', 'Seans', 'series')] }),
  'GET /api/admin/newsletters/n-1/summary': () => Response.json({ language: 'pl', subject: 'Nowości', text: 'Cześć tekstem', shown: 1, total: 1, skipped: false }),
  'PUT /api/admin/newsletters/n-1': (body: any) => Response.json({ version: body.version + 1, check: letter.check }),
  ...more,
})

test('szkic newslettera zapisuje się sam, a wybór ma filtry i kolejność', async () => {
  const mock = serve({ user: admin, more: newsletter() })
  open('/newsletters/n-1')
  fireEvent.change(await screen.findByLabelText(pl.newsletter.subject), { target: { value: 'Zimowe nowości' } })
  expect(screen.getByText(pl.newsletter.saves.saving)).toBeTruthy()
  // „Zaznacz wszystko” dotyczy tego, co widać po filtrze.
  fireEvent.click(await screen.findByRole('button', { name: /^Seriale/ }))
  fireEvent.click(screen.getByRole('button', { name: 'Zaznacz wszystko (1)' }))
  fireEvent.click(screen.getByRole('button', { name: 'Wybrane i kolejność (2)' }))
  fireEvent.click(screen.getByRole('button', { name: 'Seans: na początek' }))
  expect(screen.getByText('Seans: miejsce 1 z 2.')).toBeTruthy()
  await screen.findByText(pl.newsletter.saves.saved, {}, { timeout: 3000 })
  const saves = sentTo(mock, 'PUT', '/api/admin/newsletters/n-1') as any[]
  expect(saves).toHaveLength(1) // Jeden zapis po serii zmian.
  expect(saves[0]).toMatchObject({ version: 3, titles: ['s-1', 'm-2'], content: { pl: { subject: 'Zimowe nowości', intro: 'Cześć' } } })
  const frame = screen.getByTitle(pl.newsletter.preview.frame)
  expect(frame.getAttribute('sandbox')).toBe('')
  expect(frame.getAttribute('src')).toContain('v=4')
})

test('szkic zmieniony w innej karcie nie zostaje nadpisany', async () => {
  const mock = serve({ user: admin, more: newsletter({ 'PUT /api/admin/newsletters/n-1': () => Response.json({ error: { code: 'newsletter_changed' } }, { status: 409 }) }) })
  open('/newsletters/n-1')
  const subject = await screen.findByLabelText(pl.newsletter.subject)
  fireEvent.change(subject, { target: { value: 'Moja wersja' } })
  expect(await screen.findByRole('button', { name: pl.newsletter.loadAgain }, { timeout: 3000 })).toBeTruthy()
  fireEvent.change(subject, { target: { value: 'Moja druga wersja' } })
  await screen.findByRole('button', { name: pl.newsletter.send.start })
  fireEvent.click(screen.getByRole('button', { name: pl.newsletter.send.start }))
  await waitFor(() => expect((screen.getByRole('button', { name: pl.newsletter.send.start }) as HTMLButtonElement).disabled).toBe(false))
  expect(sentTo(mock, 'PUT', '/api/admin/newsletters/n-1')).toHaveLength(1)
  expect(screen.queryByText(pl.newsletter.send.confirm)).toBeNull()
})

test('newsletter wychodzi dopiero po pokazaniu liczby odbiorców i potwierdzeniu', async () => {
  let started = false
  const running = { ...letterRow, state: 'sending', startedAt: '2026-12-27T10:00:00Z', people: 5, sent: 2, failed: 1, error: 'rejected 550' }
  const mock = serve({
    user: admin,
    more: newsletter({
      'GET /api/admin/newsletters': () => Response.json({ canMail: true, readers: 5, perMinute: 30, newsletters: [started ? running : letterRow] }),
      'GET /api/admin/newsletters/n-1': () => Response.json({ ...letter, state: started ? 'sending' : 'draft' }),
      'POST /api/admin/newsletters/n-1/send': () => {
        started = true
        return noContent()
      },
      'PUT /api/admin/newsletters/n-1/state': noContent,
    }),
  })
  open('/newsletters/n-1')
  fireEvent.click(await screen.findByRole('button', { name: pl.newsletter.send.start }))
  expect(await screen.findByText('Dostanie go 5 osób.')).toBeTruthy()
  expect(started).toBe(false)
  fireEvent.click(screen.getByRole('button', { name: pl.newsletter.send.now }))
  expect(await screen.findByText('Wysłane: 2 · Nieudane: 1')).toBeTruthy()
  expect(sentTo(mock, 'POST', '/api/admin/newsletters/n-1/send')).toEqual([{ at: null }])
  expect(screen.getByText(/serwer poczty odmówił/)).toBeTruthy()
  // Zakończenia nie da się cofnąć, więc pyta drugi raz.
  fireEvent.click(screen.getByRole('button', { name: pl.newsletter.stop }))
  expect(sentTo(mock, 'PUT', '/api/admin/newsletters/n-1/state')).toEqual([])
  fireEvent.click(screen.getByRole('button', { name: pl.newsletter.stopSure }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/newsletters/n-1/state')).toEqual([{ state: 'stopped' }]))
})

test('bez poczty newsletter da się pisać, a ekran mówi, co ustawić i co usunięto z HTML', async () => {
  serve({
    user: admin,
    more: newsletter({
      'GET /api/admin/newsletters/n-1': () =>
        Response.json({ ...letter, kind: 'html', check: { removed: [{ language: 'pl', kind: 'tag', name: 'script', count: 2 }, { language: 'pl', kind: 'hidden_link', name: 'bank.example → zly.example', count: 1 }], missing: ['html_pl'], withList: false } }),
    }, { canMail: false }),
  })
  open('/newsletters/n-1')
  expect((await screen.findByRole('link', { name: pl.newsletter.setMail })).getAttribute('href')).toBe('/mail')
  expect((screen.getByRole('button', { name: pl.newsletter.send.start }) as HTMLButtonElement).disabled).toBe(true)
  expect(screen.getByLabelText(pl.newsletter.html)).toBeTruthy()
  expect(screen.getByText('{{nowosci}}')).toBeTruthy()
  expect(screen.getByText('bank.example → zly.example')).toBeTruthy()
  expect(screen.getByText('Zanim wyślesz, uzupełnij: treść po polsku.')).toBeTruthy()
  expect(screen.getByText(pl.newsletter.send.noList)).toBeTruthy()
})

test('newsletter włącza każdy sam, osobno od powiadomień, i wypisuje się linkiem', async () => {
  let enabled = false
  const more = {
    'GET /api/account/newsletter': () => Response.json({ canMail: true, verified: true, enabled, agreedAt: enabled ? '2026-12-27T10:00:00Z' : null }),
    'PUT /api/account/newsletter': (body: any) => {
      enabled = body.enabled
      return noContent()
    },
  }
  const mock = serve({ user: viewer, more })
  open('/account')
  const box = (await screen.findByLabelText(pl.newsletter.choice.enable)) as HTMLInputElement
  expect(box.checked).toBe(false)
  fireEvent.click(box)
  expect(await screen.findByText(/^Włączony od 27 gru 2026/)).toBeTruthy()
  expect(sentTo(mock, 'PUT', '/api/account/newsletter')).toEqual([{ enabled: true }])
  expect(sentTo(mock, 'PUT', '/api/account/mail')).toEqual([])
  expect(screen.queryByRole('link', { name: pl.newsletter.title })).toBeNull()

  cleanup()
  serve({ user: null, more: { 'POST /api/unsubscribe/newsletter/abc': noContent } })
  open('/unsubscribe/newsletter#abc')
  expect(await screen.findByText(pl.newsletter.unsubscribe.off)).toBeTruthy()
  expect(screen.getByRole('link', { name: pl.newsletter.unsubscribe.settings }).getAttribute('href')).toBe('/account#newsletter')
})

const tidyFile = (role: string, more: object = {}) => ({
  role, differences: [], libraryId: 'l-1', number: null, numberEnd: null, width: 1920, height: 1080, videoRange: 'SDR', videoCodec: 'h264', edition: null, runtimeMinutes: 120, size: 4_000_000_000,
  audio: [{ language: 'pol', codec: 'aac', channels: 6 }], subtitles: [], ...more,
})
const tidyRow = (mediaId: string, title: string, more: object = {}) => ({
  instanceId: 'id-1', mediaId, type: 'series', title, year: 2020, coverUrl: null, count: 1, bytes: 0, gaps: null, skippedSeasons: null, duplicates: null, ...more,
})
const gapRow = tidyRow('s-1', 'Seans', {
  count: 9,
  gaps: {
    state: 'missing', basis: 'tvdb', unplaced: 1, owned: 6, total: null,
    seasons: [
      { season: 2, kind: 'gap', aired: 10, count: 4, missing: [[3, 3], [7, 9]], first: 1, last: 10 },
      { season: 3, kind: 'whole', aired: 5, count: 5, missing: [[1, 5]], first: 1, last: 5 },
    ],
  },
})
const tidy = (area: string, rows: object[], more: object = {}) => ({
  area, skipped: false, servers: [{ instanceId: 'id-1', name: 'Salon', importing: false, lowBelow: 720, libraries: [{ libraryId: 'l-1', name: 'Filmy' }] }],
  counts: {
    gaps: { missing: 1, gap: 1, whole: 1, latest: 0, different: 2, unknown: 3, complete: 4, items: 9, skipped: 1 }, duplicates: { plain: 1, versions: 1, items: 1, skipped: 0 },
    files: { doubt: 7, sure: 2 },
  },
  extraBytes: 4_000_000_000,
  total: rows.length, page: 1, pageSize: 20, rows, ...more,
})
const tidyApi = (answer: () => object, more: Record<string, (body: any) => Response> = {}) => ({ ...more, 'GET /api/admin/tidy': () => Response.json(answer()) })

test('braki pokazują sezony i zakresy, a pominięcie da się cofnąć', async () => {
  let skipped = false
  const hidden = { ...gapRow, skippedSeasons: [2] }
  const mock = serve({
    user: { ...viewer, managesServers: true },
    more: tidyApi(() => (skipped ? tidy('gaps', [hidden], { skipped: true }) : tidy('gaps', [gapRow])), { 'PUT /api/admin/tidy/skips': noContent }),
  })
  open('/library')
  expect(await screen.findByText(/brakuje 3, 7–9/)).toBeTruthy()
  expect(screen.getByText(/brakuje całego sezonu \(5 odcinków\)/)).toBeTruthy()
  expect(screen.getByText('Brakuje 9 odcinków')).toBeTruthy()
  expect(screen.getByText(/1 plik nie ma numeru odcinka/)).toBeTruthy()
  expect(screen.getByRole('option', { name: `${pl.tidy.kinds.gaps.unknown} (3)` })).toBeTruthy()
  // Portal tylko podpowiada, więc żaden przycisk nie kasuje.
  expect(screen.queryByRole('button', { name: /usuń|skasuj/i })).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: 'Pomiń: Seans, Sezon 2' }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/tidy/skips')).toEqual([{ instanceId: 'id-1', mediaId: 's-1', area: 'gaps', season: 2, skipped: true }]))
  // Karta znika razem z przyciskiem, więc fokus wraca na nagłówek listy.
  expect(await screen.findByText('Pominięto: Seans, Sezon 2')).toBeTruthy()
  expect(document.activeElement).toBe(screen.getByRole('heading', { level: 3, name: pl.tidy.areas.gaps }))
  skipped = true
  fireEvent.click(screen.getByLabelText('Pokaż pominięte (1)'))
  fireEvent.click(await screen.findByRole('button', { name: 'Przywróć: Seans, Sezon 2' }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/tidy/skips')).toHaveLength(2))
  expect((sentTo(mock, 'PUT', '/api/admin/tidy/skips') as any[])[1].skipped).toBe(false)
  expect(screen.queryByRole('button', { name: 'Przywróć: Seans' })).toBeNull()
})

test('duplikaty mówią, który plik jest najlepszy, a odcinki wczytują się po rozwinięciu', async () => {
  const group = (season: number | null, files: object[], reasons = ['resolution']) => ({ season, number: season === null ? null : 4, numberEnd: null, airDate: null, title: null, reasons, files })
  const film = tidyRow('m-1', '=Diuna', { type: 'movie', duplicates: { episodes: 1, files: 2, seasons: [null], groups: [group(null, [tidyFile('best'), tidyFile('extra', { width: 1280, height: 720, runtimeMinutes: null })])] } })
  const series = tidyRow('s-1', 'Seans', { duplicates: { episodes: 1, files: 2, seasons: [0], groups: null } })
  const mock = serve({
    user: admin,
    more: tidyApi(() => tidy('duplicates', [film, series]), {
      'GET /api/admin/tidy/duplicates/id-1/s-1': () => Response.json([group(0, [tidyFile('best'), tidyFile('version', { differences: ['audio'] })], []), group(1, [tidyFile('best'), tidyFile('extra')])]),
    }),
  })
  open('/library?area=duplicates')
  expect(await screen.findByText('Najlepszy plik ma: wyższą rozdzielczość.')).toBeTruthy()
  expect(screen.getByText(pl.tidy.noRuntime)).toBeTruthy()
  expect(screen.getByText(/1280×720 · SDR · H264 · 4 GB · Filmy/)).toBeTruthy()
  expect(screen.getByText(/1 nadmiarowy plik, 4 GB/)).toBeTruthy()
  expect(screen.getByRole('link', { name: pl.tidy.export }).getAttribute('href')).toContain('area=duplicates')
  const asked = () => mock.mock.calls.some(([path]) => String(path).includes('/duplicates/id-1/s-1'))
  expect(asked()).toBe(false)
  fireEvent.click(screen.getByRole('button', { name: `${pl.tidy.showEpisodes}: Seans` }))
  expect(await screen.findByText(`${pl.series.specials}, Odcinek 4`)).toBeTruthy()
  expect(screen.getByText(pl.tidy.differences.audio)).toBeTruthy()
  // Sezon 1 jest pominięty, więc jego odcinków tu nie ma.
  expect(screen.queryByText('Sezon 1, Odcinek 4')).toBeNull()
})

const everyFile = { match: 'all', items: [] }
const lacksPolish = { match: 'all', items: [{ field: 'anyAudio', op: 'lacks', values: ['pol'] }] }
const suspicious = { match: 'all', items: [{ field: 'doubt', op: 'is', values: ['sure', 'check'] }] }
const limits = { shortPercent: 75, longPercent: 150, lowPercent: 12, highPercent: 1000, shortMovie: 20 }
const overview = (more: object = {}) => ({
  total: 40, max: 50, maxConditions: 20, own: [], shared: [], defaults: limits,
  presets: [
    { key: 'doubt', hidden: false, count: 7, view: { filter: suspicious, area: 'doubt', sort: 'doubt', desc: true } },
    { key: 'noPolishAudio', hidden: false, count: 5, view: { filter: lacksPolish, area: 'polish', sort: 'title', desc: false } },
    { key: 'large', hidden: true, count: 1, view: { filter: { match: 'all', items: [{ field: 'size', op: 'atLeast', values: ['20'] }] }, area: 'other', sort: 'size', desc: true } },
  ],
  servers: [{ instanceId: 'id-1', name: 'Salon', importing: false, lowBelow: 720, limits, libraries: [{ libraryId: 'l-1', name: 'Filmy' }], hasFiles: true, fileData: true }], ...more,
})
const fileOf = (mark: string, more: object = {}) => ({
  mark, libraryId: 'l-1', season: null, number: null, numberEnd: null, airDate: null, name: null, quality: '1080p', range: 'SDR', videoCodec: 'h264', audio: ['eng'], audioUnnamed: false, isRead: true, subtitles: [], subtitlesUnnamed: false,
  channels: 6, size: 700_000_000, duration: 720, bitrate: 7_700_000, perMinute: 58, container: 'mkv', frameRate: 23.976, bitDepth: 8, added: null, copies: 1, skip: null, doubts: [], ...more,
})
const cutFilm = {
  instanceId: 'id-1', mediaId: 'm-1', type: 'movie', title: 'Film A', year: 1999, coverUrl: null, series: null,
  file: fileOf('a'.repeat(32), { doubts: [{ reason: 'short', sure: true, value: 12, other: 118, basis: 'tmdb', twin: null }] }),
}
const someSeries = {
  instanceId: 'id-1', mediaId: 's-1', type: 'series', title: 'Seans', year: 2020, coverUrl: null, file: null,
  series: { files: 2, size: null, duration: null, qualities: ['SD'], sure: 0, check: 0, skip: null, seasons: [{ season: 1, files: 2, size: null, skipped: false }] },
}
const fileList = (rows: object[]) => ({ total: rows.length, page: 1, pageSize: 50, skipped: false, files: 3, bytes: 700_000_000, rows })
const filesApi = (more: Record<string, (body: any) => Response> = {}, show: () => object = overview, rows: object[] = [cutFilm, someSeries]) => ({
  ...tidyApi(() => tidy('gaps', [])),
  'GET /api/admin/files/overview': () => Response.json(show()),
  'GET /api/admin/files/values': () => Response.json({ audio: [{ value: 'pol', name: null, count: 30 }, { value: 'eng', name: null, count: 12 }], subtitles: [{ value: 'pol', name: null, count: 9 }], genre: [{ value: 'drama', name: 'Drama', count: 4 }], type: [{ value: 'movie', name: null, count: 11 }] }),
  'GET /api/admin/files': () => Response.json(fileList(rows)),
  ...more,
})
const askedFilter = (mock: ReturnType<typeof serve>) => {
  const path = mock.mock.calls.map(([address]) => String(address)).filter((address) => address.startsWith('/api/admin/files?')).at(-1)!
  const params = new URLSearchParams(path.split('?')[1])
  return { filter: JSON.parse(params.get('filter')!), sort: params.get('sort'), desc: params.get('desc'), area: params.get('area') }
}

test('pliki zaczynają się od gotowych filtrów, a podejrzenie ma powód z liczbami', async () => {
  const mock = serve({ user: admin, more: filesApi({ 'PUT /api/admin/files/skips': noContent, 'GET /api/admin/files/season/id-1/s-1': () => Response.json([fileOf('b'.repeat(32), { season: 1, number: 4, size: null, isRead: false, audio: [] })]) }) })
  open('/library')
  fireEvent.click(await screen.findByRole('button', { name: /Pliki/ }))
  expect(await screen.findByText('Plik trwa 12 min, a film według TMDB 118 min.')).toBeTruthy()
  // Na telefonie zamiast przycisków jest jedna lista.
  expect(screen.getByRole('option', { name: 'Podejrzane pliki (7)' })).toBeTruthy()
  expect(screen.getByRole('button', { name: 'Podejrzane pliki 7' }).getAttribute('aria-pressed')).toBe('true')
  expect(askedFilter(mock)).toEqual({ filter: suspicious, sort: 'doubt', desc: 'true', area: 'doubt' })
  expect(screen.queryByRole('button', { name: /^Największe pliki/ })).toBeNull()
  expect(screen.queryByRole('group', { name: pl.files.editor })).toBeNull()
  expect(screen.queryByRole('button', { name: /skasuj|usuń/i })).toBeNull()

  fireEvent.click(screen.getByRole('button', { name: 'Pomiń: Film A' }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/files/skips')).toEqual([{ instanceId: 'id-1', mediaId: 'm-1', file: 'a'.repeat(32), area: 'doubt', skipped: true }]))
  expect(await screen.findByText('Pominięto: Film A')).toBeTruthy()
  expect(document.activeElement).toBe(screen.getByRole('heading', { level: 3, name: pl.tidy.areas.files }))

  // Odcinki wczytują się dopiero po rozwinięciu sezonu, a brak danych to „nie wiadomo”.
  fireEvent.click(screen.getByRole('button', { name: 'Seans: 2 odcinki' }))
  fireEvent.click(await screen.findByRole('button', { name: 'Seans, Sezon 1: 2 odcinki' }))
  const episode = (await screen.findByText('Odcinek 4')).closest('tr')!
  expect(within(episode).getAllByText(pl.files.unknown).length).toBeGreaterThan(1)
  expect(within(episode).getByRole('button', { name: 'Pomiń: Seans, Sezon 1, Odcinek 4' })).toBeTruthy()
  // Nagłówek sortuje, a drugie kliknięcie odwraca.
  fireEvent.click(within(screen.getByRole('table')).getByRole('button', { name: 'Rozmiar' }))
  await waitFor(() => expect(askedFilter(mock)).toMatchObject({ sort: 'size', desc: null }))
  fireEvent.click(within(screen.getByRole('table')).getByRole('button', { name: /^Rozmiar/ }))
  await waitFor(() => expect(askedFilter(mock)).toMatchObject({ sort: 'size', desc: 'true' }))
  expect(screen.getByRole('columnheader', { name: /Rozmiar/ }).getAttribute('aria-sort')).toBe('descending')
})

test('filtr układa się z warunków, mówi zdaniem i zapisuje pod nazwą', async () => {
  let own: object[] = []
  const mock = serve({
    user: admin,
    more: filesApi({
      'POST /api/admin/files/filters': (body) => {
        own = [{ id: 'f-1', name: body.name, shared: body.shared, count: 3, view: body.view }]
        return Response.json({ id: 'f-1' })
      },
    }, () => overview({ own })),
  })
  // Stary link do działu „bez polskiego” prowadzi do gotowego filtra.
  open('/library?area=polish&kind=audio')
  expect(await screen.findByText('Filmy i odcinki bez polskiego dźwięku')).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.files.edit }))
  fireEvent.click(await screen.findByRole('button', { name: pl.files.add }))
  // Niedokończony warunek niczego nie zawęża.
  expect(screen.getByText(pl.files.incomplete)).toBeTruthy()
  expect(askedFilter(mock).filter).toEqual(lacksPolish)
  const row = () => screen.getAllByRole('group', { name: /^Warunek:/ }).at(-1)!
  fireEvent.change(within(row()).getByLabelText(pl.files.field), { target: { value: 'subtitles' } })
  fireEvent.change(within(row()).getByLabelText(pl.files.op), { target: { value: 'has' } })
  fireEvent.click(within(row()).getByRole('button', { name: /^Wartość/ }))
  fireEvent.click(await within(row()).findByLabelText('polski (9)'))
  expect(await screen.findByText('Filmy i odcinki bez polskiego dźwięku, ale z polskimi napisami')).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.files.add }))
  fireEvent.change(within(row()).getByLabelText(pl.files.field), { target: { value: 'quality' } })
  fireEvent.change(within(row()).getByLabelText(pl.files.value), { target: { value: '1080p' } })
  fireEvent.click(screen.getByRole('button', { name: pl.files.add }))
  fireEvent.change(within(row()).getByLabelText(pl.files.field), { target: { value: 'type' } })
  fireEvent.click(within(row()).getByRole('button', { name: /^Wartość/ }))
  fireEvent.click(await within(row()).findByLabelText(/^filmy/))
  expect(await screen.findByText('Filmy bez polskiego dźwięku, ale z polskimi napisami, poniżej 1080p')).toBeTruthy()
  await waitFor(() => expect(askedFilter(mock).filter.items).toHaveLength(4))

  fireEvent.change(screen.getByLabelText(pl.files.name), { target: { value: 'Do dogrania' } })
  fireEvent.click(screen.getByRole('button', { name: pl.files.saveNew }))
  const chip = await screen.findByRole('button', { name: 'Do dogrania 3' })
  await waitFor(() => expect(chip.getAttribute('aria-pressed')).toBe('true'))
  const [sent] = sentTo(mock, 'POST', '/api/admin/files/filters') as any[]
  expect(sent.view).toMatchObject({ area: 'polish', sort: 'title', columns: ['quality', 'audio', 'subtitles', 'size', 'duration'] })
  expect(sent.view.filter.items[1]).toEqual({ field: 'subtitles', op: 'has', values: ['pol'] })
})

test('zdanie o filtrze składa liczby, grupy i „nie wiadomo” w obu językach', async () => {
  const filter = (value: object) => value as Filter
  const tell = (language: string, value: object) => sentence(i18n.getFixedT(language), language, filter(value), [])
  const group = {
    match: 'all',
    items: [
      { field: 'size', op: 'between', values: ['1.5', '20'] }, { match: 'any', items: [{ field: 'hdr', op: 'yes', values: [] }, { field: 'videoCodec', op: 'is', values: ['hevc', 'av1'] }] },
      { field: 'added', op: 'lastDays', values: ['1'] }, { field: 'frameRate', op: 'unknown', values: [] }, { field: 'size', op: 'below', values: [] },
    ],
  }
  expect(tell('pl', group)).toBe('Filmy i odcinki: rozmiar od 1,5 do 20 GB, (w HDR lub kodek obrazu: H.265 (HEVC) lub AV1), dodane w ostatnim 1 dniu, klatki na sekundę: nie wiadomo')
  expect(tell('en', group)).toContain('size from 1.5 to 20 GB, (in HDR or video codec: H.265 (HEVC) or AV1), added in the last 1 day')
  expect(tell('pl', { match: 'all', items: [{ field: 'audio', op: 'only', values: ['pol', 'eng'] }] })).toBe('Filmy i odcinki tylko z polskim lub angielskim dźwiękiem')
  expect(tell('pl', { match: 'all', items: [{ field: 'subtitles', op: 'lacks', values: ['hin'] }] })).toBe('Filmy i odcinki bez napisów w języku: hindi')
  expect(tell('pl', suspicious)).toBe('Filmy i odcinki budzące podejrzenia')
  expect(tell('pl', everyFile)).toBe('Wszystkie filmy i odcinki')
  // Zepsuty filtr z adresu nie zatrzymuje ekranu.
  expect(parse('{"match":"all","items":[{"field":"x","op":"is"}]}')).toBeUndefined()
  expect(parse('nic')).toBeUndefined()
})

test('progi, ukryte filtry i starszy plugin', async () => {
  const mock = serve({
    user: { ...viewer, managesServers: true },
    more: filesApi({ 'PUT /api/admin/files/limits/id-1': noContent, 'PUT /api/admin/files/presets': noContent, 'PUT /api/admin/tidy/settings/id-1': noContent }, () => overview({ servers: [{ ...overview().servers[0], fileData: false, limits: { ...limits, shortMovie: 5 } }] })),
  })
  open('/library?area=files')
  expect(await screen.findByText(/Bez rozmiaru i długości plików: Salon\..*0\.7\.0/)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.files.limits.title }))
  fireEvent.change(screen.getByLabelText('Słaba jakość: Salon'), { target: { value: '1080' } })
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/tidy/settings/id-1')).toEqual([{ lowBelow: 1080 }]))
  fireEvent.click(await screen.findByRole('button', { name: pl.files.limits.reset }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/files/limits/id-1')).toEqual([limits]))
  fireEvent.click(screen.getByRole('button', { name: 'Pokaż ukryte filtry (1)' }))
  fireEvent.click(await screen.findByRole('button', { name: 'Największe pliki 1' }))
  fireEvent.click(await screen.findByRole('button', { name: pl.files.showPreset }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/files/presets')).toEqual([{ preset: 'large', hidden: false }]))
  // Udostępniać może tylko główny administrator.
  fireEvent.click(screen.getByRole('button', { name: pl.files.edit }))
  expect(screen.queryByLabelText(pl.files.share)).toBeNull()
})

test('zwykła osoba nie ma ekranu porządków, a sezon 0 to odcinki specjalne', async () => {
  serve({ user: viewer })
  open('/library')
  expect(await screen.findByText(pl.failure.notFound)).toBeTruthy()
  expect(screen.queryByRole('link', { name: pl.tidy.title })).toBeNull()
  const { seasonsText } = await import('./screens/Requests')
  expect([[0], [0, 1], [1, 2], []].map((seasons) => seasonsText(i18n.t, seasons))).toEqual(['odcinki specjalne', 'sezon 1 i odcinki specjalne', 'sezony 1, 2', pl.requests.wholeSeries])
})

test('ekipa ma polskie nazwy, a nieznana praca zostaje po angielsku tylko na pełnej liście', async () => {
  const crew = (personId: number, name: string, character: string) => ({ personId, name, role: 'crew', character })
  const people = [crew(1, 'Pisarz', 'Screenplay / Producer'), crew(2, 'Operator', 'Director of Photography'), crew(3, 'Kompozytorka', 'Original Music Composer (uncredited)'), crew(4, 'Dziwny', 'Key Grip'), crew(1, 'Pisarz', 'Screenplay'),
    ...[5, 6, 7, 8].map((id) => crew(id, `Producent ${id}`, 'Producer'))]
  serve({ user: admin, more: { 'GET /api/movies/m-1': () => Response.json({ ...movie, people }) } })
  open('/movies/m-1')
  const value = async (name: string) => (await screen.findByText(name, { selector: 'dt' })).nextSibling!.textContent
  expect(await value(pl.movie.key.writing)).toBe('Pisarz')
  expect(await value(pl.movie.key.camera)).toBe('Operator')
  expect(await value(pl.movie.key.music)).toBe('Kompozytorka')
  expect(await value(pl.movie.key.production)).toBe('PisarzProducent 5Producent 6Producent 7')
  expect(screen.queryByText(/Key Grip/)).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: 'Pokaż całą ekipę (8)' }))
  expect(await value(pl.movie.key.production)).toContain('Producent 8')
  expect(await value(pl.movie.crew)).toBe('DziwnyKey Grip')
})

test('znaczek serialu dopisuje lepszą jakość części odcinków, a opis jest nad „Gdzie obejrzeć” w każdej skórce', async () => {
  const best = { server: 'Salon', width: 1920, height: 1080, part: { width: 3840, height: 2160 } }
  serve({ user: admin, movies: { total: 1, page: 1, pageSize: 48, movies: [{ ...tile, type: 'series', best }] } })
  open('/series')
  expect(await screen.findByText('część w 4K')).toBeTruthy()
  expect(screen.getByText('1080p')).toBeTruthy()
  for (const { id } of skins) {
    cleanup()
    serve({ user: admin, skin: id })
    open('/movies/m-1')
    expect((await screen.findByText('Spice.')).compareDocumentPosition(screen.getByText(pl.movie.where)) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  }
})

test('zakres obrazu ma nazwę zrozumiałą dla człowieka', () => {
  const names = ['SDR', 'DOVIInvalid', null, 'HDR10Plus', 'DOVI', 'DOVIWithSDR', 'DOVIWithEL', 'DOVIWithHDR10', 'DOVIWithELHDR10Plus'].map(rangeName)
  expect(names).toEqual([null, null, null, 'HDR10+', 'Dolby Vision', 'Dolby Vision', 'Dolby Vision', 'Dolby Vision, HDR10', 'Dolby Vision, HDR10+'])
})

test('bez zwykłego producenta w produkcji jest producent wykonawczy', () => {
  const crew = (name: string, character: string) => ({ personId: 1, name, role: 'crew' as const, character })
  expect(sortCrew([crew('Ewa', 'Executive Producer')]).others).toEqual([])
  expect(sortCrew([crew('Ewa', 'Executive Producer')]).groups.map((group) => [group.id, group.people[0].name])).toEqual([['production', 'Ewa']])
  expect(sortCrew([crew('Ewa', 'Executive Producer'), crew('Jan', 'Producer')]).groups[0].people.map((person) => person.name)).toEqual(['Jan'])
})

test('kafelek mówi, czy można prosić, a liczbę chętnych widzi tylko administrator', async () => {
  const movies = [
    { ...tile, ask: null },
    { ...tile, mediaId: 'm-2', title: 'Brak', serverCount: 0, best: null, ask: 'can', wanted: null },
    { ...tile, mediaId: 'm-3', title: 'Czekają', serverCount: 0, best: null, ask: 'others', wanted: 2 },
    { ...tile, mediaId: 'm-4', title: 'Moja', serverCount: 0, best: null, ask: 'mine', wanted: null },
  ]
  for (const skin of skins) {
    cleanup()
    serve({ skin: skin.id, user: admin, movies: { total: 4, page: 1, pageSize: 48, movies } })
    open('/movies')
    expect((await screen.findByRole('link', { name: 'Wyślij prośbę: Brak' })).getAttribute('href')).toBe('/requests/new?media=m-2')
    expect(screen.getByRole('link', { name: 'Też chcę: Czekają' }).getAttribute('href')).toBe('/requests/new?media=m-3')
    expect(screen.getAllByText(pl.requests.already)).toHaveLength(1)
    expect(screen.getAllByRole('link', { name: /^(Wyślij prośbę|Też chcę):/ })).toHaveLength(2)
    expect(screen.getByRole('link', { name: '2 osoby chcą: Czekają' }).getAttribute('href')).toBe('/requests/manage?media=m-3')
  }
})

test('na stronie tytułu nie ma prośby, gdy mam plik, a serial bez odcinków ją ma', async () => {
  serve({ user: viewer, mine: { ask: 'can' } })
  open('/movies/m-1')
  expect(await screen.findByRole('button', { name: new RegExp(`^${pl.mine.markTitle.split('{{')[0]}`) })).toBeTruthy()
  expect(screen.queryByRole('link', { name: /^Wyślij prośbę/ })).toBeNull()

  cleanup()
  serve({ user: viewer, mine: { ask: 'mine' }, more: { 'GET /api/movies/m-1': () => Response.json({ ...movie, type: 'series', comparison: null, whole: null, seasons: [], servers: [] }) } })
  open('/movies/m-1')
  expect(await screen.findByText(pl.requests.already)).toBeTruthy()
})

test('filtr „Nie ma w Jellyfinie” jest tylko dla administratorów, a skrót do niego w menu', async () => {
  const missing = { any: 4, mine: 5, servers: [{ value: 'id-1', name: 'Salon', count: 6 }, { value: 'id-2', name: 'Strych', count: 7 }], origins: [{ value: 'request', count: 1 }, { value: 'collection', count: 2 }, { value: 'gone', count: 0 }], requested: 1 }
  const filters = (more: object) => ({ 'GET /api/movies/filters': () => Response.json({ genres: [], countries: [], years: [], rating: false, runtime: false, state: false, hdr: false, vod: false, types: null, resolutions: [], audio: [], subtitles: [], libraries: [], ...more }) })
  const keeper = { ...admin, isMainAdmin: false, canModerate: false }
  const mock = serve({ user: keeper, more: filters({ missing }) })
  open('/watchlist')
  await screen.findByRole('button', { name: pl.nav.admin })
  administration()
  expect(screen.getByRole('link', { name: pl.nav.missing }).getAttribute('href')).toBe('/search?absent=mine')
  fireEvent.click(screen.getByRole('link', { name: pl.nav.missing }))
  await listed(mock, 'page=1&absent=mine&type=all&announcements=hide')
  await waitFor(() => expect(chips()).toContain('Nie ma w Jellyfinie: na żadnym z moich serwerów ✕'))
  const options = (label: string) => [...(screen.getByLabelText(label) as HTMLSelectElement).options].map((option) => option.text)
  expect(options(pl.filters.absent)).toEqual([pl.filters.any, 'na żadnym z moich serwerów (5)', 'na serwerze Salon (6)', 'na serwerze Strych (7)', 'na żadnym serwerze (4)'])
  expect(options(pl.filters.origin)).toEqual([pl.filters.any, 'z prośby (1)', 'z kolekcji filmów (2)', 'plik zniknął z serwera'])
  fireEvent.change(screen.getByLabelText(pl.filters.absent), { target: { value: 'id-2' } })
  fireEvent.click(screen.getByLabelText(`${pl.filters.requested} (1)`))
  await listed(mock, 'page=1&absent=id-2&requested=true&type=all')

  // Z jednym serwerem nie ma czego wybierać.
  cleanup()
  serve({ user: keeper, more: filters({ missing: { ...missing, servers: missing.servers.slice(0, 1) } }) })
  open('/search?absent=mine')
  await waitFor(() => expect(options(pl.filters.absent)).toEqual([pl.filters.any, 'na moim serwerze (5)', 'na żadnym serwerze (4)']))

  // Zwykła osoba nie ma ani filtra, ani skrótu, a wybór tylko swoich tytułów jest zawsze widoczny.
  cleanup()
  serve({ user: viewer, more: filters({ missing: null }) })
  open('/movies')
  expect(await screen.findByLabelText(pl.filters.available)).toBeTruthy()
  expect(screen.getByLabelText(pl.filters.available).closest('#filters')).toBeNull()
  expect(screen.queryByLabelText(pl.filters.absent)).toBeNull()
  expect(screen.queryByRole('button', { name: pl.nav.admin })).toBeNull()
})

test('z liczby chętnych administrator trafia na prośby o jeden tytuł', async () => {
  const mock = serve({
    user: { ...admin, isMainAdmin: false }, status: 'active',
    more: { 'GET /api/admin/requests': () => Response.json({ page: 1, pageSize: 24, counts: { new: 9, accepted: 0, rejected: 0, done: 0 }, requests: [{ request, title: askedTitle, people: ['Ola'], personIds: ['p-1'] }] }) },
  })
  open('/requests/manage?media=m-1')
  expect(await screen.findByText('Proszą: Ola')).toBeTruthy()
  expect(screen.queryByLabelText(pl.requests.show)).toBeNull()
  expect(screen.getByRole('link', { name: pl.requests.allTitles }).getAttribute('href')).toBe('/requests/manage')
  expect(mock.mock.calls.some(([path]) => path.startsWith('/api/admin/requests?') && path.includes('media=m-1'))).toBe(true)
})

const outside = [
  { source: 'imdb', value: 8.7, scale: 10, votes: 2000000, url: 'https://www.imdb.com/title/tt1/', origin: 'imdb' },
  { source: 'tomatoes', value: 93, scale: 100, votes: 210, url: null, origin: 'mdblist' },
  { source: 'letterboxd', value: 4.2, scale: 5, votes: 3000, url: 'https://letterboxd.com/imdb/tt1/', origin: 'mdblist' },
  { source: 'rogerebert', value: 3.5, scale: 4, votes: null, url: null, origin: 'mdblist' },
]

test('strona tytułu ma oceny z innych serwisów w ich skalach i wymagane podpisy', async () => {
  serve({ user: admin, more: { 'GET /api/movies/m-1/ratings': () => Response.json({ ratings: outside, waiting: false }) } })
  open('/movies/m-1')
  const box = within(await screen.findByRole('region', { name: pl.ratings.title }))
  // Ocena z listy filmów jest pierwsza i widać ją od razu, a reszta dochodzi.
  await box.findByText('IMDb')
  expect(box.getAllByRole('listitem').map((item) => item.textContent!.replace(/\s/g, ' '))).toEqual(['Jellyfin7,8/10', 'IMDb8,7/102 000 000 głosów', 'Rotten Tomatoes: krytycy93%210 głosów', 'Letterboxd4,2/53000 głosów', 'RogerEbert.com3,5/4'])
  expect(box.getByRole('link', { name: 'IMDb' }).getAttribute('href')).toBe('https://www.imdb.com/title/tt1/')
  expect(box.queryByRole('link', { name: 'RogerEbert.com' })).toBeNull()
  expect(box.getByText(/Information courtesy of IMDb/)).toBeTruthy()
  expect(box.getByRole('link', { name: pl.ratings.viaMdblist }).getAttribute('href')).toBe('https://mdblist.com')
})

test('tytuł bez ocen z zewnątrz nie ma pustej ramki', async () => {
  const mock = serve({ user: admin, more: { 'GET /api/movies/m-1': () => Response.json({ ...movie, rating: null }) } })
  open('/movies/m-1')
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/movies/m-1/ratings')).toBe(true))
  expect(await screen.findByRole('heading', { name: 'Diuna' })).toBeTruthy()
  expect(screen.queryByRole('region', { name: pl.ratings.title })).toBeNull()
})

const ranked = { total: 60, page: 1, pageSize: 48, movies: [tile, { ...tile, mediaId: 'm-9', title: 'Drugi' }], scores: [
  { score: 8.654, ratings: [{ source: 'imdb', value: 8.7, scale: 10, votes: 2000000, origin: 'imdb' }] }, { score: 8.1, ratings: [{ source: 'imdb', value: 8.2, scale: 10, votes: 5, origin: 'imdb' }] },
] }
const lastRanking = (mock: ReturnType<typeof serve>) => new URLSearchParams(mock.mock.calls.map(([path]) => path).filter((path) => path.startsWith('/api/movies?')).at(-1)!.split('?')[1])

test('ranking: miejsca, źródło zapamiętane na koncie, pokrycie i zapis', async () => {
  const mock = serve({ user: admin, movies: ranked })
  open('/ranking')
  expect((await screen.findByRole('link', { name: /Drugi/ })).getAttribute('href')).toBe('/movies/m-9')
  expect(screen.getByText('8,65')).toBeTruthy()
  expect(screen.getByText('2')).toBeTruthy()
  expect(screen.getByText(/IMDb: oceny ma 4000 z 5000 tytułów/)).toBeTruthy()
  expect(Object.fromEntries(lastRanking(mock))).toMatchObject({ ranking: 'true', by: 'imdb', type: 'movie', minVotes: '0' })
  // Jednym wynikiem rządzi ranking, więc nie ma drugiego sortowania.
  expect(screen.queryByLabelText(pl.filters.sort)).toBeNull()

  fireEvent.click(screen.getByRole('button', { name: new RegExp(`^${pl.ranking.by}`) }))
  fireEvent.click(screen.getByRole('checkbox', { name: 'Trakt' }))
  await waitFor(() => expect(lastRanking(mock).getAll('by')).toEqual(['imdb', 'trakt']))
  expect(sentTo(mock, 'PUT', '/api/ranking')).toEqual([{ by: ['imdb', 'trakt'], minVotes: null }])
  expect(screen.getByText(/własny wynik Nazwa z API, czyli średnia z ocen: IMDb i Trakt/)).toBeTruthy()
  expect(screen.getByText(pl.ranking.incomplete)).toBeTruthy()
  expect(screen.getByRole('link', { name: pl.ratings.viaMdblist })).toBeTruthy()

  fireEvent.change(screen.getByLabelText(pl.ranking.minVotes), { target: { value: '1000' } })
  await waitFor(() => expect(lastRanking(mock).get('minVotes')).toBe('1000'))
  fireEvent.click(screen.getByLabelText(pl.filters.available))
  await waitFor(() => expect(lastRanking(mock).get('available')).toBe('true'))
  expect(lastRanking(mock).getAll('by')).toEqual(['imdb', 'trakt'])
  fireEvent.click(screen.getByRole('button', { name: /^Seriale/ }))
  await waitFor(() => expect(lastRanking(mock).get('type')).toBe('series'))

  fireEvent.click(screen.getByRole('button', { name: pl.search.save }))
  fireEvent.click(screen.getByRole('button', { name: pl.search.saveNow }))
  await waitFor(() => expect(sentTo(mock, 'POST', '/api/searches')).toHaveLength(1))
  const { query } = sentTo(mock, 'POST', '/api/searches')[0] as { query: string }
  expect(new URLSearchParams(query).get('ranking')).toBe('true')
  cleanup()
  serve({ user: admin, searches: { saved: [{ id: 'r', name: 'Mój ranking', phrase: 'x', query }], recent: [] } })
  open('/search')
  expect((await screen.findByRole('link', { name: 'Mój ranking' })).getAttribute('href')).toBe(`/ranking?${query}`)
})

test('ranking społeczności bez głosów tłumaczy, czego brakuje', async () => {
  const mock = serve({ user: admin, movies: { total: 0, page: 1, pageSize: 48, movies: [], scores: [] } })
  open('/ranking?by=community')
  expect(await screen.findByText(pl.ranking.emptyCommunity)).toBeTruthy()
  expect(screen.getByText(/co najmniej 3 osoby/)).toBeTruthy()
  expect(lastRanking(mock).get('minVotes')).toBe('3')
})

test('katalog sortuje i filtruje według wybranego źródła', async () => {
  const mock = serve({ user: admin, movies: ranked, more: { 'GET /api/movies/filters': () => Response.json({ genres: [], countries: [], years: [], rating: true, runtime: false, state: false, hdr: false, vod: false, types: null, resolutions: [], audio: [], subtitles: [], libraries: [], sources: ['imdb', 'trakt'] }) } })
  open('/movies')
  fireEvent.click(await screen.findByRole('button', { name: new RegExp(`^${pl.filters.by}`), hidden: true }))
  expect(screen.queryByLabelText(pl.filters.byFrom)).toBeNull()
  fireEvent.click(screen.getByRole('checkbox', { name: 'IMDb', hidden: true }))
  fireEvent.change(await screen.findByLabelText(pl.filters.byFrom), { target: { value: '8' } })
  fireEvent.change(screen.getByLabelText(pl.filters.sort), { target: { value: 'source' } })
  await waitFor(() => expect(Object.fromEntries(lastRanking(mock))).toMatchObject({ by: 'imdb', byFrom: '8', sort: 'source' }))
  // Widać ocenę, według której lista jest ułożona, i wymagany podpis.
  expect(screen.getByText('8,7/10')).toBeTruthy()
  expect(screen.getByText(/Information courtesy of IMDb/)).toBeTruthy()
  // Bez źródła serwer odrzuciłby taki filtr, więc znikają razem.
  fireEvent.click(screen.getByRole('button', { name: pl.filters.remove.replace('{{name}}', `${pl.filters.by}: IMDb`) }))
  await waitFor(() => expect([...lastRanking(mock).keys()].filter((name) => ['by', 'byFrom', 'sort'].includes(name))).toEqual([]))
})

test('MDBList pokazuje zużycie obu części i wraca do domyślnych limitów', async () => {
  const mock = serve({ user: admin, more: { 'GET /api/admin/mdblist': () => Response.json({ ...mdblist, enabled: true, queueLimit: 700 }) } })
  open('/settings/integrations')
  expect(await screen.findByRole('heading', { name: new RegExp(pl.mdblist.title) })).toBeTruthy()
  for (const text of ['12 z 200', '0 z 700', '38', '950 z 1000', '7 z 20']) expect(screen.getAllByText(text).length).toBeGreaterThan(0)
  expect(screen.getByText(pl.mdblist.queueHint)).toBeTruthy()
  // Włączona kolejka ma stałe ostrzeżenie, a przy samym polu zdanie jest zawsze.
  expect(screen.getAllByRole('alert').some((alert) => alert.textContent?.startsWith(pl.mdblist.queueOn))).toBe(true)
  expect(screen.getByText(new RegExp(`^${pl.mdblist.queueRule.slice(0, 40)}`))).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.mdblist.reset, hidden: true }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/mdblist')).toEqual([{ paused: false, queueLimit: 0, reserveLimit: 200, minHours: 24 }]))
})

test('oceny IMDb włącza się osobno, a zepsuty plik jest opisany', async () => {
  const mock = serve({ user: admin, more: { 'GET /api/admin/imdb': () => Response.json({ ...imdbFile, enabled: true, result: 'damaged', triedAt: '2026-12-26T10:00:00Z' }) } })
  open('/settings/integrations')
  expect(await screen.findByText(pl.imdb.terms)).toBeTruthy()
  expect(screen.getByText(new RegExp(pl.imdb.results.damaged))).toBeTruthy()
  fireEvent.click(screen.getByLabelText(pl.imdb.enabled))
  fireEvent.click(screen.getByRole('button', { name: pl.imdb.save }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/imdb')).toEqual([{ enabled: false }]))
})

test('plik krótszy niż minuta ma długość w sekundach', () => {
  expect(formatLength(5, 'pl')).toMatch(/^5\s?s/)
  expect(formatLength(60, 'pl')).toBe(formatDuration(60, 'pl'))
  const text = doubtText(i18n.t, 'pl', { reason: 'short', sure: true, value: 0.08, other: 118, basis: 'tmdb', twin: null })
  expect(text).toMatch(/^Plik trwa 5\s?s\S*, a film według TMDB 118 min\.$/)
})

test('ikona osoby otwiera menu z linkami do konkretnych miejsc, a Escape i wejście na ekran je zamyka', async () => {
  serve({ user: { ...admin, isMainAdmin: false, managesServers: false, canModerate: false } })
  open('/')
  const button = await screen.findByRole('button', { name: personal })
  // Przed otwarciem nie ma w stronie żadnego z tych linków, więc nic nie jest w dwóch miejscach.
  for (const name of [pl.nav.watchlist, pl.logout, pl.account.title]) expect(screen.queryByRole('link', { name })).toBeNull()
  expect(screen.queryByRole('combobox', { name: pl.language })).toBeNull()
  fireEvent.click(button)
  const menu = within(screen.getByRole('navigation', { name: pl.menu.title }))
  expect(menu.getAllByRole('list').map((list) => within(list).getAllByRole('link').map((link) => link.getAttribute('href')))).toEqual([
    ['/watchlist', '/lists', '/tracked', '/my-history', '/stats', '/requests', '/together'],
    ['/account', '/account#avatar', '/account#skin', '/account#links', '/account#subscriptions'],
    ['/notices', '/account#notices', '/account#tracking'],
    ['/account#history', '/account#findable', '/account#avatar-visibility', '/account#subscriptions-visibility', '/account#suggestions'],
    ['/account#password', '/account#security', '/account#sessions'],
  ])
  expect(screen.getByRole('combobox', { name: pl.language })).toBeTruthy()
  expect(screen.getByRole('button', { name: pl.logout })).toBeTruthy()
  fireEvent.keyDown(menu.getByRole('link', { name: pl.together.title }), { key: 'Escape' })
  expect(button.getAttribute('aria-expanded')).toBe('false')
  expect(document.activeElement).toBe(button)
  fireEvent.click(button)
  fireEvent.click(screen.getByRole('link', { name: pl.together.title }))
  expect(await screen.findByRole('heading', { name: pl.together.title })).toBeTruthy()
  expect(button.getAttribute('aria-expanded')).toBe('false')
})

test('konto testowe nie ma w menu haseł, których nie może zmienić', async () => {
  serve({ user: { ...admin, isTestAccount: true } })
  open('/')
  fireEvent.click(await screen.findByRole('button', { name: personal }))
  expect(screen.queryByRole('link', { name: pl.account.password })).toBeNull()
  expect(screen.getByRole('link', { name: pl.account.sessions })).toBeTruthy()
})

test('każdy link z menu osoby trafia w istniejące miejsce ekranu konta, także kliknięty drugi raz', async () => {
  serve({ user: admin, more: {
    'GET /api/suggestions/settings': () => Response.json({ enabled: true, hidden: [], liked: [] }),
    'GET /api/tracking': () => Response.json({ today: '2031-03-01', tracks: [], worth: [], defaults: { kinds: [], server: true, whole: false }, link: null, isLocal: true }),
    'GET /api/together': () => Response.json({ people: { name: 'Szef', findable: false, codes: 0, friends: [], received: [], sent: [], blocked: [] }, groups: [], invitations: [] }),
  } })
  const seen: string[] = []
  vi.spyOn(HTMLElement.prototype, 'scrollIntoView').mockImplementation(function (this: HTMLElement) { seen.push(this.id) })
  open('/account')
  await screen.findByRole('heading', { name: pl.avatar.title })
  const button = screen.getByRole('button', { name: personal })
  fireEvent.click(button)
  const targets = within(screen.getByRole('navigation', { name: pl.menu.title })).getAllByRole('link').map((link) => link.getAttribute('href')!).filter((href) => href.includes('#')).map((href) => href.split('#')[1])
  fireEvent.click(button)
  for (const target of [...targets, targets.at(-1)!]) {
    await waitFor(() => expect(document.getElementById(target), target).toBeTruthy())
    seen.length = 0
    fireEvent.click(button)
    fireEvent.click(document.querySelector(`a[href="/account#${target}"]`)!)
    await waitFor(() => expect(seen).toContain(target))
    expect(document.activeElement?.id).toBe(target)
  }
})


test('avatar: gotowy obrazek zmienia się jednym kliknięciem, od razu także u góry, i tak samo znika', async () => {
  let state = { ...avatarState }
  const user = { ...admin }
  const mock = serve({
    user,
    more: {
      'GET /api/account/avatar': () => Response.json(state),
      'PUT /api/account/avatar': (body) => { state = { ...state, kind: 'ready' }; user.avatar = { ready: body.ready, image: null }; return new Response(null, { status: 204 }) },
      'DELETE /api/account/avatar': () => { state = { ...state, kind: null }; user.avatar = null; return new Response(null, { status: 204 }) },
      'PUT /api/account/avatar/visibility': (body) => { state = { ...state, visibility: body.visibility }; return new Response(null, { status: 204 }) },
    },
  })
  open('/account')
  expect(await screen.findByText(pl.avatar.kinds.none)).toBeTruthy()
  // Bez logowania przez Google nie ma o nim ani słowa.
  expect(screen.queryByText(pl.avatar.google)).toBeNull()
  expect(Object.keys(readyAvatars)).toHaveLength(20)
  expect(Object.keys(pl.avatar.pictures)).toEqual(Object.keys(readyAvatars))
  const button = screen.getByRole('button', { name: personal })
  expect(button.querySelector('svg')).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: pl.avatar.pictures.robot }))
  expect(await screen.findByText(pl.avatar.kinds.ready)).toBeTruthy()
  await waitFor(() => expect(button.querySelector('svg')).toBeTruthy())
  expect(screen.getByRole('button', { name: pl.avatar.pictures.robot }).getAttribute('aria-pressed')).toBe('true')
  fireEvent.change(screen.getByLabelText(pl.avatar.visibility), { target: { value: 'friends' } })
  expect(await screen.findByText(pl.avatar.visibilitySaved)).toBeTruthy()
  expect(sentTo(mock, 'PUT', '/api/account/avatar/visibility')).toEqual([{ visibility: 'friends' }])
  fireEvent.click(screen.getByRole('button', { name: pl.avatar.remove }))
  expect(await screen.findByText(pl.avatar.kinds.none)).toBeTruthy()
  await waitFor(() => expect(button.querySelector('svg')).toBeNull())
})

test('avatar z pliku: limit przed wysłaniem, wycinek z suwaków i wysłany oryginalny plik', async () => {
  const saved: string[] = []
  const mock = serve({ user: admin, more: { 'GET /api/account/avatar': () => Response.json(avatarState) } })
  const answer = mock.getMockImplementation()!
  mock.mockImplementation(async (path, init) => {
    if (!path.startsWith('/api/account/avatar/file')) return answer(path, init)
    expect(init.body).toBeInstanceOf(Blob)
    saved.push(path)
    return new Response(null, { status: 204 })
  })
  vi.stubGlobal('createImageBitmap', async (file: File) => {
    if (file.name === 'zly.svg') throw new Error('nie obraz')
    return { width: 400, height: 200 }
  })
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null)
  open('/account')
  const pick = (name: string, size = 10) => {
    const file = new File(['x'], name)
    Object.defineProperty(file, 'size', { value: size })
    fireEvent.change(screen.getByLabelText(new RegExp(`^${pl.avatar.pick}`)), { target: { files: [file] } })
  }
  expect(await screen.findByText(/najwyżej 10 MB/)).toBeTruthy()
  pick('duzy.jpg', avatarState.maxBytes + 1)
  expect(await screen.findByText(pl.errors.avatar_too_large)).toBeTruthy()
  pick('zly.svg')
  expect(await screen.findByText(pl.errors.invalid_image)).toBeTruthy()
  expect(saved).toEqual([])

  pick('dobry.jpg')
  fireEvent.change(await screen.findByLabelText(pl.avatar.moveX), { target: { value: '1' } })
  // Przy tym przybliżeniu nie ma czego przesuwać w pionie.
  expect(screen.queryByLabelText(pl.avatar.moveY)).toBeNull()
  fireEvent.change(screen.getByLabelText(pl.avatar.zoom), { target: { value: '2' } })
  expect(screen.getByLabelText(pl.avatar.moveY)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.avatar.save }))
  await waitFor(() => expect(saved).toEqual(['/api/account/avatar/file?x=1.0000&y=0.5000&size=0.5000']))
  await waitFor(() => expect(screen.queryByLabelText(pl.avatar.zoom)).toBeNull())
})

test('avatar z Google: mówi, dlaczego nie można, pyta Google dopiero po kliknięciu i pokazuje nieudane pobranie', async () => {
  let state = { ...avatarState, google: 'unlinked' }
  const mock = serve({
    user: admin,
    more: { 'GET /api/account/avatar': () => Response.json(state), 'POST /api/google/start': () => Response.json({ url: 'https://accounts.google.test/' }) },
  })
  const { unmount } = open('/account')
  expect(await screen.findByText(pl.avatar.googleUnlinked)).toBeTruthy()
  expect(screen.queryByRole('button', { name: pl.avatar.googleUse })).toBeNull()
  unmount()

  state = { ...state, google: 'linked', download: 'failed' }
  vi.stubGlobal('location', { ...window.location, origin: window.location.origin, assign: vi.fn() })
  open('/account')
  expect(await screen.findByText(pl.avatar.googleFailed)).toBeTruthy()
  expect(sentTo(mock, 'POST', '/api/google/start')).toEqual([])
  fireEvent.click(screen.getByRole('button', { name: pl.avatar.googleUse }))
  await waitFor(() => expect(sentTo(mock, 'POST', '/api/google/start')).toEqual([{ purpose: 'avatar' }]))
})

test('błąd podpowiedzi zabiera ze strony głównej tylko tę część', async () => {
  serve({ user: admin, home: { ...home, suggestions: { state: 'error', items: [], best: [] } } })
  open('/')
  expect(await screen.findByRole('region', { name: pl.home.sections.newMovies })).toBeTruthy()
  expect(screen.queryByRole('region', { name: pl.home.sections.suggestions })).toBeNull()
  expect(screen.queryByRole('alert')).toBeNull()
})

test('przy małej liczbie sygnałów najlepiej oceniane mają własną nazwę, a portal zaprasza do wskazania tytułów', async () => {
  const best = [{ ...tile, mediaId: 'm-30', title: 'Najlepszy' }]
  serve({ user: admin, home: { ...home, suggestions: { state: 'few', items: suggested.here.slice(0, 1), best } }, more: {
    'GET /api/suggestions': () => Response.json({ ...suggested, state: 'few', here: suggested.here.slice(0, 1), outside: [], best }),
    'GET /api/suggestions/start': () => Response.json({ state: 'ready', page: 1, more: false, movies: [{ ...tile, mediaId: 'm-31', title: 'Znany' }], liked: [] }),
  } })
  open('/')
  expect(within(await screen.findByRole('region', { name: pl.home.sections.best })).getByText('Najlepszy')).toBeTruthy()
  expect(within(screen.getByRole('region', { name: pl.home.sections.suggestions })).queryByText('Najlepszy')).toBeNull()
  fireEvent.click(screen.getByRole('link', { name: pl.home.suggestionsStart }))
  expect(await screen.findByText(pl.suggestions.few)).toBeTruthy()
  expect(within(screen.getByRole('region', { name: pl.suggestions.best })).getByText('Najlepszy')).toBeTruthy()
  expect(await screen.findByRole('button', { name: /Znany/ })).toBeTruthy()
})

const together = {
  people: { name: 'Szef', findable: false, codes: 0, friends: [{ personId: 'p-1', name: 'Ola', iShare: false, shares: true }], received: [{ personId: 'p-2', name: 'Jan' }], sent: [], blocked: [{ personId: 'p-3', name: 'Natręt' }] },
  groups: [{ groupId: 'g-1', name: 'Piątki', isOwner: true, people: 3, voting: false }],
  invitations: [{ groupId: 'g-2', name: 'Kino domowe', people: 4, from: 'Ola', fromId: 'p-1' }],
}
const none = () => new Response(null, { status: 204 })

test('zaproszenia, zgody i widoczność na ekranie Razem', async () => {
  const sent: [string, object][] = []
  const keep = (name: string) => (body: object) => { sent.push([name, body]); return none() }
  serve({ user: admin, more: {
    'POST /api/friends/answer': keep('answer'), 'POST /api/groups/answer': keep('group'), 'PUT /api/friends/history': keep('history'), 'PUT /api/together/findable': keep('findable'), 'POST /api/friends/block': keep('block'), 'POST /api/friends/invite': keep('invite'),
    'POST /api/friends/search': (body) => { sent.push(['search', body]); return Response.json({ people: [{ personId: 'p-4', name: 'Ewa', state: 'none' }] }) },
  } })
  const ask = vi.fn((_: string) => false).mockReturnValueOnce(true)
  vi.stubGlobal('confirm', ask)
  open('/together')
  // Przed dołączeniem do grupy jest napisane, kto zobaczy nazwę.
  expect(await screen.findByText(/wszyscy w grupie zobaczą Twoją nazwę „Szef”/)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: `${pl.together.accept}: Jan` }))
  fireEvent.click(screen.getByRole('button', { name: `${pl.together.refuse}: Kino domowe` }))
  fireEvent.click(screen.getByRole('checkbox', { name: /^Ola może uwzględniać/ }))
  expect((screen.getByRole('checkbox', { name: pl.together.findable }) as HTMLInputElement).checked).toBe(false)
  fireEvent.click(screen.getByRole('checkbox', { name: pl.together.findable }))
  fireEvent.click(screen.getByRole('button', { name: `${pl.together.block}: Ola` }))
  fireEvent.click(screen.getByRole('button', { name: `${pl.together.block}: Jan` }))
  await waitFor(() => expect(sent.map(([name]) => name).sort()).toEqual(['answer', 'block', 'findable', 'group', 'history']))
  expect(Object.fromEntries(sent)).toEqual({ answer: { personId: 'p-2', accept: true }, group: { groupId: 'g-2', accept: false }, history: { personId: 'p-1', allowed: true }, findable: { enabled: true }, block: { personId: 'p-1' } })
  expect(ask).toHaveBeenCalledTimes(2)
  fireEvent.change(screen.getByLabelText(new RegExp(`^${pl.together.findPerson}`)), { target: { value: 'ew' } })
  fireEvent.click(screen.getByRole('button', { name: pl.together.find }))
  fireEvent.click(await screen.findByRole('button', { name: `${pl.together.invite}: Ewa` }))
  await waitFor(() => expect(sent.at(-2)).toEqual(['invite', { personId: 'p-4' }]))
})

test('link od znajomego najpierw pokazuje, czyj to kod', async () => {
  const used: object[] = []
  const mock = serve({ user: admin, more: { 'POST /api/friends/code/check': () => Response.json({ name: 'Ola' }), 'POST /api/friends/code/use': (body) => { used.push(body); return none() } } })
  open('/friend#ABCD-EFGH-JKLM')
  expect(await screen.findByText('Ten kod dała osoba: Ola.')).toBeTruthy()
  expect(used).toEqual([])
  fireEvent.click(screen.getByRole('button', { name: pl.together.becomeFriends }))
  expect(await screen.findByRole('heading', { name: pl.together.title })).toBeTruthy()
  expect(used).toEqual([{ code: 'ABCD-EFGH-JKLM' }])
  expect(mock.mock.calls.some(([path]) => path.includes('ABCD'))).toBe(false)
})

const members = [{ personId: 'p-0', name: 'Szef', isOwner: true, isMe: true, shares: false }, { personId: 'p-1', name: 'Ola', isOwner: false, isMe: false, shares: true }, { personId: 'p-2', name: '', isOwner: false, isMe: false, shares: false }]

test('w grupie: kto ogląda, wynik z powodem, zgoda i głosowanie z tytułem z katalogu', async () => {
  let voteId: string | null = null
  let vote: any
  let sharing = 'none'
  const asked: any[] = []
  const started: any[] = []
  const feature = { kind: 'genre', key: 'science_fiction', second: null, person: null }
  const mock = serve({ user: admin, more: {
    'POST /api/groups/read': () => Response.json({ groupId: 'g-1', name: 'Piątki', isOwner: true, members, invited: [], sharing, voteId }),
    'PUT /api/groups/history': (body) => { sharing = body.allowed ? 'all' : 'none'; return none() },
    'POST /api/together/titles': (body) => {
      asked.push(body)
      return Response.json({ state: 'ready', unknown: body.people.includes('p-2') ? [''] : [], titles: [{ movie: { ...tile, mediaId: 'm-50', title: 'Wspólny' }, features: [feature], wellRated: true, runtime: 90 }, { movie: { ...tile, mediaId: 'm-51', title: 'Zwykły' }, features: [], wellRated: false, runtime: null }] })
    },
    'POST /api/votes': (body) => {
      started.push(body)
      voteId = 'v-1'
      vote = { voteId, startedBy: 'Szef', startedById: 'p-0', endsAt: '2026-12-28T10:00:00Z', endedAt: null, canEnd: true, people: 2, done: 0, isDone: false, winner: null, titles: [{ movie: { ...tile, mediaId: 'm-50', title: 'Wspólny' }, choice: null, result: null }, { movie: tile, choice: null, result: null }] }
      return Response.json({ voteId })
    },
    'POST /api/votes/read': () => Response.json(vote),
    'PUT /api/votes/ballot': (body) => { vote = { ...vote, titles: vote.titles.map((title: any) => (title.movie.mediaId === body.mediaId ? { ...title, choice: body.choice } : title)) }; return none() },
    'PUT /api/votes/done': () => {
      vote = { ...vote, endedAt: '2026-12-27T10:00:00Z', winner: 'm-1', canEnd: false, isDone: true, done: 2, titles: vote.titles.map((title: any, index: number) => ({ ...title, choice: null, result: { yes: index * 2, maybe: 0, no: 1 - index } })) }
      return none()
    },
  } })
  const { unmount } = open('/together/group#g-1')
  expect(await screen.findByText(`Pasuje Wam: ${pl.genres.science_fiction}, 90 minut`)).toBeTruthy()
  expect(screen.getByText(pl.together.available)).toBeTruthy()
  expect(screen.getByText(/Nie wiemy, co już znają: Osoba bez nazwy/)).toBeTruthy()
  expect(asked[0]).toMatchObject({ groupId: 'g-1', people: ['p-1', 'p-2'], type: 'movie' })
  fireEvent.click(screen.getByRole('checkbox', { name: pl.together.noName }))
  await waitFor(() => expect(screen.queryByText(/Nie wiemy, co już znają/)).toBeNull())
  expect(asked.at(-1).people).toEqual(['p-1'])

  fireEvent.click(screen.getByRole('button', { name: pl.together.consentGive }))
  expect(await screen.findByRole('button', { name: pl.together.consentWithdraw })).toBeTruthy()

  // Tytuł z katalogu: zbieranie zostaje przy przechodzeniu między ekranami.
  fireEvent.click(screen.getByRole('button', { name: `${pl.together.toVote}: Wspólny` }))
  expect(screen.queryByRole('button', { name: pl.together.startVote })).toBeNull()
  fireEvent.click(screen.getByRole('link', { name: pl.together.addFromCatalog }))
  await screen.findByRole('heading', { name: pl.kinds.movie })
  unmount()
  const title = open('/movies/m-1')
  fireEvent.click(await screen.findByRole('button', { name: `${pl.together.toVote}: Diuna` }))
  fireEvent.click(await screen.findByRole('link', { name: 'Wróć do grupy „Piątki” (2 w głosowaniu)' }))
  fireEvent.click(await screen.findByRole('button', { name: pl.together.startVote }))

  const ballot = within(await screen.findByRole('region', { name: pl.together.vote }))
  expect(started).toEqual([{ groupId: 'g-1', people: ['p-1'], titles: ['m-50', 'm-1'], hours: 24 }])
  expect(ballot.getByText(pl.together.voteSecret)).toBeTruthy()
  expect(screen.queryByRole('heading', { name: pl.together.newVote })).toBeNull()
  const yes = within(ballot.getByRole('group', { name: 'Twój głos: Diuna' })).getByRole('button', { name: pl.together.votes.yes })
  fireEvent.click(yes)
  await waitFor(() => expect(yes.getAttribute('aria-pressed')).toBe('true'))
  fireEvent.click(ballot.getByRole('button', { name: pl.together.done }))
  expect(await ballot.findByText('Wygrywa: Diuna')).toBeTruthy()
  expect(ballot.getAllByText(/^Tak: /).map((text) => text.textContent)).toEqual(['Tak: 2, może: 0, nie: 0', 'Tak: 0, może: 0, nie: 1'])
  expect(await screen.findByRole('heading', { name: pl.together.newVote })).toBeTruthy()
  // Numery osób, grup i głosowań nigdy nie są w adresie zapytania.
  expect(mock.mock.calls.filter(([path]) => /g-1|p-1|v-1/.test(path))).toEqual([])
  title.unmount()
})

test('głosowanie odświeża się samo i przeżywa chwilową awarię', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
  try {
    let answer = () => Response.json({ voteId: 'v-1', startedBy: null, startedById: null, endsAt: '2026-12-28T10:00:00Z', endedAt: null, canEnd: false, people: 3, done: 1, isDone: null, winner: null, titles: [{ movie: tile, choice: null, result: null }] })
    let reads = 0
    serve({ user: admin, more: {
      'POST /api/groups/read': () => Response.json({ groupId: 'g-1', name: 'Piątki', isOwner: false, members, invited: [], sharing: 'some', voteId: 'v-1' }),
      'POST /api/together/titles': () => Response.json({ state: 'no_server', unknown: [], titles: [] }),
      'POST /api/votes/read': () => { reads++; return answer() },
    } })
    open('/together/group#g-1')
    expect(await screen.findByText('Skończyło głosować: 1 z 3.')).toBeTruthy()
    expect(screen.getByText(pl.together.watching)).toBeTruthy()
    expect(screen.queryByRole('button', { name: pl.together.votes.yes })).toBeNull()
    expect(screen.getByRole('button', { name: pl.together.consentExtend })).toBeTruthy()
    // Lista powtarza tytuły z głosowania, więc czeka zwinięta.
    expect(screen.queryByText(pl.together.noServer)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: pl.together.showChoice }))
    expect(await screen.findByText(pl.together.noServer)).toBeTruthy()
    const before = answer
    answer = () => new Response(null, { status: 503 })
    await vi.advanceTimersByTimeAsync(3100)
    expect(await screen.findByText(pl.errors.unknown)).toBeTruthy()
    expect(screen.getByText('Skończyło głosować: 1 z 3.')).toBeTruthy()
    const running = await before().json()
    answer = () => Response.json({ ...running, endedAt: '2026-12-27T10:00:00Z', titles: [{ movie: tile, choice: null, result: { yes: 0, maybe: 0, no: 3 } }] })
    await vi.advanceTimersByTimeAsync(3100)
    expect(await screen.findByText(pl.together.noWinner)).toBeTruthy()
    expect(screen.queryByText(pl.errors.unknown)).toBeNull()
    const last = reads
    await vi.advanceTimersByTimeAsync(10_000)
    expect(reads).toBe(last)
  } finally {
    vi.useRealTimers()
  }
})

test('usunięta z grupy osoba widzi tylko, że takiej grupy nie ma', async () => {
  serve({ user: admin, more: { 'POST /api/groups/read': () => Response.json({ error: { code: 'unknown_group' } }, { status: 404 }) } })
  open('/together/group#g-9')
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.unknown_group)
  expect(screen.getByRole('link', { name: pl.together.back }).getAttribute('href')).toBe('/together')
})

const suggested = {
  state: 'ready',
  here: [
    {
      movie: { ...tile, mediaId: 'm-20', title: 'Ostatni prom', serverCount: 1 },
      reason: { kind: 'because', up: true, feature: null, titles: [{ mediaId: 'm-1', title: 'Diuna', signal: 'rated', rating: 9 }], count: 1, watched: 1, season: null, seenSeason: null, links: [{ kind: 'director', key: '5', second: null, person: { personId: 5, name: 'Denis' } }, { kind: 'country', key: 'FR', second: null, person: null }] },
      parts: [
        { kind: 'mix', up: true, feature: { kind: 'mix', key: 'science_fiction', second: 'FR', person: null }, titles: [{ mediaId: 'm-1', title: 'Diuna', signal: 'rated', rating: 9 }], count: 4, watched: 4, season: null, seenSeason: null, links: [] },
        { kind: 'director', up: false, feature: { kind: 'director', key: '6', second: null, person: { personId: 6, name: 'Zły' } }, titles: [{ mediaId: 'm-3', title: 'Słaby', signal: 'rated', rating: 2 }], count: 1, watched: 0, season: null, seenSeason: null, links: [] },
      ],
    },
    { movie: { ...tile, mediaId: 's-20', type: 'series', title: 'Zamek' }, reason: { kind: 'season', up: true, feature: null, titles: [], count: 0, watched: 0, season: 4, seenSeason: 3, links: [] }, parts: [] },
  ],
  outside: [{ movie: { ...tile, mediaId: 'm-21', title: 'Pusty peron', serverCount: 0, best: null, onVod: false, ask: 'can' }, reason: { kind: 'next', up: true, feature: null, titles: [{ mediaId: 'm-1', title: 'Diuna', signal: 'watched', rating: null }], count: 0, watched: 0, season: null, seenSeason: null, links: [] }, parts: [] }],
  best: [], fresh: [],
}

test('podpowiedź ma powód, składniki, ukrycie z cofnięciem i prośbę', async () => {
  const marks: object[] = []
  serve({ user: { ...admin, isMainAdmin: false, managesServers: false, canModerate: false }, more: {
    'GET /api/suggestions': () => Response.json(suggested),
    'PUT /api/suggestions/marks': (body) => { marks.push(body); return new Response(null, { status: 204 }) },
  } })
  open('/suggestions')
  expect(await screen.findByText('Bo „Diuna” ma od Ciebie ocenę 9/10')).toBeTruthy()
  expect(screen.getByText('Czeka sezon 4, a sezon 3 masz obejrzany')).toBeTruthy()
  const outside = within(screen.getByRole('region', { name: pl.suggestions.outside }))
  expect(outside.getByText('Następna część po „Diuna”')).toBeTruthy()
  expect(outside.getByRole('link', { name: `${pl.requests.send}: Pusty peron` })).toBeTruthy()

  const why = screen.getByRole('button', { name: 'Dlaczego to? Ostatni prom' })
  expect(why.getAttribute('aria-expanded')).toBe('false')
  fireEvent.click(why)
  expect(screen.getByText('Łączy je: Denis i Francja.')).toBeTruthy()
  expect(screen.getByText(`Często oglądasz: ${pl.genres.science_fiction}, Francja (4 tytuły)`)).toBeTruthy()
  expect(screen.getByText('reżyseria: Zły, tak jak „Słaby”')).toBeTruthy()

  fireEvent.click(screen.getByRole('button', { name: 'Nie interesuje mnie: Ostatni prom' }))
  const undo = await screen.findByRole('button', { name: 'Cofnij ukrycie: Ostatni prom' })
  expect(screen.queryByText('Bo „Diuna” ma od Ciebie ocenę 9/10')).toBeNull()
  await waitFor(() => expect(document.activeElement).toBe(undo))
  fireEvent.click(undo)
  expect(await screen.findByText('Bo „Diuna” ma od Ciebie ocenę 9/10')).toBeTruthy()
  expect(marks).toEqual([{ mediaId: 'm-20', kind: 'no' }, { mediaId: 'm-20', kind: null }])
})

test('nowa osoba widzi ranking pod własną nazwą i może wskazać lubiane tytuły', async () => {
  let state = 'new'
  const marks: object[] = []
  serve({ user: admin, home: { ...home, sections: home.sections.slice(0, 1), suggestions: { state: 'new', items: [] } }, more: {
    'GET /api/suggestions': () => Response.json(state === 'new' ? { state, here: [], outside: [], best: [{ ...tile, mediaId: 'm-30', title: 'Najlepszy' }], fresh: [tile] } : suggested),
    'GET /api/suggestions/start': () => Response.json({ state: 'ready', page: 1, more: false, movies: [{ ...tile, mediaId: 'm-31', title: 'Znany' }], liked: [] }),
    'PUT /api/suggestions/marks': (body) => { marks.push(body); state = 'ready'; return new Response(null, { status: 204 }) },
  } })
  open('/')
  fireEvent.click(await screen.findByRole('link', { name: pl.home.suggestionsStart }))
  expect(await screen.findByText(pl.suggestions.new)).toBeTruthy()
  expect(within(screen.getByRole('region', { name: pl.suggestions.best })).getByText('Najlepszy')).toBeTruthy()
  expect(screen.queryByRole('region', { name: pl.suggestions.here })).toBeNull()
  const pick = await screen.findByRole('button', { name: /Znany/ })
  expect((screen.getByRole('button', { name: pl.suggestions.start.show }) as HTMLButtonElement).disabled).toBe(true)
  fireEvent.click(pick)
  await waitFor(() => expect(pick.getAttribute('aria-pressed')).toBe('true'))
  // Zaznaczenie widać chwilę przed końcem zapisu, a do końca przycisk jest wyłączony.
  await waitFor(() => expect((screen.getByRole('button', { name: pl.suggestions.start.show }) as HTMLButtonElement).disabled).toBe(false))
  fireEvent.click(screen.getByRole('button', { name: pl.suggestions.start.show }))
  expect(await screen.findByRole('region', { name: pl.suggestions.here })).toBeTruthy()
  expect(marks).toEqual([{ mediaId: 'm-31', kind: 'like' }])
})

test.each(skins.map((skin) => skin.id))('strona główna w skórce %s pokazuje podpowiedzi z powodem', async (skin) => {
  serve({ skin, user: admin, home: { ...home, suggestions: { state: 'ready', items: suggested.here } } })
  open('/')
  const row = within(await screen.findByRole('region', { name: pl.home.sections.suggestions }))
  expect(row.getByText('Ostatni prom')).toBeTruthy()
  expect(row.getByText('Bo „Diuna” ma od Ciebie ocenę 9/10')).toBeTruthy()
  expect(row.getByRole('link', { name: `Zobacz wszystkie: ${pl.home.sections.suggestions}` }).getAttribute('href')).toBe('/suggestions')
})

test('wyłączenie podpowiedzi uprzedza o usunięciu list', async () => {
  let choice = { enabled: true, hidden: [{ ...tile, mediaId: 'm-40', title: 'Niechciany' }], liked: [] as object[] }
  const ask = vi.fn((_: string) => true).mockReturnValueOnce(false)
  vi.stubGlobal('confirm', ask)
  serve({ user: admin, more: {
    'GET /api/suggestions/settings': () => Response.json(choice),
    'PUT /api/suggestions/settings': (body) => { choice = { enabled: body.enabled, hidden: [], liked: [] }; return new Response(null, { status: 204 }) },
    'GET /api/suggestions': () => Response.json({ state: 'off' }),
  } })
  open('/account')
  const box = await screen.findByRole('checkbox', { name: pl.suggestions.choice.enable })
  expect(screen.getByRole('button', { name: `${pl.suggestions.choice.show}: Niechciany`, hidden: true })).toBeTruthy()
  fireEvent.click(box)
  await waitFor(() => expect(ask).toHaveBeenCalledTimes(1))
  expect(choice.enabled).toBe(true)
  await waitFor(() => expect((box as HTMLInputElement).disabled).toBe(false))
  fireEvent.click(box)
  expect(await screen.findByText(pl.suggestions.choice.off)).toBeTruthy()
  expect(ask.mock.calls[0][0]).toContain('1 tytuł')
  cleanup()
  open('/suggestions')
  expect(await screen.findByText(pl.suggestions.offTitle)).toBeTruthy()
})

test('wyłączona kolejka MDBList: ostrzeżenie jest tylko przy polu, zanim ktoś ją włączy', async () => {
  serve({ user: admin, more: { 'GET /api/admin/mdblist': () => Response.json({ ...mdblist, enabled: true, queueLimit: 0 }) } })
  open('/settings/integrations')
  await screen.findByRole('heading', { name: new RegExp(pl.mdblist.title) })
  expect(screen.queryByText(new RegExp(`^${pl.mdblist.queueOn.slice(0, 40)}`))).toBeNull()
  const rule = screen.getByText(new RegExp(`^${pl.mdblist.queueRule.slice(0, 40)}`))
  expect(within(rule).getByRole('link', { name: pl.mdblist.queueLink, hidden: true }).getAttribute('href')).toBe('https://docs.mdblist.com/docs/api_usage.html')
})

const netflix = { service: 'netflix', name: 'Netflix', logoUrl: '/api/logos/netflix' }
/** Najbliższa data w śledzonych: jeden rodzaj i jeden kraj. */
const nextDate = { kind: 'cinema', country: 'PL', season: 0, day: '2031-03-05', first: 0, last: 0, count: 1, source: 'tmdb' }
const premiere = { mediaId: 'm-1', role: 'premiere', kinds: ['cinema'], places: ['PL'], missing: [] as string[], season: 0, day: '2031-03-05', first: 0, last: 0, count: 1, here: 0, source: 'tmdb', services: [] as object[], subscribed: false, tracked: false }
const dated = { mediaId: 'm-1', type: 'movie', title: 'Diuna', year: 2031, coverUrl: null, countries: ['US'], genres: ['Sci-Fi'], genreKeys: ['science_fiction'], mine: false }
const month = {
  today: '2031-03-10', countries: ['PL'], tmdb: true, subscriptions: false, more: false,
  entries: [
    premiere, { ...premiere, kinds: ['digital'], places: ['world'], missing: ['PL'], day: '2031-03-20', services: [netflix] },
    { ...premiere, mediaId: 's-1', role: 'episode', kinds: ['air'], places: [], season: 2, day: '2031-03-10', first: 3, last: 5, count: 3, here: 2, source: 'tvdb', tracked: true },
    { ...premiere, mediaId: 'm-5', day: '2031-02-26' },
  ],
  undated: [{ mediaId: 'm-6', kind: 'release', month: null, year: 2031, source: 'portal', tracked: false }],
  titles: [dated, { ...dated, mediaId: 's-1', type: 'series', title: 'Seans', countries: ['PL'], genres: ['Dramat'], genreKeys: ['drama'], mine: true }, { ...dated, mediaId: 'm-5', title: 'Lutowy' }, { ...dated, mediaId: 'm-6', title: 'Kiedyś' }],
}

test('kalendarz ma miesiąc i listę, a filtry są w adresie', async () => {
  const mock = serve({ user: admin, more: { 'GET /api/calendar': () => Response.json(month) } })
  open('/calendar?month=2031-03')
  const table = await screen.findByRole('table')
  await waitFor(() => expect(mock.mock.calls.map(([path]) => path)).toContain('/api/calendar?from=2031-02-24&to=2031-04-06&lang=pl'))
  // Tydzień z przełomu miesięcy pokazuje też koniec lutego.
  expect(within(table).getAllByRole('link').map((link) => link.textContent)).toEqual(['Lutowy', 'Diuna', 'Seans', 'Diuna'])
  expect(within(table).getByText('sezon 2, odcinki 3–5')).toBeTruthy()
  expect(within(table).getByText('Masz 2 z 3')).toBeTruthy()
  // Platforma w kratce jest słowem, bo logo by się nie zmieściło.
  expect(within(table).getByText(/Netflix$/)).toBeTruthy()

  fireEvent.click(screen.getByRole('button', { name: pl.calendar.views.list }))
  expect(screen.queryByRole('table')).toBeNull()
  expect(screen.getByText('Film · w kinach · Polska · źródło: TMDB')).toBeTruthy()
  expect(screen.getByText('Film · na VOD · świat, bez polskiej daty · źródło: TMDB')).toBeTruthy()
  expect(screen.queryByText('Lutowy')).toBeNull()
  // Sam rok nie dostaje dnia.
  expect(screen.getByText('2031 · Rodzaj nieznany · wpisane w portalu')).toBeTruthy()
  expect(screen.getByRole('link', { name: 'TheTVDB.com' })).toBeTruthy()

  const names = () => screen.queryAllByRole('link', { name: /^(Diuna|Seans)$/ }).map((link) => link.textContent)
  const show = (choice: keyof typeof pl.calendar.show) => fireEvent.click(screen.getByRole('button', { name: pl.calendar.show[choice] }))
  show('tracked')
  expect(names()).toEqual(['Seans'])
  show('cinema')
  expect(names()).toEqual(['Diuna'])
  show('netflix')
  expect(names()).toEqual(['Diuna'])
  // Serial bez znanej platformy też gdzieś musi być.
  show('platforms')
  expect(names()).toEqual(['Seans'])
  show('all')
  fireEvent.change(screen.getByLabelText(pl.calendar.place), { target: { value: 'PL' } })
  expect(names()).toEqual(['Diuna', 'Seans'])
  fireEvent.change(screen.getByLabelText(pl.calendar.place), { target: { value: '' } })
  fireEvent.change(screen.getByLabelText(pl.calendar.kind), { target: { value: 'tv' } })
  expect(screen.getByText(pl.calendar.nothingFiltered)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.filters.clear }))
  expect(screen.getAllByRole('link', { name: 'Diuna' })).toHaveLength(2)
})

test('w dniu widać pięć tytułów tylko ze świata, a resztę po kliknięciu', async () => {
  const world = Array.from({ length: 7 }, (_, index) => ({ ...premiere, mediaId: `w-${index}`, places: ['world'], missing: ['DE', 'PL'], worldOnly: true }))
  serve({ user: admin, more: { 'GET /api/calendar': () => Response.json({ ...month, undated: [], entries: [premiere, ...world], titles: [dated, ...world.map(({ mediaId }, index) => ({ ...dated, mediaId, title: `Obcy ${index}` }))] }) } })
  open('/calendar?month=2031-03&view=list')
  const names = () => screen.getAllByRole('link', { name: /^(Diuna|Obcy \d)$/ }).map((link) => link.textContent)
  await screen.findByRole('link', { name: 'Diuna' })
  expect(names()).toEqual(['Diuna', 'Obcy 0', 'Obcy 1', 'Obcy 2', 'Obcy 3', 'Obcy 4'])
  expect(screen.getAllByText('Film · w kinach · świat, bez daty dla: Niemcy i Polska · źródło: TMDB')).toHaveLength(5)
  fireEvent.click(screen.getByRole('button', { name: /^Pokaż jeszcze 2 ze świata/ }))
  expect(names()).toHaveLength(8)
  fireEvent.click(screen.getByRole('button', { name: new RegExp(`^${pl.calendar.lessWorld}`) }))
  expect(names()).toHaveLength(6)
  fireEvent.change(screen.getByLabelText(pl.calendar.place), { target: { value: 'world' } })
  expect(names()).toHaveLength(7)
  expect(screen.queryByRole('button', { name: /ze świata/ })).toBeNull()
})

test('link do widoku kalendarza otwiera ten sam widok i filtry', async () => {
  serve({ user: admin, more: { 'GET /api/calendar': () => Response.json(month) } })
  open('/calendar?month=2031-03&view=list&mine=true&genre=drama')
  expect(await screen.findByRole('link', { name: 'Seans' })).toBeTruthy()
  expect(screen.queryByRole('link', { name: 'Diuna' })).toBeNull()
  expect(screen.getByRole('button', { name: pl.calendar.show.here }).getAttribute('aria-pressed')).toBe('true')
  expect(screen.getByRole('heading', { name: 'marzec 2031' })).toBeTruthy()
})

test('kalendarz zaczyna od najbliższych 30 dni, a późniejsze wydania są tylko pod własnym przyciskiem', async () => {
  const now = new Date()
  const today = [now.getFullYear(), now.getMonth() + 1, now.getDate()].map((part) => String(part).padStart(2, '0')).join('-')
  const later = { ...premiere, mediaId: 'm-5', role: 'later', kinds: ['digital'], day: addDays(today, 40) }
  const mock = serve({ user: admin, more: { 'GET /api/calendar': () => Response.json({ ...month, today, subscriptions: true, entries: [
    { ...premiere, day: today, places: ['PL', 'world'], subscribed: true, services: [netflix] },
    { ...premiere, mediaId: 's-1', kinds: ['air'], places: [], season: 1, first: 1, last: 1, day: addDays(today, 3) },
    { ...later, day: addDays(today, 5) },
  ] }) } })
  open('/calendar')
  expect(await screen.findByRole('heading', { name: 'Najbliższe 30 dni' })).toBeTruthy()
  await waitFor(() => expect(mock.mock.calls.map(([path]) => path)).toContain(`/api/calendar?from=${today}&to=${addDays(today, 30)}&lang=pl`))
  expect(await screen.findByText('Film · w kinach · świat i Polska · źródło: TMDB')).toBeTruthy()
  expect(screen.getByText('Serial · sezon 1, odcinek 1 · nowy serial · źródło: TMDB')).toBeTruthy()
  expect(screen.getByRole('img', { name: 'Netflix' })).toBeTruthy()
  expect(screen.queryByRole('link', { name: 'Lutowy' })).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: pl.calendar.show.later }))
  expect(screen.getByRole('link', { name: 'Lutowy' })).toBeTruthy()
  expect(screen.getByText('Film · późniejsze wydanie · na VOD · Polska · źródło: TMDB')).toBeTruthy()
  // Moje platformy: jedna premiera, a przy drugiej nie wiadomo, gdzie będzie.
  fireEvent.click(screen.getByRole('button', { name: pl.calendar.show.mine }))
  expect(screen.getByRole('link', { name: 'Diuna' })).toBeTruthy()
  expect(screen.queryByRole('link', { name: 'Seans' })).toBeNull()
  expect(screen.getByText(/^Przy 1 premierze nie znamy platformy/)).toBeTruthy()
})

test('dni i miesiące liczą się tak samo przy zmianie czasu i na przełomie roku', () => {
  expect(addDays('2032-03-28', 1)).toBe('2032-03-29')
  expect(addDays('2031-12-31', 1)).toBe('2032-01-01')
  expect([addMonths('2031-12', 1), addMonths('2031-01', -1)]).toEqual(['2032-01', '2030-12'])
  for (const start of ['2031-01', '2032-02', '2032-03', '2032-10']) {
    const days = weeksOf(start).flat()
    expect(new Set(days).size).toBe(days.length)
    expect([days.length % 7, new Date(`${days[0]}T00:00:00Z`).getUTCDay(), days.includes(`${start}-01`)]).toEqual([0, 1, true])
  }
})

test('śledzenie włącza jedno kliknięcie, a potem można zmienić wybór i przestać', async () => {
  let tracks: object[] = []
  const mock = serve({ user: admin, more: {
    'POST /api/tracking/of': () => Response.json({ tracks, byCollection: false, worth: false }),
    'PUT /api/tracking': (body) => { tracks = [{ season: 0, choice: { kinds: body.kinds ?? ['cinema', 'digital', 'tv'], server: body.server ?? true, whole: false } }]; return new Response(null, { status: 204 }) },
    'POST /api/tracking/stop': () => { tracks = []; return new Response(null, { status: 204 }) },
  } })
  open('/movies/m-1')
  fireEvent.click(await screen.findByRole('button', { name: `${pl.tracking.start}: Diuna` }))
  fireEvent.click(await screen.findByRole('button', { name: pl.tracking.on }))
  expect((screen.getByRole('checkbox', { name: pl.tracking.server }) as HTMLInputElement).checked).toBe(true)
  fireEvent.click(screen.getByRole('checkbox', { name: pl.tracking.kinds.cinema }))
  fireEvent.click(screen.getByRole('button', { name: pl.tracking.save }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/tracking')).toEqual([{ mediaId: 'm-1' }, { mediaId: 'm-1', kinds: ['digital', 'tv'], server: true, whole: false, subscribed: false }]))
  await waitFor(() => expect(screen.queryByRole('checkbox', { name: pl.tracking.server })).toBeNull())
  fireEvent.click(screen.getByRole('button', { name: pl.tracking.on }))
  fireEvent.click(screen.getByRole('button', { name: `${pl.tracking.stop}: Diuna` }))
  expect(await screen.findByRole('button', { name: `${pl.tracking.start}: Diuna` })).toBeTruthy()
})

test('lista śledzonych ma najbliższą datę, propozycje i adres kalendarza widoczny raz', async () => {
  let link: object | null = null
  const choice = { kinds: ['air'], server: true, whole: true }
  const row = { mediaId: 's-1', season: 2, collectionId: null, choice, title: { ...dated, mediaId: 's-1', type: 'series', title: 'Seans' }, name: null, next: { ...nextDate, kind: 'air', country: null, season: 2, first: 3, last: 3, source: 'tvdb', title: null }, someday: null }
  const list = () => Response.json({ today: '2031-03-01', tracks: [row, { ...row, mediaId: null, season: 0, collectionId: 7, title: null, name: 'Diuny', next: null, someday: { year: 2032, month: null }, choice: { ...choice, kinds: ['cinema'] } }], worth: [{ ...dated, mediaId: 's-2', type: 'series', title: 'Zamek' }], defaults: choice, link, isLocal: true })
  const mock = serve({ user: admin, more: {
    'GET /api/tracking': list,
    'PUT /api/tracking': () => new Response(null, { status: 204 }),
    'POST /api/tracking/link': () => { link = { since: '2031-03-01T10:00:00Z' }; return Response.json({ url: 'http://portal.test/api/calendar/feed/tajne.ics' }) },
    'DELETE /api/tracking/link': () => { link = null; return new Response(null, { status: 204 }) },
  } })
  open('/tracked')
  expect(await screen.findByText(/5 mar 2031 · sezon 2, odcinek 3 · źródło: TVDB/)).toBeTruthy()
  expect(screen.getByText(/emisja odcinków i pojawienie się na serwerze · całe sezony/)).toBeTruthy()
  expect(screen.getByRole('link', { name: 'Diuny' }).getAttribute('href')).toBe('/collections/7')
  expect(screen.getByText(/2032$/)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: `${pl.tracking.start}: Zamek` }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/tracking')).toEqual([{ mediaId: 's-2' }]))
  expect(screen.getByText(pl.calendar.link.local)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.calendar.link.make }))
  expect(await screen.findByText('http://portal.test/api/calendar/feed/tajne.ics')).toBeTruthy()
  fireEvent.click(await screen.findByRole('button', { name: pl.calendar.link.revoke }))
  await waitFor(() => expect(screen.queryByText(/tajne/)).toBeNull())
  expect(screen.getByRole('button', { name: pl.calendar.link.make })).toBeTruthy()
})

test('powiadomienia o śledzonych mówią, co, gdzie i kiedy', async () => {
  const item = { requestId: null, mediaId: 's-1', title: 'Seans', year: null, seasons: [], reason: null, season: 2, first: 1, last: 4, count: 4, premiere: null, day: null, oldDay: null }
  const notice = { batch: 'b-1', kind: 'tracked_here', createdAt: new Date().toISOString(), unread: false, happenedAt: null, amount: null, servers: [], count: 1, items: [item] }
  serve({ user: admin, more: { 'GET /api/notices': () => Response.json([
    notice,
    { ...notice, batch: 'b-2', kind: 'premiere', items: [{ ...item, title: 'Całość', first: null, last: null, premiere: 'air', day: '2031-03-05' }, { ...item, title: 'Diuna', season: null, premiere: 'cinema', day: '2031-03-06' }] },
    { ...notice, batch: 'b-3', kind: 'date_moved', items: [{ ...item, title: 'Później', season: null, count: 2, premiere: 'digital', day: '2031-04-02', oldDay: '2031-03-02' }] },
  ]) } })
  open('/notices')
  expect((await screen.findByText('Seans')).closest('li')!.textContent).toBe('Seans, sezon 2, odcinki 1–4')
  expect(screen.getByText('Całość').closest('li')!.textContent).toBe('Całość, cały sezon 2, 5 mar 2031')
  expect(screen.getByText('Diuna').closest('li')!.textContent).toBe('Diuna, w kinach, 6 mar 2031')
  expect(screen.getByText('Później').closest('li')!.textContent).toBe('Później, na VOD, 2 kwi 2031 (było 2 mar 2031), i jeszcze 1')
})

test('strona główna ma krótki wiersz „W tym tygodniu”', async () => {
  serve({ user: admin, home: { ...home, sections: [...home.sections, { id: 'thisWeek', items: [{ movie: { ...tile, mediaId: 'm-30', title: 'Tygodniowy' }, addedAt: null, episodes: null, premiere: { ...premiere, mediaId: 'm-30' } }] }] } })
  open('/')
  const row = within(await screen.findByRole('region', { name: pl.home.sections.thisWeek }))
  expect(row.getByText('5 mar 2031 · w kinach · Polska')).toBeTruthy()
})

test('subskrypcje: wybór, odmiany, serwis, którego już nie ma, i kto to widzi', async () => {
  const many = Array.from({ length: 14 }, (_, index) => ({ service: `s${index}`, name: `Serwis ${index}`, logoUrl: null, names: [`Serwis ${index}`], titles: 20 - index }))
  const state = { ...ownSubscriptions, services: [{ ...netflix, names: ['Netflix', 'Netflix Standard with Ads'], titles: 90 }, ...many], own: ['s13'], gone: [{ service: 'dawny', name: 'Dawny' }] }
  const mock = serve({ user: viewer, more: { 'GET /api/account/subscriptions': () => Response.json(state) } })
  open('/account')
  const list = within(await screen.findByRole('group', { name: pl.subscriptions.choose }))
  // Najczęstsze i zaznaczony rzadki. Reszta po rozwinięciu albo przez wyszukanie.
  expect(list.getAllByRole('checkbox')).toHaveLength(14)
  expect(list.getByText('Także: Netflix Standard with Ads')).toBeTruthy()
  expect((list.getByRole('checkbox', { name: 'Serwis 13' }) as HTMLInputElement).checked).toBe(true)
  fireEvent.change(screen.getByLabelText(pl.subscriptions.find), { target: { value: 'serwis 12' } })
  expect(list.getAllByRole('checkbox').map((box) => box.closest('label')!.textContent)).toEqual(['Serwis 12', 'Dawny'])
  fireEvent.change(screen.getByLabelText(pl.subscriptions.find), { target: { value: '' } })
  fireEvent.click(list.getByRole('checkbox', { name: 'Netflix' }))
  expect(await screen.findByText(pl.subscriptions.saved)).toBeTruthy()
  fireEvent.click(list.getByRole('checkbox', { name: 'Dawny' }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/account/subscriptions')).toEqual([{ service: 'netflix', subscribed: true }, { service: 'dawny', subscribed: false }]))
  const seen = screen.getByLabelText(pl.subscriptions.visibility) as HTMLSelectElement
  expect(seen.value).toBe('me')
  await waitFor(() => expect(seen.disabled).toBe(false))
  fireEvent.change(seen, { target: { value: 'friends' } })
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/account/subscriptions/settings')).toEqual([{ visibility: 'friends' }]))
})

test('filtr „W moich subskrypcjach” bez subskrypcji prowadzi do ich wyboru', async () => {
  let subscriptions = false
  const mock = serve({ user: viewer, more: { 'GET /api/movies/filters': () => Response.json({ genres: [], countries: [], years: [], rating: false, runtime: false, state: false, hdr: false, vod: true, types: null, resolutions: [], audio: [], subtitles: [], libraries: [], subscriptions }) } })
  open('/movies')
  expect((await screen.findByRole('link', { name: pl.subscriptions.first })).getAttribute('href')).toBe('/account#subscriptions')
  expect(screen.queryByRole('checkbox', { name: pl.filters.subscribed })).toBeNull()
  cleanup()
  subscriptions = true
  open('/movies')
  fireEvent.click(await screen.findByRole('checkbox', { name: pl.filters.subscribed }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path.startsWith('/api/movies?') && path.includes('subscribed=true'))).toBe(true))
  // Oba miejsca naraz to „lub”, więc osobnego pola „Mogę obejrzeć” nie ma.
  fireEvent.click(screen.getByRole('checkbox', { name: pl.filters.available }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path.startsWith('/api/movies?') && path.includes('subscribed=true') && path.includes('available=true'))).toBe(true))
  expect(screen.queryByRole('checkbox', { name: pl.filters.watchable })).toBeNull()
})

test('wersja jest na dole strony tylko po zalogowaniu', async () => {
  serve({ user: viewer })
  open('/movies')
  expect((await screen.findByRole('contentinfo')).textContent).toContain(`Filmodex ${current.version}`)
  cleanup()
  serve({ user: null })
  open('/')
  await screen.findByRole('button', { name: pl.login.submit })
  expect(screen.getByRole('contentinfo').textContent).not.toContain(current.version)
})

test('przeglądanie jest bez zapowiedzi, a szukanie zawsze je znajduje', async () => {
  const mock = serve({ user: viewer })
  open('/movies')
  const box = async () => (await screen.findByRole<HTMLInputElement>('checkbox', { name: pl.filters.withAnnouncements }))
  expect((await box()).checked).toBe(false)
  await listed(mock, 'page=1&type=movie&announcements=hide')
  fireEvent.click(await box())
  await listed(mock, 'page=1&announcements=show&type=movie')
  expect(chips()).toEqual([`${pl.filters.withAnnouncements} ✕`, pl.filters.clear])
  fireEvent.click(await box())
  await listed(mock, 'page=1&type=movie&announcements=hide')
  cleanup()
  open('/search?q=diuna')
  expect((await box()).checked).toBe(true)
  await listed(mock, 'page=1&q=diuna&type=all')
  fireEvent.click(await box())
  await listed(mock, 'page=1&q=diuna&announcements=hide&type=all')
})

test('strona filmu pokazuje resztę serii, także zapowiedzi', async () => {
  const other = { year: 2030, watched: false, movie: null, tmdbId: 3 }
  serve({ user: viewer, more: {
    'GET /api/movies/m-1': () => Response.json({ ...movie, collection: { collectionId: 7, name: 'Diuny' } }),
    'GET /api/collections/7': () => Response.json({ name: 'Diuny', parts: [{ ...other, title: 'Diuna', state: 'here', movie }, { ...other, title: 'Diuna 3', state: 'announced', released: '2030-01-01' }] }),
  } })
  open('/movies/m-1')
  const row = await screen.findByRole('region', { name: new RegExp(pl.movie.sameCollection) })
  expect(within(row).getAllByRole('listitem')).toHaveLength(1)
  expect(within(row).getByText('Diuna 3')).toBeTruthy()
})

test('kto ma kilka serwerów, wybiera, które sprawdzić', async () => {
  let servers = [{ value: 's-1', name: 'Salon' }]
  const mock = serve({ user: viewer, more: { 'GET /api/movies/filters': () => Response.json({ genres: [], countries: [], years: [], rating: false, runtime: false, state: false, hdr: false, vod: true, types: null, resolutions: [], audio: [], subtitles: [], libraries: [], servers, subscriptions: true }) } })
  const last = () => new URLSearchParams(mock.mock.calls.map(([path]) => path).filter((path) => path.startsWith('/api/movies?')).at(-1)!.split('?')[1])
  open('/movies')
  await screen.findByRole('checkbox', { name: pl.filters.available })
  expect(screen.queryByText(pl.filters.allServers)).toBeNull()
  cleanup()
  servers = [...servers, { value: 's-2', name: 'Domek' }]
  open('/movies')
  fireEvent.click(await screen.findByRole('button', { name: new RegExp(`^${pl.filters.server}`) }))
  fireEvent.click(await screen.findByRole('checkbox', { name: /Domek/ }))
  await waitFor(() => expect([last().get('available'), last().getAll('server')]).toEqual(['true', ['s-2']]))
  // Odznaczenie całego filtra usuwa też wybór serwera.
  fireEvent.click(screen.getByRole('checkbox', { name: pl.filters.available }))
  await waitFor(() => expect([last().get('available'), last().getAll('server')]).toEqual([null, []]))
})

test('własny serwis jest podpisany na kafelku i na stronie tytułu', async () => {
  serve({
    user: viewer,
    movies: { total: 1, page: 1, pageSize: 48, movies: [{ ...tile, best: null, serverCount: 0, onVod: true, subscribed: { services: [netflix, { ...netflix, service: 'max', name: 'HBO Max' }], count: 3 } }] },
    more: { 'GET /api/movies/m-1': () => Response.json({ ...movie, vod: { status: 'available', country: 'PL', checkedAt: null, link: null, offers: [{ kind: 'flatrate', services: [{ ...netflix, own: true }, { name: 'Inny', logoUrl: null, own: false }] }] } }) },
  })
  open('/movies')
  expect(await screen.findByText('W subskrypcji: Netflix, HBO Max i jeszcze 1')).toBeTruthy()
  cleanup()
  open('/movies/m-1')
  expect((await screen.findByRole('img', { name: 'Netflix' })).closest('li')!.textContent).toContain(pl.subscriptions.own)
  expect(screen.getByText('Inny').closest('li')!.textContent).toBe('Inny')
})

test('cudze subskrypcje widać przy nazwie tylko wtedy, gdy serwer je poda', async () => {
  const friend = (personId: string, name: string) => ({ personId, name, shares: false })
  const mock = serve({ user: viewer, more: {
    'GET /api/together': () => Response.json({ people: { name: 'Szef', findable: false, codes: 0, friends: [friend('p-7', 'Ala'), friend('p-8', 'Jan')], received: [], sent: [], blocked: [] }, groups: [], invitations: [] }),
    'POST /api/subscriptions': () => Response.json({ subscriptions: [{ personId: 'p-7', services: [netflix] }] }),
  } })
  open('/together')
  const logos = await screen.findByRole('list', { name: pl.subscriptions.has })
  expect(logos.closest('section')!.textContent).toContain('Ala')
  expect(screen.getAllByRole('list', { name: pl.subscriptions.has })).toHaveLength(1)
  expect(sentTo(mock, 'POST', '/api/subscriptions')).toEqual([{ people: ['p-7', 'p-8'] }])
})

test('ustawienia premier pokazują koszt, zanim ktoś je zapisze', async () => {
  const mock = serve({ user: admin, more: { 'POST /api/admin/premieres/cost': () => Response.json({ searches: 21, refreshes: 90, perCountry: 5, titles: 490 }) } })
  open('/settings/integrations')
  const card = (await screen.findByRole('heading', { name: pl.premieres.title })).closest('section, article, div')!.parentElement!
  expect(within(card as HTMLElement).getByText(/11 o listy premier i 90/)).toBeTruthy()
  fireEvent.change(within(card as HTMLElement).getByLabelText(pl.premieres.months), { target: { value: '12' } })
  expect(await screen.findByText(/21 o listy premier i 90/)).toBeTruthy()
  expect(sentTo(mock, 'PUT', '/api/admin/premieres')).toEqual([])
  fireEvent.click(screen.getByRole('button', { name: pl.premieres.save }))
  expect(await screen.findByText(pl.premieres.saved)).toBeTruthy()
  expect(sentTo(mock, 'PUT', '/api/admin/premieres')).toEqual([{ enabled: true, countries: [], months: 12, movieLimit: 40, seriesLimit: 30, platforms: ['netflix'] }])
})

const ownList = {
  listId: 'l-1', name: 'Na jesień', description: 'Opis', visibility: 'me', isMine: true, author: { personId: 'u-9', name: 'Szef' }, saved: false,
  changedAt: '2026-12-26T10:00:00Z', hidden: null as object | null, titles: 2, saves: 0, covers: [] as string[],
}
const inList = (list: object, more: object = {}) => ({
  list, total: 2, page: 1, pageSize: 48,
  titles: [{ place: 1, note: 'Na mróz', movie: tile }, { place: 2, note: null, movie: { ...tile, mediaId: 'm-2', title: 'Obcy', serverCount: 0, best: null, ask: 'can', seen: 'watched' } }], ...more,
})
const listParts = { 'POST /api/lists/filters': () => Response.json({ genres: [{ key: 'horror', name: 'Horror', count: 1 }], countries: [], years: [2021], rating: false, runtime: false, state: false, resolutions: [], hdr: false, vod: false, audio: [], subtitles: [], libraries: [] }) }
const done = () => new Response(null, { status: 204 })

test('własna lista: kolejność klawiaturą i numerem, a przed pierwszym pokazaniem pytanie o nazwę', async () => {
  const ask = vi.fn(() => false)
  vi.stubGlobal('confirm', ask)
  const mock = serve({ user: admin, more: { ...listParts, 'POST /api/lists/read': () => Response.json(inList(ownList)), 'PUT /api/lists/order': done, 'PUT /api/lists/note': done, 'PUT /api/lists': done, 'PUT /api/lists/titles': done } })
  open('/list#l-1')
  expect(await screen.findByRole('heading', { name: 'Na jesień' })).toBeTruthy()
  expect(screen.getByText(pl.lists.seenBy.me)).toBeTruthy()
  expect(screen.getByText('Na mróz')).toBeTruthy()
  // Numer listy tylko w treści, nie w adresie.
  expect(mock.mock.calls.some(([path]) => path.includes('l-1'))).toBe(false)
  fireEvent.click(screen.getByRole('button', { name: 'Niżej: Diuna' }))
  expect(await screen.findByText('Diuna: miejsce 2.')).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: 'Miejsce i notatka: Obcy' }))
  fireEvent.change(screen.getByLabelText('Miejsce (od 1 do 2)'), { target: { value: '1' } })
  fireEvent.change(screen.getByLabelText(pl.lists.note), { target: { value: 'Koniecznie' } })
  fireEvent.click(screen.getByRole('button', { name: pl.lists.saveChanges }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/lists/order')).toEqual([{ listId: 'l-1', mediaId: 'm-1', place: 2 }, { listId: 'l-1', mediaId: 'm-2', place: 1 }]))
  expect(sentTo(mock, 'PUT', '/api/lists/note')).toEqual([{ listId: 'l-1', mediaId: 'm-2', note: 'Koniecznie' }])

  fireEvent.click(screen.getByRole('button', { name: pl.lists.edit }))
  fireEvent.change(screen.getByLabelText(pl.lists.visibility), { target: { value: 'everyone' } })
  fireEvent.click(screen.getByRole('button', { name: pl.lists.saveChanges }))
  await waitFor(() => expect(ask).toHaveBeenCalledWith(expect.stringContaining('„Szef”')))
  expect(sentTo(mock, 'PUT', '/api/lists')).toEqual([])
  ask.mockReturnValue(true)
  fireEvent.click(screen.getByRole('button', { name: pl.lists.saveChanges }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/lists')).toEqual([{ listId: 'l-1', name: 'Na jesień', description: 'Opis', visibility: 'everyone' }]))
})

test('cudza lista: zapis, zgłoszenie dwoma kliknięciami, filtr zostawia numer, a głosowanie dostaje tytuły', async () => {
  const other = { ...ownList, isMine: false, visibility: 'everyone', author: { personId: 'u-2', name: 'Ola' }, saves: 3 }
  const mock = serve({ user: admin, more: { ...listParts, 'POST /api/lists/read': () => Response.json(inList(other)), 'PUT /api/lists/saved': done, 'POST /api/lists/report': done, 'POST /api/lists/track': () => Response.json({ added: 2, isFull: true }),
    'GET /api/together': () => Response.json({ people: { friends: [] }, groups: [{ groupId: 'g-1', name: 'Piątek', isOwner: true, people: 2, voting: false }, { groupId: 'g-2', name: 'Zajęta', isOwner: true, people: 2, voting: true }], invitations: [] }) } })
  open('/list#l-1')
  expect(await screen.findByText('Autor: Ola')).toBeTruthy()
  expect(screen.getByText('zapisana 3 razy')).toBeTruthy()
  expect(screen.queryByRole('button', { name: pl.lists.edit })).toBeNull()
  expect(screen.queryByRole('button', { name: 'Niżej: Diuna' })).toBeNull()
  expect(screen.getByText(pl.mine.watched)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.lists.save }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/lists/saved')).toEqual([{ listId: 'l-1', saved: true }]))
  fireEvent.click(screen.getByRole('button', { name: pl.lists.track }))
  expect(await screen.findByText(/Śledzisz 2 nowe tytuły.*nie zmieściła/)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.lists.report }))
  fireEvent.click(screen.getByRole('button', { name: pl.lists.reasons.spam }))
  expect(await screen.findByText(pl.lists.reported)).toBeTruthy()
  expect(sentTo(mock, 'POST', '/api/lists/report')).toEqual([{ listId: 'l-1', reason: 'spam' }])
  fireEvent.click(screen.getByRole('checkbox', { name: pl.filters.available }))
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path.startsWith('/api/lists/read') && path.includes('available=true'))).toBe(true))
  expect(screen.getByText('Autor: Ola')).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: pl.lists.vote }))
  expect((await screen.findByRole('link', { name: 'Piątek' })).getAttribute('href')).toBe('/together/group#g-1')
  expect(screen.queryByRole('link', { name: 'Zajęta' })).toBeNull()
})

test('lista ukryta albo cudza mówi to samo, co nieistniejąca', async () => {
  serve({ user: admin, more: { ...listParts, 'POST /api/lists/read': () => Response.json({ error: { code: 'unknown_list' } }, { status: 404 }) } })
  open('/list#l-1')
  expect((await screen.findByRole('alert')).textContent).toBe(pl.errors.unknown_list)
})

test('tytuł dodaje się do list z katalogu i ze strony tytułu, także do nowej', async () => {
  let lists = [{ listId: 'l-1', name: 'Na jesień', visibility: 'friends', has: false }]
  const mock = serve({ user: admin, more: {
    'POST /api/lists/of': () => Response.json({ lists }),
    'PUT /api/lists/titles': (body: { listed: boolean }) => { lists = [{ ...lists[0], has: body.listed }]; return done() },
    'POST /api/lists': () => { lists = [...lists, { listId: 'l-2', name: 'Nowa', visibility: 'me', has: true }]; return Response.json({ listId: 'l-2' }) },
  } })
  open('/movies')
  fireEvent.click(await screen.findByRole('button', { name: 'Dodaj do listy: Diuna' }))
  const box = within(await screen.findByRole('dialog', { name: 'Dodaj do listy: Diuna' }))
  fireEvent.click(await box.findByRole('checkbox', { name: 'Na jesień' }))
  await waitFor(() => expect((box.getByRole('checkbox', { name: 'Na jesień' }) as HTMLInputElement).checked).toBe(true))
  fireEvent.change(box.getByLabelText(new RegExp(pl.lists.newName)), { target: { value: 'Nowa' } })
  fireEvent.click(box.getByRole('button', { name: pl.lists.createWith }))
  expect(await box.findByRole('checkbox', { name: 'Nowa' })).toBeTruthy()
  expect(sentTo(mock, 'POST', '/api/lists')).toEqual([{ name: 'Nowa', mediaId: 'm-1' }])
})

test('moderator ukrywa zgłoszoną listę z powodem i nie wie, kto zgłosił', async () => {
  const mock = serve({ user: admin, more: {
    'GET /api/admin/lists': () => Response.json({ lists: [{ list: { ...ownList, isMine: false, visibility: 'everyone' }, reports: [{ reason: 'personal', count: 2 }], changed: false }] }),
    'PUT /api/admin/lists': done,
  } })
  open('/moderation')
  const part = within((await screen.findByText(pl.lists.queue.title)).closest('section')!)
  expect(await part.findByText(`Zgłoszenia: ${pl.lists.reasons.personal} (2)`)).toBeTruthy()
  fireEvent.change(part.getByLabelText(new RegExp(pl.lists.queue.reason)), { target: { value: 'Adres osoby' } })
  fireEvent.click(part.getByRole('button', { name: pl.lists.queue.hide }))
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/admin/lists')).toEqual([{ listId: 'l-1', hide: 'text', reason: 'Adres osoby' }]))
})

test('statystyki mówią, czego portal nie wie, a wykres jest tabelą z liczbami', async () => {
  const counted = (value: unknown, count: number) => ({ value, count })
  const stats = {
    year: 2025, years: [2025, 2024], since: '2024-12-31', undated: { films: 1, episodes: 1 }, films: 2, series: 1, episodes: 2, minutes: 230, unknownLength: 2,
    periods: Array.from({ length: 12 }, (_, index) => ({ period: index + 1, films: index === 0 ? 2 : 0, episodes: 0, minutes: index === 0 ? 230 : 0 })),
    genres: [counted('horror', 2)], countries: [counted('PL', 1)], decades: [counted(2000, 2)], directors: [counted({ personId: 5, name: 'Denis' }, 2)], actors: [],
    ratings: { count: 1, average: 8, values: Array.from({ length: 10 }, (_, index) => counted(index + 1, index === 7 ? 1 : 0)), tmdb: { count: 1, mine: 8, other: 7.4 }, community: null },
    longest: { mediaId: 'm-1', title: 'Diuna', minutes: 155 }, first: { mediaId: 'm-1', title: 'Diuna', type: 'movie', at: '2025-01-01' }, last: null,
  }
  const mock = serve({ user: admin, more: { 'GET /api/stats': () => Response.json(stats) } })
  open('/stats?year=2025')
  expect(await screen.findByText(pl.stats.private)).toBeTruthy()
  expect(screen.getByText(/Najstarsza data w Twojej historii: 31 gru 2024/)).toBeTruthy()
  expect(screen.getByText(/^2 filmy lub odcinki są oznaczone bez daty/)).toBeTruthy()
  expect(screen.getByText('bez 2 pozycji o nieznanej długości')).toBeTruthy()
  const months = within(screen.getByRole('table', { name: new RegExp(pl.stats.byMonth) }))
  expect(within(months.getByRole('row', { name: /styczeń/ })).getAllByRole('cell').map((cell) => cell.textContent).slice(0, 2)).toEqual(['2', '0'])
  expect(screen.getByRole('link', { name: 'Denis' }).getAttribute('href')).toBe('/people/5')
  expect(screen.getByText('TMDB: 7,4, Ty: 8,0 (ten sam 1 tytuł)')).toBeTruthy()
  fireEvent.change(screen.getByLabelText(pl.stats.period), { target: { value: 'all' } })
  await waitFor(() => expect(mock.mock.calls.some(([path]) => path === '/api/stats?lang=pl&year=')).toBe(true))
})

test('filtr „nikt nie oglądał” zawsze mówi, na ilu kontach się opiera', () => {
  const t = i18n.getFixedT('pl')
  const filter: Filter = { match: 'all', items: [{ field: 'watched', op: 'is', values: ['nobody'] }] }
  expect(parse(JSON.stringify(filter))).toEqual(filter)
  expect(sentence(t, 'pl', filter, [])).toBe('Filmy i odcinki nieoglądane przez nikogo z połączonych kont')
  expect(t('files.watched.accounts', { server: 'Salon', count: 3, reporting: 2 })).toBe('Salon: 3 połączone konta, historię przysłało: 2.')
})

test('ocena społeczności jest pierwsza w rzędzie ocen i zmienia się razem z moją', async () => {
  let own: number | null = null
  serve({
    user: viewer,
    more: {
      'GET /api/movies/m-1': () => Response.json({ ...movie, rating: null }),
      'GET /api/movies/m-1/mine': () => Response.json({ ...mine, rating: own, community: own && { value: own, votes: 1 } }),
      'PUT /api/ratings': (body) => {
        own = body.value
        return new Response(null, { status: 204 })
      },
    },
  })
  open('/movies/m-1')
  const scale = await screen.findByRole('slider', { name: pl.rate.title })
  // Bez głosów i bez ocen z zewnątrz nie ma całego rzędu.
  expect(screen.queryByRole('region', { name: pl.ratings.title })).toBeNull()
  const row = async () => within(await screen.findByRole('region', { name: pl.ratings.title })).getAllByRole('listitem').map((item) => item.textContent!.replace(/\s/g, ' '))
  fireEvent.keyDown(scale, { key: '8' })
  fireEvent.keyDown(scale, { key: 'Enter' })
  expect(await row()).toEqual(['Społeczność portalu8,0/101 głos'])
  fireEvent.keyDown(scale, { key: '6' })
  fireEvent.keyDown(scale, { key: 'Enter' })
  await waitFor(async () => expect(await row()).toEqual(['Społeczność portalu6,0/101 głos']))
  fireEvent.click(await screen.findByRole('button', { name: `${pl.rate.undo}: Diuna` }))
  await waitFor(async () => expect(await row()).toEqual(['Społeczność portalu8,0/101 głos']))
  fireEvent.click(await screen.findByRole('button', { name: `${pl.rate.remove}: Diuna` }))
  await waitFor(() => expect(screen.queryByRole('region', { name: pl.ratings.title })).toBeNull())
})

test('ocena społeczności stoi przed ocenami z innych serwisów', async () => {
  serve({ ...rated(null), more: { 'GET /api/movies/m-1/ratings': () => Response.json({ ratings: outside, waiting: false }) } })
  open('/movies/m-1')
  const box = within(await screen.findByRole('region', { name: pl.ratings.title }))
  await box.findByText('IMDb')
  await box.findByText('Społeczność portalu')
  expect(box.getAllByRole('listitem').map((item) => item.textContent!.match(/^\D+/)![0]).slice(0, 3)).toEqual(['Społeczność portalu', 'Jellyfin', 'IMDb'])
})

const rated = (rating: number | null, more = {}) => ({ user: viewer, mine: { rating, community: { value: 7.5, votes: 2 }, ...more } })
const spoken = (scale: HTMLElement) => scale.getAttribute('aria-valuetext')

test('ocenę wybiera się klawiaturą, a zapisuje dopiero Enter', async () => {
  const mock = serve(rated(null))
  open('/movies/m-1')
  const scale = await screen.findByRole('slider', { name: pl.rate.title })
  expect([spoken(scale), scale.getAttribute('tabindex')]).toEqual([pl.rate.none, '0'])
  expect(screen.getByText(pl.rate.private)).toBeTruthy()
  fireEvent.keyDown(scale, { key: '0' })
  expect(spoken(scale)).toBe('10 z 10, arcydzieło')
  expect(screen.getByText(pl.rate.keys)).toBeTruthy()
  fireEvent.keyDown(scale, { key: 'ArrowLeft' })
  expect(spoken(scale)).toBe('9 z 10, znakomity')
  fireEvent.keyDown(scale, { key: 'Escape' })
  expect(spoken(scale)).toBe(pl.rate.none)
  fireEvent.keyDown(scale, { key: 'Enter' })
  expect(sentTo(mock, 'PUT', '/api/ratings')).toEqual([])
  fireEvent.keyDown(scale, { key: '8' })
  fireEvent.keyDown(scale, { key: 'Enter' })
  expect(await screen.findByText(pl.rate.saved)).toBeTruthy()
  // „Cofnij” wraca do stanu sprzed zapisu, a fokus nie ginie razem z przyciskiem.
  fireEvent.click(screen.getByRole('button', { name: `${pl.rate.undo}: Diuna` }))
  expect(await screen.findByText(pl.rate.undone)).toBeTruthy()
  expect(document.activeElement).toBe(scale)
  expect(spoken(scale)).toBe(pl.rate.none)
  expect(sentTo(mock, 'PUT', '/api/ratings').map((sent) => (sent as { value: number }).value)).toEqual([8, null])
  fireEvent.keyDown(scale, { key: 'Delete' })
  expect(sentTo(mock, 'PUT', '/api/ratings')).toHaveLength(2)
})

test('ocena palcem: puszczenie zapisuje, a zjechanie ze skali i przewijanie nie', async () => {
  const mock = serve(rated(null))
  open('/movies/m-1')
  const scale = await screen.findByRole('slider', { name: pl.rate.title })
  scale.getBoundingClientRect = () => ({ left: 0, right: 300, top: 100, bottom: 160, width: 300, height: 60 }) as DOMRect
  scale.setPointerCapture = () => undefined
  const finger = (type: 'pointerDown' | 'pointerMove' | 'pointerUp' | 'pointerCancel', clientX = 0, clientY = 130) => fireEvent[type](scale, { pointerType: 'touch', pointerId: 1, button: type === 'pointerMove' ? -1 : 0, clientX, clientY })
  finger('pointerDown', 10)
  finger('pointerMove', 200)
  expect(spoken(scale)).toBe('7 z 10, dobry')
  finger('pointerMove', 200, 300)
  finger('pointerUp', 200, 300)
  expect(spoken(scale)).toBe(pl.rate.none)
  finger('pointerDown', 200)
  finger('pointerCancel')
  expect(sentTo(mock, 'PUT', '/api/ratings')).toEqual([])
  finger('pointerDown', 10)
  finger('pointerMove', 220)
  finger('pointerUp', 220)
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/ratings')).toEqual([{ mediaId: 'm-1', value: 8 }]))
})

test('szybkie wybory: jedno zapytanie naraz i wygrywa ostatni, a po błędzie wraca poprzednia ocena', async () => {
  const waiting: ((reply: Response) => void)[] = []
  const mock = serve({ ...rated(5), more: { 'PUT /api/ratings': () => new Promise<Response>((done) => waiting.push(done)) as unknown as Response } })
  open('/movies/m-1')
  const scale = await screen.findByRole('slider', { name: pl.rate.title })
  for (const key of ['6', '7', '9']) {
    fireEvent.keyDown(scale, { key })
    fireEvent.keyDown(scale, { key: 'Enter' })
  }
  expect(spoken(scale)).toBe('9 z 10, znakomity')
  expect(waiting).toHaveLength(1)
  waiting[0](new Response(null, { status: 204 }))
  await waitFor(() => expect(waiting).toHaveLength(2))
  expect(sentTo(mock, 'PUT', '/api/ratings').map((sent) => (sent as { value: number }).value)).toEqual([6, 9])
  waiting[1](Response.json({ error: { code: 'unknown' } }, { status: 500 }))
  expect(await screen.findByText(new RegExp(pl.rate.failed))).toBeTruthy()
  // Serwer zdążył przyjąć 6, więc to jest prawdziwa ocena.
  expect(spoken(scale)).toBe('6 z 10, niezły')
})

test('po „Obejrzane” portal raz pyta o wrażenia i można to pominąć', async () => {
  localStorage.removeItem('filmodex.asked')
  serve(rated(null))
  open('/movies/m-1')
  expect(await screen.findByText(pl.rate.invite)).toBeTruthy()
  expect(screen.queryByText(pl.rate.question)).toBeNull()
  fireEvent.click(screen.getByRole('button', { name: pl.mine.markTitle.replace('{{title}}', 'Diuna') }))
  const scale = await screen.findByRole('slider', { name: pl.rate.question })
  expect(document.activeElement).toBe(scale)
  fireEvent.click(screen.getByRole('button', { name: `${pl.rate.skip}: Diuna` }))
  expect(screen.queryByText(pl.rate.question)).toBeNull()
  // Drugie oznaczenie tego samego tytułu już nie pyta.
  const button = screen.getByRole('button', { name: pl.mine.markTitle.replace('{{title}}', 'Diuna') }) as HTMLButtonElement
  fireEvent.click(button)
  await waitFor(() => expect(button.disabled).toBe(false))
  expect(screen.queryByText(pl.rate.question)).toBeNull()
})

test('ocenia się też w „Mojej historii”, a na kafelku jest tylko własna ocena', async () => {
  const mock = serve({ user: viewer, entries: [{ movie: { ...tile, mediaId: 'm-1', title: 'Diuna', myRating: 4 }, history: seen }] })
  open('/my-history')
  const scale = await screen.findByRole('slider', { name: 'Twoja ocena: Diuna' })
  expect(spoken(scale)).toBe('4 z 10, słaby')
  fireEvent.keyDown(scale, { key: 'Delete' })
  await waitFor(() => expect(sentTo(mock, 'PUT', '/api/ratings')).toEqual([{ mediaId: 'm-1', value: null }]))
  cleanup()
  serve({ user: viewer, more: { 'GET /api/watchlist': () => Response.json({ total: 1, page: 1, pageSize: 48, movies: [{ ...tile, myRating: 4 }] }) } })
  open('/watchlist')
  expect((await screen.findByText(pl.rate.own)).parentElement!.textContent).toBe('4 Twoja')
  expect(screen.queryByRole('slider')).toBeNull()
})
