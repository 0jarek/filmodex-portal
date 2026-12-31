import type { TFunction } from 'i18next'
import { channelLayout, countryName, formatDay, formatLength, languageName, rangeName, soundFormat } from './format'
import { genreName } from './genres'

export type Kind = 'languages' | 'choice' | 'quality' | 'number' | 'flag' | 'date'

/** Porównania każdego rodzaju pola. Pierwsze jest domyślne. Tę samą listę sprawdza API. */
export const ops: Record<Kind, readonly string[]> = {
  languages: ['lacks', 'has', 'only', 'unknown'],
  choice: ['is', 'not', 'unknown'],
  quality: ['below', 'atLeast', 'is', 'not', 'belowLimit', 'unknown'],
  number: ['below', 'atLeast', 'between', 'unknown'],
  flag: ['yes', 'no', 'unknown'],
  date: ['lastDays', 'since', 'before', 'unknown'],
}

/** Pola edytora w grupach, w kolejności listy. */
export const groups: Record<string, Record<string, Kind>> = {
  sound: { audio: 'languages', subtitles: 'languages', anyAudio: 'languages', anySubtitles: 'languages', audioUnnamed: 'flag', subtitlesUnnamed: 'flag', noAudio: 'flag', audioCount: 'number', subtitleCount: 'number', channels: 'number', audioCodec: 'choice', subtitleCodec: 'choice' },
  picture: { quality: 'quality', width: 'number', height: 'number', hdr: 'flag', range: 'choice', videoCodec: 'choice', frameRate: 'number', bitDepth: 'number', noVideo: 'flag' },
  file: { size: 'number', duration: 'number', bitrate: 'number', perMinute: 'number', container: 'choice', doubt: 'choice', reason: 'choice', copies: 'number', best: 'flag' },
  title: { type: 'choice', year: 'number', genre: 'choice', country: 'choice', language: 'choice', server: 'choice', library: 'choice', added: 'date', missingId: 'choice', requested: 'flag', watched: 'choice' },
}
export const fields: Record<string, Kind> = Object.assign({}, ...Object.values(groups))

/** Pola z wartościami znanymi z góry. Pozostałe listy przychodzą z biblioteki. */
export const fixed: Record<string, readonly string[]> = {
  quality: ['4K', '1440p', '1080p', '720p', 'SD'],
  doubt: ['sure', 'check', 'none'],
  reason: ['empty', 'unread', 'noVideo', 'noAudio', 'zero', 'short', 'long', 'tiny', 'cut', 'low', 'high', 'twin'],
  type: ['movie', 'series'],
  watched: ['nobody', 'someone'],
  missingId: ['imdb', 'tmdb', 'tvdb'],
}

export interface Condition {
  field: string
  op: string
  values: string[]
}
export interface Group {
  match: 'all' | 'any'
  items: Condition[]
}
export interface Filter {
  match: 'all' | 'any'
  items: (Condition | Group)[]
}
export const isGroup = (item: Condition | Group): item is Group => 'match' in item

export interface View {
  filter: Filter
  area: string
  sort?: string | null
  desc?: boolean
  columns?: string[] | null
}

export interface Preset {
  key: string
  hidden: boolean
  count: number
  view: View
}
export interface Saved {
  id: string
  name: string
  shared: boolean
  /** Null: filtr dotyczy serwera, którego ta osoba już nie prowadzi. */
  count: number | null
  view: View
}
export interface Limits {
  shortPercent: number
  longPercent: number
  lowPercent: number
  highPercent: number
  shortMovie: number
}
export interface FileServer {
  instanceId: string
  name: string
  importing: boolean
  lowBelow: number
  limits: Limits
  libraries: { libraryId: string; name: string }[]
  hasFiles: boolean
  /** Czy plugin przysyła rozmiar i długość plików. */
  fileData: boolean
  /** Połączone konta i te z nich, z których przyszła już historia. */
  linked?: number
  reporting?: number
}
export interface Overview {
  total: number
  max: number
  maxConditions: number
  presets: Preset[]
  own: Saved[]
  shared: Saved[]
  defaults: Limits
  servers: FileServer[]
}
export type Values = Record<string, { value: string; name: string | null; count: number }[]>

