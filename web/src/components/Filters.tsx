import { useRef, useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { countryName, languageName } from '../format'
import { sourceName } from '../ratings'
import type { Genre } from '../skins'
import { Button } from './Button'
import { ChoiceFilter, type Chosen } from './ChoiceFilter'
import { Checkbox } from './Field'
import styles from './Filters.module.css'
import { Select } from './Select'
import { ServerIcon } from './ServerIcon'

export type Kind = 'movie' | 'series' | 'all'

export const filterNames = [
  'q', 'basedOn', 'genre', 'genreMode', 'noGenre', 'country', 'countryMode', 'noCountry', 'state', 'from', 'to', 'resolution', 'rating', 'runtime', 'runtimeFrom', 'audio', 'audioMode', 'subtitles', 'subtitlesMode',
  'language', 'service', 'hdr', 'available', 'server', 'watchable', 'subscribed', 'vod', 'announcements', 'library', 'history', 'favorites', 'community', 'by', 'byFrom', 'absent', 'origin', 'requested', 'sort',
] as const
type FilterName = (typeof filterNames)[number]
export type FilterValues = Record<FilterName, string[]>

/** Filtry z wyborem kilku wartości. */
type ChoiceName = 'genre' | 'country' | 'resolution' | 'audio' | 'subtitles' | 'language' | 'service' | 'library' | 'by'
const excluded = { genre: 'noGenre', country: 'noCountry' } as const
const modes = { genre: 'genreMode', country: 'countryMode', audio: 'audioMode', subtitles: 'subtitlesMode' } as const

/** Filtry pod przyciskiem „Więcej filtrów”. */
const extraNames: FilterName[] = ['rating', 'community', 'by', 'byFrom', 'runtime', 'runtimeFrom', 'audio', 'subtitles', 'language', 'service', 'library', 'hdr', 'vod', 'announcements', 'favorites', 'absent', 'origin', 'requested']
/** Te filtry widać zawsze, także na telefonie przy zwiniętych. */
const onTop = ['announcements', 'available', 'server', 'watchable', 'subscribed']
const states = ['continuing', 'ended', 'unreleased']
const ratings = ['9', '8', '7', '6', '5']
const histories = ['unwatched', 'progress', 'watched']
const runtimes = ['60', '90', '120', '150', '180']

interface Counted {
  value: string
  /** Bez liczby przy filtrach, których portal nie liczy. */
  count?: number
}

export interface FilterOptions {
  /** Ile tytułów każdego rodzaju pasuje do pozostałych filtrów. Tylko na ekranie wyników. */
  types: { movie: number; series: number } | null
  genres: Genre[]
  countries: { code: string; count: number }[]
  years: number[]
  rating: boolean
  /** Czy ktoś już głosował. */
  community?: boolean
  /** Źródła ocen, które mają jakieś dane. */
  sources?: string[]
  /** Czy ta osoba ma połączone konto, więc może mieć ulubione. */
  favorites?: boolean
  runtime: boolean
  state: boolean
  resolutions: Counted[]
  hdr: boolean
  vod: boolean
  /** Czy ta osoba wybrała jakieś subskrypcje. Brak w starszym API. */
  subscriptions?: boolean
  audio: Counted[]
  subtitles: Counted[]
  /** Serwisy VOD, w których teraz coś jest. */
  services?: string[]
  /** Biblioteki widoczne dla tej osoby. Wartość to „serwer.biblioteka”. */
  libraries: (Counted & { name: string; server: string })[]
  /** Serwery Jellyfin tej osoby. Brak w starszym API. */
  servers?: { value: string; name: string }[]
  /** Czego nie ma w Jellyfinie. Null dla osoby, która nie zarządza żadnym serwerem. */
  missing?: Missing | null
}

interface Missing {
  any: number
  /** Null dla głównego administratora, bo on zarządza wszystkimi. */
  mine: number | null
  servers: (Counted & { name: string })[]
  origins: Counted[]
  requested: number
}

interface Props {
  kind: Kind
  values: FilterValues
  options?: FilterOptions
  /** Gatunki z nazwami w języku strony. */
  genres: Genre[]
  /** Liczba wyników przy obecnych filtrach. */
  total?: number
  /** Ranking sam wybiera źródło ocen i kolejność. */
  ranked?: boolean
  /** Czy ta lista pokazuje zapowiedzi, dopóki ktoś nie wybierze inaczej. */
  announced?: boolean
  onChange: (values: Partial<FilterValues>) => void
}

/** Bez wybranego źródła nie ma czego porównywać ani po czym sortować. */
const withoutSource = (left: string[], values: FilterValues): Partial<FilterValues> => (left.length > 0 ? {} : { byFrom: [], ...(values.sort.includes('source') && { sort: [] }) })

/** Kilka filtrów obok siebie, każdy tak szeroki, jak jego treść. */
export function FilterRow({ children }: { children: ReactNode }) {
  return <div className={styles.row}>{children}</div>
}

/**
 * Czy lista pokazuje zapowiedzi, gdy nikt o tym nie zdecydował. Przy przeglądaniu nie, bo jest ich często więcej niż wydanych tytułów.
 * Gdy ktoś czegoś szuka, zawsze tak: inaczej zapowiedzianego filmu nie dałoby się znaleźć.
 */
export const announcedUsually = (values: FilterValues, phrase?: string) =>
  !!phrase || (['q', 'basedOn', 'origin', 'requested'] as const).some((name) => values[name].length > 0) || Number(values.from.at(-1) ?? 0) > new Date().getFullYear()

/** „Pokaż też zapowiedzi”. W adresie jest tylko wybór inny niż zwykły dla tej listy. */
export function AnnouncedFilter({ values, usual, onChange }: { values: Pick<FilterValues, 'announcements'>; usual: boolean; onChange: (values: { announcements: string[] }) => void }) {
  const { t } = useTranslation()
  const chosen = values.announcements.at(-1)
  const on = chosen ? chosen !== 'hide' : usual
  return <Checkbox label={t('filters.withAnnouncements')} checked={on} onChange={() => onChange({ announcements: !on === usual ? [] : [on ? 'hide' : 'show'] })} />
}

type Places = Pick<FilterValues, 'available' | 'server'>

/** „Dostępne na Jellyfinie”, a przy kilku serwerach także wybór, na których. Bez wyboru liczą się wszystkie. */
export function AvailableFilter({ servers = [], values, onChange }: { servers?: { value: string; name: string }[]; values: Places; onChange: (values: Partial<Places>) => void }) {
  const { t } = useTranslation()
  const chosen = values.server
  // Serwer z adresu, do którego ta osoba nie ma już dostępu, zostaje widoczny, żeby dało się go odznaczyć.
  const lost = chosen.filter((value) => !servers.some((server) => server.value === value)).map((value) => ({ value, name: t('filters.unknownLibrary') }))
  const on = values.available.includes('true') || chosen.length > 0
  return (
    <span className={styles.subscribed}>
      <Checkbox label={t('filters.available')} checked={on} onChange={() => onChange(on ? { available: [], server: [] } : { available: ['true'] })} />
      {(servers.length > 1 || chosen.length > 0) && (
        <ChoiceFilter
          label={t('filters.server')}
          empty={t('filters.allServers')}
          options={[...servers, ...lost].map(({ value, name }) => ({ value, label: name, picture: <ServerIcon server={value} /> }))}
          chosen={{ values: chosen, all: false, without: [] }}
          onChange={(next) => onChange({ available: ['true'], server: next.values })}
        />
      )}
    </span>
  )
}

/** Filtr „W moich subskrypcjach” z linkiem do ich zmiany. Kto żadnej nie wybrał, dostaje sam link, bo filtr nic by nie znalazł. */
export function SubscribedFilter({ ready, checked, onChange }: { ready: boolean | undefined; checked: boolean; onChange: (on: boolean) => void }) {
  const { t } = useTranslation()
  if (ready === undefined) return null
  return (
    <span className={styles.subscribed}>
      {(ready || checked) && <Checkbox label={t('filters.subscribed')} checked={checked} onChange={(event) => onChange(event.target.checked)} />}
      <Link to="/account#subscriptions">{t(ready ? 'subscriptions.change' : 'subscriptions.first')}</Link>
    </span>
  )
}

/** Nazwa wartości filtra w języku strony. */
function useValueName(genres: Genre[], options?: FilterOptions) {
  const { t, i18n } = useTranslation()
  const { libraries = [], servers = [], missing } = options ?? {}
  return (name: FilterName, value: string) => {
    if (name === 'absent') {
      if (value === 'any') return t('filters.nowhere')
      if (value === 'mine') return t(missing?.servers.length === 1 ? 'filters.notOnMine' : 'filters.notOnAnyMine')
      return t('filters.notOn', { server: missing?.servers.find((server) => server.value === value)?.name ?? t('filters.unknownLibrary') })
    }
    if (name === 'origin') return t(`filters.origins.${value}`, { defaultValue: value })
    if (name === 'genre' || name === 'noGenre') return genres.find((genre) => genre.key === value)?.name ?? value
    if (name === 'server') return servers.find((server) => server.value === value)?.name ?? t('filters.unknownLibrary')
    if (name === 'library') {
      const library = libraries.find((item) => item.value === value)
      if (!library) return t('filters.unknownLibrary')
      // Dwa serwery często nazywają bibliotekę tak samo.
      return libraries.some((item) => item.value !== value && item.name === library.name) ? `${library.name} (${library.server})` : library.name
    }
    if (name === 'country' || name === 'noCountry') return countryName(value, i18n.language)
    if (name === 'audio' || name === 'subtitles' || name === 'language') return languageName(value, i18n.language)
    if (name === 'history') return t(`filters.histories.${value}`, { defaultValue: value })
    if (name === 'by') return sourceName(t, value)
    if (name === 'rating' || name === 'community' || name === 'byFrom') return t('filters.atLeast', { value })
    if (name === 'runtime') return t('filters.atMost', { value })
    if (name === 'runtimeFrom') return t('filters.atMost', { value })
    if (name === 'state') return t(`series.states.${value}`, { defaultValue: value })
    return value
  }
}

/** Filtry katalogu. Każda zmiana działa od razu. Na telefonie są pod jednym przyciskiem. */
export function Filters({ kind, values, options, genres, total, ranked, announced = false, onChange }: Props) {
  const { t, i18n } = useTranslation()
  const valueName = useValueName(genres, options)
  const [shown, setShown] = useState(false)
  const [more, setMore] = useState(false)
  const toggle = useRef<HTMLButtonElement>(null)
  const count = (names: readonly FilterName[]) => names.reduce((sum, name) => sum + (name.endsWith('Mode') ? 0 : name === 'announcements' ? Number(values[name].includes('true')) : values[name].length), 0)
  const label = (text: string, number?: number) => (number ? `${text} (${number})` : text)

  // Filtr bez danych się nie pokazuje. Wartość z adresu zostaje na liście, nawet gdy nie ma jej wśród dostępnych, bo inaczej działałaby niewidocznie.
  const select = (name: FilterName, items: string[], counts?: Counted[], picture?: ReactNode) => {
    const value = values[name].at(-1) ?? ''
    const all = value === '' || items.includes(value) ? items : [...items, value]
    if (all.length === 0) return null
    return (
      <Select
        label={t(`filters.${name}`)}
        picture={picture}
        value={value}
        options={[{ value: '', label: t('filters.any') }, ...all.map((item) => ({ value: item, label: label(valueName(name, item), counts?.find((counted) => counted.value === item)?.count) }))]}
        onChange={(event) => onChange({ [name]: event.target.value ? [event.target.value] : [] })}
      />
    )
  }
  const choice = (name: ChoiceName, items: (Counted & { picture?: ReactNode })[] = [], byName = true) => {
    const mode = name in modes ? modes[name as keyof typeof modes] : undefined
    const no = name in excluded ? excluded[name as keyof typeof excluded] : undefined
    const chosen: Chosen = { values: values[name], all: !!mode && values[mode].includes('all'), without: no ? values[no] : [] }
    const known = new Set(items.map((item) => item.value))
    const all = [
      ...items.map((item) => ({ ...item, label: valueName(name, item.value) })),
      ...[...chosen.values, ...chosen.without].filter((value) => !known.has(value)).map((value) => ({ value, label: valueName(name, value), count: undefined })),
    ]
    if (all.length === 0) return null
    return (
      <ChoiceFilter
        label={t(`filters.${name}`)}
        options={byName ? all.sort((a, b) => a.label.localeCompare(b.label, i18n.language)) : all}
        chosen={chosen}
        canRequireAll={!!mode}
        canExclude={!!no}
        onChange={(next) => onChange({ [name]: next.values, ...(name === 'by' && withoutSource(next.values, values)), ...(mode && { [mode]: next.all ? ['all'] : [] }), ...(no && { [no]: next.without }) })}
      />
    )
  }
  const checkbox = (name: FilterName, number?: number) => (
    <Checkbox label={label(t(`filters.${name}`), number)} checked={values[name].includes('true')} onChange={() => onChange({ [name]: values[name].includes('true') ? [] : ['true'] })} />
  )

  // Ten sam język bywa w dźwięku i w napisach.
  const languages = [...new Set([...(options?.audio ?? []), ...(options?.subtitles ?? [])].map((item) => item.value))].map((value) => ({ value }))
  // Numer biblioteki zaczyna się numerem serwera. Przy jednym serwerze ikona nic by nie mówiła.
  const several = new Set(options?.libraries.map((library) => library.value.split('.')[0])).size > 1
  const libraries = options?.libraries.map((library) => ({ ...library, picture: several && <ServerIcon server={library.value.split('.')[0]} /> }))
  const years = (options?.years ?? []).map(String)
  const [[from], [to]] = [values.from, values.to]
  // Administrator jednego serwera nie wybiera, którego nie ma, bo ma tylko swój.
  const { missing } = options ?? {}
  const places = !missing ? [] : [
    ...(missing.mine === null ? [] : [{ value: 'mine', count: missing.mine }]),
    ...(missing.mine !== null && missing.servers.length === 1 ? [] : missing.servers),
    { value: 'any', count: missing.any },
  ]

  return (
    <div role="group" aria-label={t('filters.title')} className={styles.filters}>
      <button ref={toggle} type="button" className={`${styles.toggle} ${styles.phone}`} aria-expanded={shown} aria-controls="filters" onClick={() => setShown(!shown)}>
        {label(t('filters.title'), count(filterNames.filter((name) => !['q', 'sort', ...onTop].includes(name))))}
      </button>
      <div id="filters" className={shown ? styles.all : `${styles.all} ${styles.closed}`}>
        <div className={styles.fields}>
          {choice('genre', genres.map((genre) => ({ value: genre.key, count: genre.count })), false)}
          {choice('country', options?.countries.map((country) => ({ value: country.code, count: country.count })))}
          {kind !== 'movie' && select('state', options?.state ? states : [])}
          {select('from', years.filter((year) => !to || Number(year) <= Number(to)))}
          {select('to', years.filter((year) => !from || Number(year) >= Number(from)))}
          {choice('resolution', options?.resolutions, false)}
          {select('history', histories)}
          {!ranked && <Select
            label={t('filters.sort')}
            value={values.sort.at(-1) ?? ''}
            options={['', 'title', 'newest', 'oldest', 'added', 'rating', ...(options?.community || values.sort.includes('community') ? ['community'] : []), ...(values.by.length > 0 ? ['source'] : [])].map((value) => ({ value, label: t(`filters.sorts.${value || 'default'}`) }))}
            onChange={(event) => onChange({ sort: event.target.value ? [event.target.value] : [] })}
          />}
          <button type="button" className={`${styles.toggle} ${styles.more}`} aria-expanded={more} aria-controls="more-filters" onClick={() => setMore(!more)}>
            {label(t('filters.more'), count(extraNames))}
          </button>
        </div>
        {from && from !== to && (
          <div>
            <Button type="button" kind="secondary" onClick={() => onChange({ to: [from] })}>
              {t('filters.onlyYear', { year: from })}
            </Button>
          </div>
        )}
        <div id="more-filters" className={more ? styles.extra : `${styles.extra} ${styles.folded}`}>
          <div className={styles.fields}>
            {select('rating', options?.rating ? ratings : [])}
            {select('community', options?.community ? ratings : [])}
            {!ranked && choice('by', options?.sources?.map((value) => ({ value })), false)}
            {values.by.length > 0 && select('byFrom', ratings)}
            {select('runtime', options?.runtime ? runtimes : [])}
            {select('runtimeFrom', options?.runtime ? runtimes : [])}
            {choice('language', languages)}
            {choice('audio', options?.audio)}
            {choice('subtitles', options?.subtitles)}
            {choice('service', options?.services?.map((value) => ({ value })))}
            {/* Jedna biblioteka niczego nie zawęża. */}
            {((options?.libraries.length ?? 0) > 1 || values.library.length > 0) && choice('library', libraries)}
            {(options?.hdr || values.hdr.length > 0) && checkbox('hdr')}
            {(options?.vod || values.vod.length > 0) && checkbox('vod')}
            {checkbox('announcements')}
            {(options?.favorites || values.favorites.length > 0) && checkbox('favorites')}
            {missing && select('absent', places.map((place) => place.value), places, <ServerIcon server={missing.servers.find((server) => server.value === values.absent.at(-1))?.value} />)}
            {missing && select('origin', missing.origins.map((origin) => origin.value), missing.origins)}
            {missing && checkbox('requested', missing.requested)}
          </div>
          <p>
            {t('filters.hint')} {kind !== 'movie' && t('filters.hintSeries')}
          </p>
        </div>
        <div className={styles.done}>
          <Button
            type="button"
            onClick={() => {
              setShown(false)
              toggle.current?.focus()
            }}
          >
            {total === undefined ? t('filters.showResults') : t('filters.show', { count: total })}
          </Button>
        </div>
      </div>
      {/* Zawsze na wierzchu, także na telefonie, bo katalog pokazuje też to, czego nie mam. */}
      <AnnouncedFilter values={values} usual={announced} onChange={onChange} />
      <AvailableFilter servers={options?.servers} values={values} onChange={onChange} />
      {options && (
        <SubscribedFilter ready={options.subscriptions} checked={values.subscribed.includes('true')} onChange={(on) => onChange({ subscribed: on ? ['true'] : [] })} />
      )}
    </div>
  )
}

/** Włączone filtry nad wynikami. Każdą wartość można zdjąć osobno. Sortowanie jest tu tylko wtedy, gdy wynikło z wpisanej frazy. */
export function ActiveFilters({ values, options, genres, sorted, onChange }: Pick<Props, 'values' | 'options' | 'genres' | 'onChange'> & { sorted: boolean }) {
  const { t } = useTranslation()
  const valueName = useValueName(genres, options)
  const shown = filterNames.filter((name) => sorted || name !== 'sort')
  const chips = shown.flatMap((name) => values[name].map((value) => ({ name, value })))
  if (chips.length === 0) return null
  const text = (name: FilterName, value: string) => {
    if (name.endsWith('Mode')) return `${t(`filters.${name.slice(0, -4)}`)}: ${t(value === 'all' ? 'filters.modeAll' : 'filters.modeAny')}`
    if (name === 'noGenre' || name === 'noCountry') return t('filters.without', { name: valueName(name, value) })
    if (name === 'sort') return `${t('filters.sort')}: ${t(`filters.sorts.${value}`, { defaultValue: value })}`
    if (name === 'announcements' && value !== 'true') return t(value === 'hide' ? 'filters.noAnnouncements' : 'filters.withAnnouncements')
    return value === 'true' ? t(`filters.${name}`) : `${t(`filters.${name}`)}: ${valueName(name, value)}`
  }
  const remove = (name: FilterName, value: string) => {
    const left = values[name].filter((item) => item !== value)
    // Wybrany serwer sam włącza „Dostępne na Jellyfinie”, więc znika razem z nim.
    if (name === 'available') return onChange({ available: [], server: [] })
    const mode = name in modes ? modes[name as keyof typeof modes] : undefined
    // „Wszystkie naraz” przy jednej wartości nic już nie znaczy.
    onChange({ [name]: left, ...(name === 'by' && withoutSource(left, values)), ...(mode && left.length < 2 && { [mode]: [] }) })
  }
  return (
    <ul className={styles.chips} aria-label={t('filters.active')}>
      {chips.map(({ name, value }) => (
        <li key={`${name} ${value}`}>
          <button type="button" className={styles.chip} aria-label={t('filters.remove', { name: text(name, value) })} onClick={() => remove(name, value)}>
            {text(name, value)} <span aria-hidden="true">✕</span>
          </button>
        </li>
      ))}
      <li>
        <Button type="button" kind="link" onClick={() => onChange(Object.fromEntries(shown.map((name) => [name, []])))}>
          {t('filters.clear')}
        </Button>
      </li>
    </ul>
  )
}
