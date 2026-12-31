import { useEffect, useId, useRef, useState, type FormEvent, type KeyboardEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useLocation, useNavigate } from 'react-router'
import { api } from '../api'
import { Button } from './Button'
import { Cover } from './Cover'
import { PersonFace } from './PersonFace'
import { personPath, type PersonRef } from './PersonLink'
import { type Understood, manualFilters, phrasePath, resultsQuery, searchPath, useMySearches } from '../searches'
import styles from './SearchBox.module.css'

interface Suggestions {
  total: number
  movies: { mediaId: string; type: 'movie' | 'series'; title: string; year: number | null; coverUrl: string | null; person: string | null }[]
  /** Osoby, dzięki którym tytuły pasują. */
  people: PersonRef[]
}

const minLength = 2
const delay = 250

/** Podpowiedzi po krótkiej przerwie w pisaniu. Nowe zapytanie anuluje poprzednie, a błąd po prostu nie daje podpowiedzi. */
function useSuggestions(typed: string, language: string) {
  const query = typed.trim()
  const path = query.length < minLength ? '' : `/api/movies/suggest?${new URLSearchParams({ lang: language, q: query })}`
  const [found, setFound] = useState<{ path: string; data: Suggestions }>()
  useEffect(() => {
    if (!path) return
    const request = new AbortController()
    const timer = setTimeout(() => {
      api<Suggestions>('GET', path, undefined, request.signal).then(
        (data) => !request.signal.aborted && setFound({ path, data }),
        () => undefined,
      )
    }, delay)
    return () => {
      clearTimeout(timer)
      request.abort()
    }
  }, [path])
  return found && found.path === path ? found.data : undefined
}

const catalogs = ['/movies', '/series', '/search']

/**
 * Jedyna wyszukiwarka w portalu. Szuka filmów i seriali razem, a w katalogu zachowuje ręcznie włączone filtry.
 * API zamienia wpisane zdanie na filtry. Gdy się nie uda, szukamy wpisanych słów.
 */