export interface Doubt {
  reason: string
  sure: boolean
  value: number | null
  other: number | null
  basis: string | null
  twin: { mediaId: string; title: string; season: number | null; number: number | null } | null
}
export interface FileRow {
  mark: string
  libraryId: string
  season: number | null
  number: number | null
  numberEnd: number | null
  airDate: string | null
  name: string | null
  quality: string | null
  range: string | null
  videoCodec: string | null
  audio: string[]
  audioUnnamed: boolean
  isRead: boolean
  subtitles: string[]
  subtitlesUnnamed: boolean
  channels: number | null
  size: number | null
  duration: number | null
  bitrate: number | null
  perMinute: number | null
  container: string | null
  frameRate: number | null
  bitDepth: number | null
  added: string | null
  copies: number
  /** Na serwerze tego pliku. Null: nie ma tam połączonego konta z historią. */
  watched?: 'nobody' | 'someone' | null
  skip: 'title' | 'season' | 'file' | null
  doubts: Doubt[]
}
export interface TitleRow {
  instanceId: string
  mediaId: string
  type: 'movie' | 'series'
  title: string
  year: number | null
  coverUrl: string | null
  file: FileRow | null
  series: {
    files: number
    size: number | null
    duration: number | null
    qualities: string[]
    sure: number
    check: number
    skip: 'title' | null
    watched?: 'nobody' | 'someone' | null
    seasons: { season: number | null; files: number; size: number | null; skipped: boolean }[]
  } | null
}
export interface FileList {
  total: number
  page: number
  pageSize: number
  skipped: boolean
  files: number
  bytes: number
  rows: TitleRow[]
}

/** Kolumny listy oprócz tytułu, w kolejności na ekranie. */
export const columns = ['doubt', 'quality', 'audio', 'subtitles', 'size', 'duration', 'bitrate', 'perMinute', 'videoCodec', 'range', 'channels', 'container', 'frameRate', 'bitDepth', 'copies', 'watched', 'added', 'year', 'server', 'library']
export const usualColumns = (area: string) => ['quality', 'audio', 'subtitles', 'size', 'duration', ...(area === 'doubt' ? ['doubt'] : [])]

const number = (text: string) => /^\d{1,6}(\.\d{1,3})?$/.test(text)

/** Czy warunek ma już wszystko, czego potrzebuje. Niedokończony nie zawęża listy. */
export function isComplete({ field, op, values }: Condition) {
  if (['unknown', 'yes', 'no', 'belowLimit'].includes(op)) return true
  if (op === 'between') return values.length === 2 && values.every(number) && Number(values[0]) <= Number(values[1])
  if (op === 'lastDays') return /^[1-9]\d{0,3}$/.test(values[0] ?? '')
  if (op === 'since' || op === 'before') return /^\d{4}-\d\d-\d\d$/.test(values[0] ?? '')
  return fields[field] === 'number' ? number(values[0] ?? '') : values.length > 0
}

/** Filtr bez niedokończonych warunków i pustych grup. */
export const complete = (filter: Filter): Filter => ({
  match: filter.match,
  items: filter.items.map((item) => (isGroup(item) ? { ...item, items: item.items.filter(isComplete) } : item)).filter((item) => (isGroup(item) ? item.items.length > 0 : isComplete(item))),
})

export const conditions = (filter: Filter) => filter.items.flatMap((item) => (isGroup(item) ? item.items : [item]))

const isCondition = (item: unknown): item is Condition => {
  const { field, op, values } = (item ?? {}) as Condition
  return typeof field === 'string' && field in fields && ops[fields[field]].includes(op) && (values === undefined || (Array.isArray(values) && values.every((value) => typeof value === 'string')))
}

