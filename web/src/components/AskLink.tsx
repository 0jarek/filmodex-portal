import { Link } from 'react-router'
import styles from './AskLink.module.css'
import buttons from './Button.module.css'

interface Props {
  /** Co już wiadomo: tytuł z katalogu, film z TMDB albo sezon. Bez tego otwiera się pusty formularz. */
  media?: string
  movie?: number
  /** Link do TMDB albo IMDb, złożony przez portal z numeru. */
  link?: string
  season?: number
  text: string
  /** Nazwa dla czytnika, gdy na ekranie jest kilka takich przycisków. */
  label?: string
  main?: boolean
}

/** Prośba tam, gdzie widać brak. Prowadzi do formularza z wypełnionym tytułem. */
export function AskLink({ media, movie, link, season, text, label, main }: Props) {
  const known = Object.entries({ media, movie, link, season }).flatMap(([name, value]) => (value === undefined ? [] : [[name, String(value)]]))
  return (
    <Link to={`/requests/new${known.length > 0 ? `?${new URLSearchParams(known)}` : ''}`} aria-label={label} className={`${buttons.button} ${main ? buttons.primary : buttons.secondary} ${styles.ask}`}>
      {text}
    </Link>
  )
}
