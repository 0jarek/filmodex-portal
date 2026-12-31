import i18n from './i18n'

export function formatDate(value: string, language: string) {
  return new Date(value).toLocaleString(language, { dateStyle: 'medium', timeStyle: 'short' })
}

/** Sama data bez godziny, np. data emisji odcinka. */
export function formatDay(value: string, language: string) {
  return new Date(`${value}T12:00:00`).toLocaleDateString(language, { dateStyle: 'medium' })
}

/** Rozmiar plików albo dysku, np. „1,4 GB”. */
export function formatBytes(bytes: number, language: string) {
  const units = ['kilobyte', 'megabyte', 'gigabyte', 'terabyte']
  const power = Math.min(units.length, Math.max(1, Math.floor(Math.log10(Math.max(bytes, 1)) / 3)))
  return (bytes / 1000 ** power).toLocaleString(language, { style: 'unit', unit: units[power - 1], maximumFractionDigits: 1 })
}

/** Ile dni temu, np. „wczoraj”. Po miesiącu zwykła data. Liczą się dni kalendarzowe, a nie doby. */
export function formatAgo(value: string, language: string) {
  const day = (date: Date) => new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime()
  const days = Math.max(0, Math.round((day(new Date()) - day(new Date(value))) / 86_400_000))
  return days > 30 ? new Date(value).toLocaleDateString(language, { dateStyle: 'medium' }) : new Intl.RelativeTimeFormat(language, { numeric: 'auto' }).format(-days, 'day')
}

/** Przybliżony czas, np. „2 godz. 5 min”. Pokazuje najwyżej dwie największe jednostki. Liczba nie odrywa się od swojej jednostki. */
export function formatDuration(seconds: number, language: string) {
  const minutes = Math.max(1, Math.round(seconds / 60))
  const parts: [number, string][] = [
    [Math.floor(minutes / 1440), 'day'],
    [Math.floor(minutes / 60) % 24, 'hour'],
    [minutes % 60, 'minute'],
  ]
  return parts
    .filter(([value]) => value > 0)
    .slice(0, 2)
    .map(([value, unit]) => value.toLocaleString(language, { style: 'unit', unit, unitDisplay: unit === 'day' ? 'long' : 'short' }).replaceAll(' ', '\u00a0'))
    .join(' ')
}

/** Długość pliku. Krótsza niż minuta jest w sekundach. */
export const formatLength = (seconds: number, language: string) =>
  seconds < 59.5 ? Math.max(1, Math.round(seconds)).toLocaleString(language, { style: 'unit', unit: 'second', unitDisplay: 'short' }) : formatDuration(seconds, language)

/** Nazwa języka z kodu, np. pol → polski. Nieznany kod pokazujemy bez zmian. */
export function languageName(code: string, language: string) {
  try {
    return new Intl.DisplayNames(language, { type: 'language' }).of(code) ?? code
  } catch {
    return code
  }
}

/** Nazwa kraju z kodu, np. PL → Polska. Dawne państwa mają kody ISO 3166-3, a nieznaną nazwę pokazujemy tak, jak przyszła. */
export function countryName(code: string, language: string) {
  if (/^[A-Z]{4}$/.test(code)) return i18n.t(`formerCountries.${code}`, { lng: language, defaultValue: code })
  return /^[A-Z]{2}$/.test(code) ? (new Intl.DisplayNames(language, { type: 'region' }).of(code) ?? code) : code
}

/** Liczba linii obrazu. Szerokość jest pewniejsza, bo filmy panoramiczne mają obciętą wysokość. */
export function videoLines(width: number | null, height: number | null) {
  return Math.max(height ?? 0, ((width ?? 0) * 9) / 16)
}

/** Etykieta jakości. */
export function resolution(width: number | null, height: number | null) {
  const lines = videoLines(width, height)
  if (!lines) return undefined
  if (lines >= 2000) return '4K'
  if (lines >= 1400) return '1440p'
  if (lines >= 1000) return '1080p'
  if (lines >= 700) return '720p'
  return 'SD'
}

const sounds: Record<string, string> = {
  ac3: 'Dolby Digital', eac3: 'Dolby Digital Plus', truehd: 'Dolby TrueHD', dts: 'DTS', aac: 'AAC', flac: 'FLAC', mp3: 'MP3', opus: 'Opus',
}

/** Pełna nazwa formatu dźwięku. Nieznany pokazujemy tak, jak przyszedł. */
export function soundFormat(codec: string | null) {
  return codec ? (sounds[codec.toLowerCase()] ?? codec) : ''
}

/** Układ głośników z liczby kanałów. */
export function channelLayout(channels: number) {
  return ({ 1: 'mono', 2: 'stereo', 6: '5.1', 8: '7.1' } as Record<number, string>)[channels]
}

/** Zakres obrazu z Jellyfina pod nazwą z pudełka: „DOVIWithHDR10Plus” to „Dolby Vision, HDR10+”. Zwykły obraz nie ma nazwy. */
export function rangeName(range: string | null) {
  if (range === null || range === 'SDR' || range === 'DOVIInvalid') return null
  const [first, second] = range.split('With')
  // „EL” to dodatkowa warstwa Dolby Vision, a nie osobny format.
  const base = second?.replace(/^EL/, '')
  return [first === 'DOVI' ? 'Dolby Vision' : first, base !== 'SDR' && base].filter(Boolean).join(', ').replace('HDR10Plus', 'HDR10+')
}