export function SearchBox() {
  const { t, i18n } = useTranslation()
  const { pathname, search } = useLocation()
  const navigate = useNavigate()
  const id = useId()
  const inCatalog = catalogs.includes(pathname)
  const params = new URLSearchParams(inCatalog ? search : '')
  const shown = params.get('phrase') ?? params.get('q') ?? ''
  const [text, setText] = useState(shown)
  const [open, setOpen] = useState(false)
  const [active, setActive] = useState(-1)
  const suggestions = useSuggestions(open ? text : '', i18n.language)
  const movies = suggestions?.movies ?? []
  // Osoby są pod tytułami i mają własne strony.
  const people = suggestions?.people ?? []
  // Puste pole podpowiada własne wyszukiwania.
  const { searches } = useMySearches(open && text === '')
  const mine = text === '' && searches ? [...searches.saved, ...searches.recent] : []
  const items = text === '' ? mine.length : movies.length + people.length
  const visible = open && items > 0
  const input = useRef<HTMLInputElement>(null)

  // Wstecz, zdjęcie etykiety i zmiana ekranu zmieniają też tekst w polu.
  // Nie przy pierwszym wyświetleniu, bo skasowałoby to, co ktoś już zaczął wpisywać.
  const place = `${pathname} ${shown}`
  const last = useRef(place)
  useEffect(() => {
    if (last.current === place) return
    last.current = place
    setText(shown)
    setOpen(false)
    setActive(-1)
  }, [place, shown])

  // Na małym ekranie lista się przewija, więc wybrana pozycja musi być widoczna.
  useEffect(() => {
    if (active >= 0) document.getElementById(`${id}-${active}`)?.scrollIntoView({ block: 'nearest' })
  }, [active, id])

  const close = () => {
    setOpen(false)
    setActive(-1)
    // Na telefonie chowa klawiaturę, która zasłaniałaby wyniki.
    input.current?.blur()
  }
  const showResults = async () => {
    const phrase = text.trim()
    const manual = manualFilters(params)
    close()
    if (!phrase) return navigate({ pathname: '/search', search: manual.toString() })
    const understood = await api<Understood>('GET', phrasePath(phrase)).catch(() => undefined)
    const query = resultsQuery(phrase, understood, manual)
    void api('POST', '/api/searches', { query, phrase }).catch(() => undefined)
    return navigate({ pathname: '/search', search: query })
  }
  const choose = (index: number) => {
    if (index < 0 || index >= items) return void showResults()
    close()
    if (text === '') return void navigate(searchPath(mine[index].query))
    setText('')
    void navigate(index < movies.length ? `/movies/${movies[index].mediaId}` : personPath(people[index - movies.length]))
  }
  const submit = (event: FormEvent) => {
    event.preventDefault()
    choose(visible ? active : -1)
  }
  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape' && visible) {
      event.preventDefault() // Pierwszy Escape zamyka listę, a dopiero następny czyści pole.
      setOpen(false)
      setActive(-1)
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault()
      if (!visible) return setOpen(true)
      // Ostatnia pozycja to „pokaż wszystkie”, a -1 to samo pole.
      const count = items + 2
      setActive(((active + 1 + (event.key === 'ArrowDown' ? 1 : -1) + count) % count) - 1)
    }
  }
  const option = (index: number) => ({
    id: `${id}-${index}`,
    role: 'option' as const,
    'aria-selected': active === index,
    // Kliknięcie nie może najpierw zabrać fokusu z pola, bo lista by zniknęła.
    onMouseDown: (event: { preventDefault: () => void }) => event.preventDefault(),
    onClick: () => choose(index),
  })

  return (
    <form role="search" className={styles.search} onSubmit={submit}>
      <div className={styles.box}>
        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" aria-hidden="true">
          <circle cx="10.5" cy="10.5" r="6.5" />
          <path d="m15.5 15.5 5 5" />
        </svg>
        <input
          ref={input}
          type="search"
          role="combobox"
          aria-label={t('search.label')}
          aria-autocomplete="list"
          aria-expanded={visible}
          aria-controls={`${id}-list`}
          aria-activedescendant={visible && active >= 0 ? `${id}-${active}` : undefined}
          placeholder={t('search.placeholder')}
          autoComplete="off"
          enterKeyHint="search"
          maxLength={300}
          value={text}
          onChange={(event) => {
            setText(event.target.value)
            setOpen(true)
            setActive(-1)
          }}
          onFocus={() => setOpen(true)}
          onBlur={() => setOpen(false)}
          onKeyDown={onKeyDown}
        />
      </div>
      <Button>{t('search.submit')}</Button>
      <ul id={`${id}-list`} role="listbox" aria-label={t('search.suggestions')} hidden={!visible} className={styles.list}>
        {visible &&
          text === '' &&
          mine.map((item, index) => (
            <li key={item.id} {...option(index)} className={styles.mine}>
              <span>
                <b>{item.name ?? item.phrase}</b>
                <span>{t(item.name ? 'search.savedOne' : 'search.recentOne')}</span>
              </span>
            </li>
          ))}
        {visible &&
          text !== '' &&
          movies.map((movie, index) => (
            <li key={movie.mediaId} {...option(index)}>
              <Cover url={movie.coverUrl} />
              <span>
                <b>{movie.title}</b>
                <span>{[t(`kinds.one.${movie.type}`), movie.year, movie.person].filter(Boolean).join(' · ')}</span>
              </span>
            </li>
          ))}
        {visible &&
          text !== '' &&
          people.map((person, index) => (
            <li key={`${person.personId} ${person.name}`} {...option(movies.length + index)}>
              <PersonFace url={person.faceUrl} figure={person.figure} />
              <span>
                <b>{person.name}</b>
                <span>{t('search.person')}</span>
              </span>
            </li>
          ))}
        {visible && (
          <li {...option(items)} className={styles.all}>
            {t(text === '' ? 'search.manage' : 'search.all')}
          </li>
        )}
      </ul>
      <p role="status" className={styles.status}>
        {visible ? t('search.found', { count: items }) : ''}
      </p>
    </form>
  )
}
