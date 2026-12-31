import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Checkbox } from '../components/Field'
import { MovieLink, type MovieTile } from '../components/MovieCard'
import { markTaste } from '../components/SuggestionCard'
import { Section } from '../components/Section'
import { useAction, useLoad } from '../useAction'
import styles from './SuggestionChoice.module.css'

interface Choice {
  enabled: boolean
  hidden: MovieTile[]
  liked: MovieTile[]
}

/** Wyłącznik podpowiedzi oraz listy tytułów, które ta osoba ukryła albo wskazała jako lubiane. */
export function SuggestionChoice() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<Choice>(`/api/suggestions/settings?lang=${i18n.language}`)
  if (!data) return loadAlert || null
  const marked = data.hidden.length + data.liked.length
  const toggle = () =>
    run(async () => {
      if (data.enabled && marked > 0 && !window.confirm(t('suggestions.choice.confirm', { count: marked }))) return
      await api('PUT', '/api/suggestions/settings', { enabled: !data.enabled })
      await reload()
    })
  const remove = (movie: MovieTile) =>
    run(async () => {
      await markTaste(movie.mediaId, null)
      await reload()
    })
  const list = (title: string, movies: MovieTile[], label: string) =>
    movies.length > 0 && (
      <details>
        <summary>
          {title} ({movies.length.toLocaleString(i18n.language)})
        </summary>
        <ul className={styles.list}>
          {movies.map((movie) => (
            <li key={movie.mediaId}>
              <MovieLink movie={movie} className={styles.title}>
                {movie.title} {movie.year && `(${movie.year})`}
              </MovieLink>
              <Button kind="secondary" disabled={busy} aria-label={`${label}: ${movie.title}`} onClick={() => void remove(movie)}>
                {label}
              </Button>
            </li>
          ))}
        </ul>
      </details>
    )
  return (
    <Section id="suggestions">
      <Card>
        <h2>{t('suggestions.choice.title')}</h2>
        <p>{t('suggestions.choice.hint')}</p>
        <Checkbox label={t('suggestions.choice.enable')} checked={data.enabled} disabled={busy} onChange={() => void toggle()} />
        {alert}
        <p role="status">{t(data.enabled ? 'suggestions.choice.on' : 'suggestions.choice.off')}</p>
        {data.enabled && <Link to="/suggestions">{t('suggestions.choice.open')}</Link>}
        {list(t('suggestions.choice.hidden'), data.hidden, t('suggestions.choice.show'))}
        {list(t('suggestions.choice.liked'), data.liked, t('suggestions.choice.unlike'))}
      </Card>
    </Section>
  )
}
