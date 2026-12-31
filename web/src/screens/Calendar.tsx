import { useEffect, useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { addDays, addMonths, atHome, entryText, fits, longDay, monthName, placesText, premiereKinds, quickChoices, someday, sourceText, weekday, weeksOf, type CalendarData, type CalendarTitle, type Day } from '../calendar'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Cover } from '../components/Cover'
import { Empty } from '../components/Empty'
import { FilterRow } from '../components/Filters'
import { Heading } from '../components/Heading'
import { KindTabs } from '../components/KindTabs'
import { Message } from '../components/Message'
import { ServiceLogos } from '../components/ServiceLogo'
import { Select } from '../components/Select'
import { Tabs } from '../components/Tabs'
import { TvdbSource } from '../components/TvdbSource'
import { VodSource } from '../components/VodSource'
import { countryName } from '../format'
import { genreName } from '../genres'
import { useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import styles from './Calendar.module.css'

type Entry = CalendarData['entries'][number] & { title: CalendarTitle }

const names = ['month', 'view', 'show', 'type', 'place', 'kind', 'genre', 'country', 'tracked', 'mine'] as const
const views = ['next', 'month', 'list'] as const
/** Domyślny widok: od dziś przez tyle dni. */
const nextDays = 30
/** Tyle wpisów widać w kratce dnia od razu. */
const fewEntries = 3
/** Tyle tytułów tylko z datą światową widać w dniu na liście od razu. */
const fewWorld = 5

/** Na telefonie miesiąc w kratkach byłby nieczytelny, więc zostaje lista. */
function useNarrow() {
  const query = '(max-width: 47.5rem)'
  const [narrow, setNarrow] = useState(() => window.matchMedia?.(query).matches ?? false)
  useEffect(() => {
    const media = window.matchMedia?.(query)
    if (!media) return
    const change = () => setNarrow(media.matches)
    media.addEventListener('change', change)
    return () => media.removeEventListener('change', change)
  }, [])
  return narrow
}

const localToday = (): Day => {
  const now = new Date()
  return [now.getFullYear(), now.getMonth() + 1, now.getDate()].map((part) => String(part).padStart(2, '0')).join('-')
}

/** Kalendarz premier: najbliższe 30 dni albo jeden miesiąc. Wszystkie wybory są w adresie, więc link do widoku można wysłać dalej. */
export function Calendar() {
  const { t, i18n } = useTranslation()
  const { language } = i18n
  const narrow = useNarrow()
  const [whole, setWhole] = useState<Day[]>([])
  const { values, change } = useFilters(names)
  const one = (name: (typeof names)[number]) => values[name][0] ?? ''
  const dated = /^(19|20|21)\d\d-(0[1-9]|1[0-2])$/.test(one('month'))
  const month = dated ? one('month') : localToday().slice(0, 7)
  const type = (['movie', 'series'] as const).find((kind) => kind === one('type')) ?? 'all'
  // Adres z miesiącem i bez widoku to stary link do kratek.
  const asked = views.find((name) => name === one('view')) ?? (dated ? 'month' : 'next')
  const view = narrow && asked === 'month' ? 'list' : asked
  // Stare adresy miały dwa osobne pola. Oba naraz dalej zawężają razem.
  const quick = quickChoices.find((name) => name === one('show')) ?? (one('tracked') ? 'tracked' : one('mine') ? 'here' : 'all')
  const weeks = weeksOf(month)
  const [from, to] = view === 'next' ? [localToday(), addDays(localToday(), nextDays)] : [weeks[0][0], weeks.at(-1)![6]]
  const { data, alert } = useLoad<CalendarData>(`/api/calendar?from=${from}&to=${to}&lang=${language}`, true)

  const titles = new Map(data?.titles.map((title) => [title.mediaId, title]))
  /** Filtry wspólne dla dat i dla tytułów bez dnia. */
  const pass = (mediaId: string, kinds: string[], tracked: boolean) => {
    const title = titles.get(mediaId)
    return (
      !!title &&
      (type === 'all' || title.type === type) &&
      (!one('kind') || kinds.includes(one('kind'))) &&
      (!one('genre') || title.genreKeys.includes(one('genre'))) &&
      (!one('country') || title.countries.includes(one('country'))) &&
      (!one('tracked') || tracked) &&
      (!one('mine') || title.mine)
    )
  }
  const join = <T extends { mediaId: string }>(entry: T) => ({ ...entry, title: titles.get(entry.mediaId)! })
  // Odcinki nie mają kraju, więc wybór miejsca ich nie ukrywa.
  const here = (data?.entries ?? []).filter((entry) => pass(entry.mediaId, entry.kinds, entry.tracked) && (!one('place') || entry.places.length === 0 || entry.places.includes(one('place'))))
  const entries: Entry[] = here.filter((entry) => fits(quick, entry, titles.get(entry.mediaId)!.mine)).map(join)
  const undatedFits = { all: () => true, tracked: (entry: { tracked: boolean }) => entry.tracked, here: (entry: { mediaId: string }) => titles.get(entry.mediaId)!.mine }
  const undated = (data?.undated ?? []).filter((entry) => pass(entry.mediaId, [entry.kind], entry.tracked) && (quick === 'all' || quick === 'tracked' || quick === 'here') && undatedFits[quick](entry)).map(join)
  const days = new Map<Day, Entry[]>()
  for (const entry of entries) days.set(entry.day, [...(days.get(entry.day) ?? []), entry])
  const listed = [...days].filter(([day]) => view === 'next' || day.startsWith(month))
  const unknown = here.filter((entry) => fits('all', entry, false) && atHome(entry) && entry.services.length === 0 && !entry.subscribed).length

  // Wartości do wyboru z tego, co jest w tym okresie, i zawsze ta wybrana, żeby dało się ją zdjąć.
  const genres = new Map(data?.titles.flatMap((title) => title.genreKeys.map((key, index) => [key, genreName(t, key, title.genres[index] ?? key)] as const)))
  if (one('genre') && !genres.has(one('genre'))) genres.set(one('genre'), genreName(t, one('genre'), one('genre')))
  const countries = new Map([...(data?.titles.flatMap((title) => title.countries) ?? []), ...values.country].map((code) => [code, countryName(code, language)]))
  const places = [...new Set(['world', ...(data?.countries ?? []), ...values.place])]
  const select = (name: 'kind' | 'genre' | 'country' | 'place', label: string, items: [string, string][]) => (
    <Select label={label} value={one(name)} options={[{ value: '', label: t('filters.any') }, ...items.map(([value, text]) => ({ value, label: text }))]} onChange={(event) => change({ [name]: [event.target.value] })} />
  )
  const byName = (items: Map<string, string>) => [...items].sort((a, b) => a[1].localeCompare(b[1], language))
  const picked = (['type', 'kind', 'genre', 'country', 'place'] as const).filter((name) => one(name)).length
  const narrowed = quick !== 'all' || picked > 0
  const filters = (
    <>
      <KindTabs kind={type} onKind={(next) => change({ type: next === 'all' ? [] : [next] })} />
      <FilterRow>
        {select('place', t('calendar.place'), places.map((place) => [place, place === 'world' ? t('calendar.worldPremiere') : countryName(place, language)]))}
        {select('kind', t('calendar.kind'), premiereKinds.map((kind) => [kind, t(`calendar.names.${kind}`)]))}
        {select('genre', t('filters.genre'), byName(genres))}
        {select('country', t('filters.country'), byName(countries))}
      </FilterRow>
    </>
  )
  const shown = view === 'month' ? entries : listed.flatMap(([, list]) => list)
  const has = (source: string) => shown.some((entry) => entry.source === source) || undated.some((entry) => entry.source === source)

  return (
    <>
      <Heading level={2} text={t('calendar.title')}>
        <Link to="/tracked">{t('tracking.title')}</Link>
      </Heading>
      <div className={styles.quick}>
        <Tabs label={t('calendar.quick')} value={quick} options={quickChoices.map((value) => ({ value, label: t(`calendar.show.${value}`) }))} onChange={(next) => change({ show: next === 'all' ? [] : [next], tracked: [], mine: [] })} />
      </div>
      <Tabs
        label={t('calendar.view')}
        value={view}
        options={views.filter((value) => !narrow || value !== 'month').map((value) => ({ value, label: t(narrow && value === 'list' ? 'calendar.views.month' : `calendar.views.${value}`) }))}
        onChange={(next) => change({ view: next === 'next' ? [] : [next], ...(next === 'next' && { month: [] }) })}
      />
      {view === 'next' ? (
        <h3 className={styles.hidden}>{t('calendar.nextDays', { count: nextDays })}</h3>
      ) : (
        <div className={styles.bar}>
          <Button kind="secondary" aria-label={`${t('calendar.previous')}: ${monthName(addMonths(month, -1), language)}`} onClick={() => change({ month: [addMonths(month, -1)], view: [view] })}>
            {t('calendar.previous')}
          </Button>
          <h3 aria-live="polite">{monthName(month, language)}</h3>
          <Button kind="secondary" aria-label={`${t('calendar.following')}: ${monthName(addMonths(month, 1), language)}`} onClick={() => change({ month: [addMonths(month, 1)], view: [view] })}>
            {t('calendar.following')}
          </Button>
          {data && month !== data.today.slice(0, 7) && (
            <Button kind="link" onClick={() => change({ month: [], view: [view] })}>
              {t('calendar.today')}
            </Button>
          )}
        </div>
      )}
      {narrow ? (
        <details className={styles.filters} open={picked > 0 || undefined}>
          <summary>{picked > 0 ? `${t('filters.title')} (${picked})` : t('filters.title')}</summary>
          {filters}
        </details>
      ) : (
        filters
      )}
      {alert}
      {quick === 'mine' && data && (
        <p>
          {data.subscriptions && unknown > 0 && `${t('calendar.unknownPlatform', { count: unknown })} `}
          <Link to="/account#subscriptions">{t(data.subscriptions ? 'subscriptions.change' : 'subscriptions.first')}</Link>
        </p>
      )}
      {quick === 'later' && <p>{t('calendar.laterHint')}</p>}
      {data?.more && <Message kind="warning">{t('calendar.tooMany')}</Message>}
      {data && view === 'month' && <Month month={month} weeks={weeks} days={days} today={data.today} />}
      {data && listed.length === 0 && (
        <Empty picture="nothing" text={t(narrowed ? 'calendar.nothingFiltered' : 'calendar.nothing')}>
          {narrowed && (
            <Button kind="secondary" onClick={() => change({ show: [], type: [], kind: [], genre: [], country: [], place: [], tracked: [], mine: [] })}>
              {t('filters.clear')}
            </Button>
          )}
        </Empty>
      )}
      {data &&
        view !== 'month' &&
        listed.map(([day, list]) => {
          // Kto sam wybrał „świat”, widzi od razu wszystko.
          const extra = one('place') === 'world' ? [] : list.filter((entry) => entry.worldOnly).slice(fewWorld)
          const open = whole.includes(day)
          return (
            <section key={day} className={styles.day} data-today={day === data.today || undefined}>
              <h4>
                {longDay(day, language)} {day === data.today && <Badge tone="accent">{t('calendar.isToday')}</Badge>}
              </h4>
              <ul className={styles.list}>
                {(open ? list : list.filter((entry) => !extra.includes(entry))).map((entry) => (
                  <Row key={`${entry.mediaId} ${entry.season}`} title={entry.title} tracked={entry.tracked} text={[t(`kinds.one.${entry.title.type}`), ...entryText(t, language, entry), sourceText(t, entry.source)]}>
                    {entry.services.length > 0 && <ServiceLogos label={t('calendar.platform')} services={entry.services} />}
                    {entry.subscribed && <Badge tone="good">{t('subscriptions.own')}</Badge>}
                    <Here entry={entry} />
                  </Row>
                ))}
              </ul>
              {extra.length > 0 && (
                <Button kind="link" aria-expanded={open} aria-label={`${t(open ? 'calendar.lessWorld' : 'calendar.moreWorld', { count: extra.length })}: ${longDay(day, language)}`} onClick={() => setWhole(open ? whole.filter((other) => other !== day) : [...whole, day])}>
                  {t(open ? 'calendar.lessWorld' : 'calendar.moreWorld', { count: extra.length })}
                </Button>
              )}
            </section>
          )
        })}
      {undated.length > 0 && (
        <section className={styles.day}>
          <h4>{t('calendar.undated', { year: undated[0].year })}</h4>
          <p>{t('calendar.undatedHint')}</p>
          <ul className={styles.list}>
            {undated.map((entry) => (
              <Row key={`${entry.mediaId} ${entry.kind}`} title={entry.title} tracked={entry.tracked} text={[someday(entry, language), t(`calendar.names.${entry.kind}`), sourceText(t, entry.source)]}>
                {entry.title.mine && <Badge tone="good">{t('calendar.here')}</Badge>}
              </Row>
            ))}
          </ul>
        </section>
      )}
      {data && <p className={styles.note}>{t(data.tmdb ? 'calendar.about' : 'calendar.aboutOff', { countries: placesText(t, language, data.countries) })}</p>}
      {has('tmdb') && <VodSource />}
      {has('tvdb') && <TvdbSource />}
    </>
  )
}

/** Czy to już jest na serwerach tej osoby. Przy odcinkach z jednego dnia może być część. */
function Here({ entry, plain = false }: { entry: Entry; plain?: boolean }) {
  const { t } = useTranslation()
  if (entry.here === 0) return null
  const text = entry.here < entry.count ? t('calendar.partly', { here: entry.here, count: entry.count }) : t('calendar.here')
  // W wąskiej kratce miesiąca ramka się nie mieści.
  return plain ? <b>{text}</b> : <Badge tone="good">{text}</Badge>
}

function Row({ title, tracked, text, children }: { title: CalendarTitle; tracked: boolean; text: (string | null)[]; children: ReactNode }) {
  const { t } = useTranslation()
  return (
    <li>
      <Cover url={title.coverUrl} />
      <div className={styles.text}>
        <Link to={`/movies/${title.mediaId}`}>{title.title}</Link>
        <span>{text.filter(Boolean).join(' · ')}</span>
        <div className={styles.badges}>
          {children}
          {tracked && <Badge tone="accent">{t('tracking.on')}</Badge>}
        </div>
      </div>
    </li>
  )
}

function Month({ month, weeks, days, today }: { month: string; weeks: Day[][]; days: Map<Day, Entry[]>; today: Day }) {
  const { t, i18n } = useTranslation()
  const [open, setOpen] = useState<Day[]>([])
  return (
    <div className={styles.scroll}>
      <table className={styles.month}>
        <caption className={styles.hidden}>{monthName(month, i18n.language)}</caption>
        <thead>
          <tr>
            {weeks[0].map((day) => (
              <th key={day} scope="col" abbr={weekday(day, i18n.language, 'long')}>
                {weekday(day, i18n.language)}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {weeks.map((week) => (
            <tr key={week[0]}>
              {week.map((day) => {
                const list = days.get(day) ?? []
                const shown = open.includes(day) || list.length <= fewEntries + 1 ? list : list.slice(0, fewEntries)
                return (
                  <td key={day} data-other={!day.startsWith(month) || undefined} aria-current={day === today ? 'date' : undefined}>
                    <time dateTime={day}>{Number(day.slice(8))}</time>
                    {list.length > 0 && (
                      <ul>
                        {shown.map((entry) => (
                          <li key={`${entry.mediaId} ${entry.season}`} data-tracked={entry.tracked || undefined}>
                            <Link to={`/movies/${entry.mediaId}`}>{entry.title.title}</Link>
                            <span>{[...entryText(t, i18n.language, entry), ...entry.services.map(({ name }) => name)].join(' · ')}</span>
        {entry.subscribed && <b>{t('subscriptions.own')}</b>}
                            <Here entry={entry} plain />
                            {entry.tracked && <span className={styles.hidden}>{t('tracking.on')}</span>}
                          </li>
                        ))}
                      </ul>
                    )}
                    {shown.length < list.length && (
                      <Button kind="link" aria-label={`${t('calendar.moreThatDay', { count: list.length - shown.length })}: ${longDay(day, i18n.language)}`} onClick={() => setOpen([...open, day])}>
                        {t('calendar.moreThatDay', { count: list.length - shown.length })}
                      </Button>
                    )}
                  </td>
                )
              })}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