/** Filtr z adresu. Zepsuty albo z nowszej wersji portalu nie zatrzymuje ekranu. */
export function parse(text: string | undefined): Filter | undefined {
  try {
    const filter = JSON.parse(text ?? '') as Filter
    const read = (from: Filter | Group): boolean => ['all', 'any'].includes(from.match) && Array.isArray(from.items) && from.items.every((item) => isCondition(item) || (from === filter && typeof item === 'object' && item !== null && isGroup(item) && read(item)))
    return read(filter) ? filter : undefined
  } catch {
    return undefined
  }
}

const videoCodecs: Record<string, string> = { h264: 'H.264', hevc: 'H.265 (HEVC)', av1: 'AV1', mpeg2video: 'MPEG-2', mpeg4: 'MPEG-4', vc1: 'VC-1', vp9: 'VP9', wmv3: 'WMV 9', msmpeg4v3: 'DivX 3' }
export const codecName = (codec: string) => videoCodecs[codec.toLowerCase()] ?? codec.toUpperCase()

/** Nazwa wartości w języku strony. */
export function valueName(t: TFunction, language: string, field: string, value: string, servers: FileServer[], values?: Values) {
  if (['audio', 'subtitles', 'anyAudio', 'anySubtitles', 'language'].includes(field)) return languageName(value, language)
  if (field === 'country') return countryName(value, language)
  if (field === 'genre') return genreName(t, value, values?.genre?.find((genre) => genre.value === value)?.name ?? value)
  if (field === 'range') return rangeName(value) ?? 'SDR'
  if (field === 'videoCodec') return codecName(value)
  if (field === 'audioCodec') return soundFormat(value)
  if (field === 'subtitleCodec' || field === 'container') return value.toUpperCase()
  if (field === 'missingId') return ({ imdb: 'IMDb', tmdb: 'TMDB', tvdb: 'TVDB' } as Record<string, string>)[value] ?? value
  if (field === 'watched') return t(`files.watched.${value}`)
  if (field === 'type') return t(`files.types.${value}`)
  if (field === 'doubt') return t(`files.doubts.${value}`)
  if (field === 'reason') return t(`files.reasons.${value}`)
  if (field === 'server') return servers.find((server) => server.instanceId === value)?.name ?? t('files.unknownServer')
  if (field === 'library') {
    const server = servers.find((item) => value.startsWith(`${item.instanceId}.`))
    const library = server?.libraries.find((item) => value.endsWith(`.${item.libraryId}`))
    return library ? (servers.length > 1 ? `${library.name} (${server!.name})` : library.name) : t('files.unknownServer')
  }
  return value
}

