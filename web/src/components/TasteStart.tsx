import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useLoad, useAction } from '../useAction'
import { Actions } from './Actions'
import { Button } from './Button'
import { Cover } from './Cover'
import { Heading } from './Heading'
import type { MovieTile } from './MovieCard'
import { markTaste } from './SuggestionCard'
import styles from './TasteStart.module.css'

interface Start {
  state: 'off' | 'ready'
  page: number
  more: boolean
  movies: MovieTile[]
  liked: MovieTile[]
}

/** Wybór kilku lubianych tytułów. Zaznacza sam gust: ani obejrzenie, ani ocena się nie zmieniają. */
export function TasteStart({ onDone }: { onDone: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [page, setPage] = useState(1)
  const [chosen, setChosen] = useState<Record<string, boolean>>({})
  const { data, alert: loadAlert } = useLoad<Start>(`/api/suggestions/start?lang=${i18n.language}&page=${page}`, true)
  if (!data || data.state === 'off') return loadAlert || null
  const toggle = (movie: MovieTile) =>
    run(async () => {
      const next = !chosen[movie.mediaId]
      await markTaste(movie.mediaId, next ? 'like' : null)
      setChosen((before) => ({ ...before, [movie.mediaId]: next }))
    })
  const count = Object.values(chosen).filter(Boolean).length
  return (
    <section aria-label={t('suggestions.start.title')} className={styles.start}>
      <Heading level={3} text={t('suggestions.start.title')} />
      <p>{t('suggestions.start.text')}</p>
      <ul className={styles.grid}>
        {/* Bez wyłączania na czas zapisu: wyłączony przycisk gubi miejsce klawiatury i szybkie wskazanie kolejnego tytułu. */}
        {data.movies.map((movie) => (
          <li key={movie.mediaId}>
            <button type="button" className={styles.pick} aria-pressed={!!chosen[movie.mediaId]} onClick={() => void toggle(movie)}>
              <Cover url={movie.coverUrl} />
              <span>
                <b>{movie.title}</b> {movie.year}
              </span>
              <span className={styles.mark}>{t(chosen[movie.mediaId] ? 'suggestions.start.liked' : 'suggestions.start.like')}</span>
            </button>
          </li>
        ))}
      </ul>
      {alert || loadAlert}
      <Actions>
        <Button disabled={busy || count === 0} onClick={() => void run(onDone)}>
          {t('suggestions.start.show')}
        </Button>
        {(data.more || page > 1) && (
          <Button kind="secondary" disabled={busy} onClick={() => setPage(data.more ? page + 1 : 1)}>
            {t('suggestions.start.others')}
          </Button>
        )}
        <p role="status">{count > 0 && t('suggestions.start.count', { count })}</p>
      </Actions>
    </section>
  )
}
