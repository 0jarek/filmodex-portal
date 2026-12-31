import { useEffect, useId, useRef, useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { linksText, partText, type Suggestion } from '../suggestions'
import { useAction } from '../useAction'
import { AskTitle } from './AskTitle'
import { Button } from './Button'
import { Cover } from './Cover'
import { KindAndYear, MovieLink, TileRatings, type MovieTile } from './MovieCard'
import { QualityStrip } from './Quality'
import styles from './SuggestionCard.module.css'
import { WatchButton } from './WatchButton'

/** Zapisuje „Nie interesuje mnie” (no), „Lubię” (like) albo cofa jedno i drugie. */
export const markTaste = (mediaId: string, kind: 'no' | 'like' | null) => api('PUT', '/api/suggestions/marks', { mediaId, kind })

/** Podpowiedź z powodem. Po „Nie interesuje mnie” znika od razu, a na jej miejscu zostaje przycisk cofnięcia. */
export function SuggestionCard({ suggestion }: { suggestion: Suggestion }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const why = useId()
  const [open, setOpen] = useState(false)
  const [hidden, setHidden] = useState(false)
  const button = useRef<HTMLButtonElement>(null)
  const changed = useRef(false)
  // Kto działa klawiaturą, zostaje w tym samym miejscu, choć przycisk się zmienił.
  useEffect(() => {
    // Dopiero po zapisie, bo wyłączony przycisk nie przyjmie fokusu.
    if (busy || !changed.current) return
    changed.current = false
    button.current?.focus()
  }, [hidden, busy])
  const { movie, reason, parts } = suggestion
  const hide = (next: boolean) =>
    run(async () => {
      await markTaste(movie.mediaId, next ? 'no' : null)
      changed.current = true
      setHidden(next)
    })

  if (hidden)
    return (
      <div className={`${styles.card} ${styles.gone}`}>
        <p role="status">{t('suggestions.hidden', { title: movie.title })}</p>
        <Button ref={button} kind="secondary" disabled={busy} aria-label={t('suggestions.undoTitle', { title: movie.title })} onClick={() => void hide(false)}>
          {t('suggestions.undo')}
        </Button>
        {alert}
      </div>
    )

  const texts = (up: boolean) => parts.filter((part) => part.up === up).map((part) => partText(t, i18n.language, part))
  const [helped, lowered] = [texts(true), texts(false)]
  const links = linksText(t, i18n.language, reason)
  return (
    <FilmCard movie={movie} reason={partText(t, i18n.language, reason)}>
      <div className={styles.actions}>
        <button type="button" className={styles.why} aria-expanded={open} aria-controls={why} aria-label={t('suggestions.whyTitle', { title: movie.title })} onClick={() => setOpen(!open)}>
          {t('suggestions.why')}
        </button>
        <Button ref={button} kind="secondary" disabled={busy} aria-label={t('suggestions.hideTitle', { title: movie.title })} onClick={() => void hide(true)}>
          {t('suggestions.hide')}
        </Button>
        <WatchButton mediaId={movie.mediaId} title={movie.title} saved={movie.saved} />
        <AskTitle mediaId={movie.mediaId} title={movie.title} state={movie} />
      </div>
      {alert}
      <div id={why} hidden={!open} className={styles.parts}>
        {open && (
          <>
            {links && <p>{links}</p>}
            {helped.length > 0 && (
              <>
                <h4>{t('suggestions.helped')}</h4>
                <ul>
                  {helped.map((text) => (
                    <li key={text}>{text}</li>
                  ))}
                </ul>
              </>
            )}
            {lowered.length > 0 && (
              <>
                <h4>{t('suggestions.lowered')}</h4>
                <ul>
                  {lowered.map((text) => (
                    <li key={text}>{text}</li>
                  ))}
                </ul>
              </>
            )}
            {!links && helped.length + lowered.length === 0 && <p>{t('suggestions.onlyReason')}</p>}
          </>
        )}
      </div>
    </FilmCard>
  )
}

/** Karta tytułu ze zdaniem pod spodem i tym, co da się z nim zrobić. */
export function FilmCard({ movie, reason, children }: { movie: MovieTile; reason?: string; children: ReactNode }) {
  return (
    <div className={styles.card}>
      <MovieLink movie={movie} className={styles.film}>
        <Cover url={movie.coverUrl} />
        <span>
          <b>{movie.title}</b>
          <KindAndYear movie={movie} />
          <span className={styles.ratings}>
            <TileRatings movie={movie} />
          </span>
        </span>
      </MovieLink>
      {reason && <p className={styles.reason}>{reason}</p>}
      {children}
      <QualityStrip movie={movie} />
    </div>
  )
}

/** Karty obok siebie, a na telefonie jedna pod drugą. */
export function FilmGrid<T extends { movie: MovieTile }>({ items, children }: { items: T[]; children: (item: T) => ReactNode }) {
  return (
    <ul className={styles.grid}>
      {items.map((item) => (
        <li key={item.movie.mediaId}>{children(item)}</li>
      ))}
    </ul>
  )
}

export const SuggestionGrid = ({ items }: { items: Suggestion[] }) => <FilmGrid items={items}>{(suggestion) => <SuggestionCard suggestion={suggestion} />}</FilmGrid>