/** Filtr jednym zdaniem, np. „Filmy bez polskiego dźwięku, ale z polskimi napisami, poniżej 1080p”. */
export function sentence(t: TFunction, language: string, filter: Filter, servers: FileServer[], values?: Values) {
  const or = new Intl.ListFormat(language, { type: 'disjunction' })
  const digits = (value: string) => Number(value).toLocaleString(language, { useGrouping: false })
  const say = ({ field, op, values: chosen }: Condition) => {
    const kind = fields[field]
    const name = t(`files.fields.${field}`)
    const field_ = name[0].toLocaleLowerCase(language) + name.slice(1)
    if (kind === 'flag' && op !== 'unknown') return t(`files.flags.${field}.${op}`)
    if (op === 'unknown') return t('files.say.unknown', { field: field_ })
    if (kind === 'languages') {
      const names = chosen.map((value) => valueName(t, language, field, value, servers))
      const thing = /subtitles/i.test(field) ? 'subtitles' : 'audio'
      // Polskie przymiotniki na -ki odmieniają się tak samo: polski, polskiego, polskimi.
      if (names.every((item) => /[kg]i$/.test(item))) {
        const form = (end: string) => or.format(names.map((item) => item.slice(0, -1) + end))
        return t(`files.say.${thing}.${op}`, { names: or.format(names), iego: form('iego'), im: form('im'), imi: form('imi'), ich: form('ich') })
      }
      return t(`files.say.${thing}.${op}Name`, { names: or.format(names) })
    }
    if (kind === 'date') return op === 'lastDays' ? t('files.say.lastDays', { count: Number(chosen[0]) }) : t(`files.say.${op}`, { day: formatDay(chosen[0], language) })
    if (kind === 'number') return t(`files.say.${op}`, { field: field_, value: t(`files.units.${field}`, { value: digits(chosen[0]), defaultValue: digits(chosen[0]) }), from: digits(chosen[0]), to: t(`files.units.${field}`, { value: digits(chosen[1] ?? '0'), defaultValue: digits(chosen[1] ?? '0') }) })
    if (field === 'watched' && op === 'is' && chosen.length === 1) return t(`files.say.watched.${chosen[0]}`)
    if (kind === 'quality') return t(`files.say.quality.${op}`, { names: or.format(chosen) })
    if (field === 'doubt' && op === 'is') return chosen.length === 2 && !chosen.includes('none') ? t('files.say.doubt.any') : or.format(chosen.map((value) => t(`files.say.doubt.${value}`)))
    return t(`files.say.${op}`, { field: field_, names: or.format(chosen.map((value) => valueName(t, language, field, value, servers, values))) })
  }
  const join = (items: { text: string; item?: Condition }[], match: string) =>
    items.reduce((text, { text: next, item }, index) => {
      if (index === 0) return next
      const before = items[index - 1].item
      const but = match === 'all' && item?.op === 'has' && before?.op === 'lacks'
      return text + (match === 'any' ? ` ${t('files.say.or')} ` : but ? `, ${t('files.say.but')} ` : ', ') + next
    }, '')

  const items = complete(filter).items
  // Rodzaj tytułu staje na początku zdania, o ile dotyczy całego filtra.
  const type = filter.match === 'all' ? items.find((item): item is Condition => !isGroup(item) && item.field === 'type' && item.op === 'is' && item.values.length === 1) : undefined
  const rest = items.filter((item) => item !== type)
  const subject = t(`files.say.subject.${type?.values[0] ?? 'all'}`)
  if (rest.length === 0) return t(type ? 'files.say.allOf' : 'files.say.everything', { subject })
  const parts = rest.map((item) => (isGroup(item) ? { text: item.items.length > 1 && rest.length > 1 ? `(${join(item.items.map((inner) => ({ text: say(inner), item: inner })), item.match)})` : join(item.items.map((inner) => ({ text: say(inner), item: inner })), item.match) } : { text: say(item), item }))
  // „Filmy bez polskiego dźwięku”, ale „Filmy: rozmiar poniżej 5 GB”.
  const first = isGroup(rest[0]) ? rest[0].items[0] : rest[0]
  const label = first.op === 'unknown' || fields[first.field] === 'number' || (fields[first.field] === 'choice' && !(['doubt', 'watched'].includes(first.field) && first.op === 'is'))
  return `${subject}${label ? ':' : ''} ${join(parts, filter.match)}`
}

/** Dlaczego plik budzi podejrzenie, z liczbami. */
export function doubtText(t: TFunction, language: string, { reason, value, other, basis, twin }: Doubt) {
  const show = (from: number | null) => (from === null ? '' : from.toLocaleString(language, { maximumFractionDigits: from < 1 ? 2 : from < 10 ? 1 : 0 }))
  const isLength = ['short', 'long', 'tiny'].includes(reason)
  const length = (minutes: number | null) => (minutes === null ? '' : minutes * 60 < 59.5 ? formatLength(minutes * 60, language) : t('files.units.duration', { value: show(minutes) }))
  const place = twin ? [twin.title, twin.season !== null && (twin.number === null ? t('files.seasonShort', { season: twin.season }) : t('files.episodeShort', { season: twin.season, number: twin.number }))].filter(Boolean).join(' ') : ''
  return t([`files.why.${reason}_${basis}`, `files.why.${reason}`], { value: isLength ? length(value) : show(value), other: isLength ? length(other) : show(other), title: place })
}

export const channelsName = (channels: number) => channelLayout(channels) ?? String(channels)
