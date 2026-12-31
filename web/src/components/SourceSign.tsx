import { useTranslation } from 'react-i18next'
// Pliki ze stron tych usług, bez zmian. Pozostałe mają znak narysowany dla Filmodexu (signs.ts).
import jellyfin from '../assets/jellyfin.svg?no-inline'
import tmdb from '../assets/tmdb-short.svg?no-inline'
import { nativeRating, sourceName, type SourceRating } from '../ratings'
import { signs, useSigns } from '../signs'
import styles from './SourceSign.module.css'

const logos: Record<string, string> = { tmdb, jellyfin }

/** Znak źródła oceny. Czytnik ekranu go pomija, bo nazwa jest obok. alt podaje się tylko wtedy, gdy nazwy obok nie ma. */
export function SourceSign({ source, alt = '', slot }: { source: string; alt?: string; slot?: boolean }) {
  const { t } = useTranslation()
  const own = useSigns().signs.find((sign) => sign.source === source)?.image
  const sign = signs[source]
  const title = sourceName(t, source)
  const image = own ?? logos[source]
  const picture = image ? (
    <img src={image} alt={alt} title={title} className={own ? `${styles.sign} ${styles.own}` : styles.sign} data-source={source} />
  ) : sign ? (
    <span aria-hidden="true" title={title} className={styles.sign} style={{ background: sign.color }}>
      <svg viewBox="0 0 32 32" fill="currentColor" fillRule="evenodd">
        {sign.shapes.map((shape) => (
          <path key={shape} d={shape} />
        ))}
      </svg>
    </span>
  ) : null
  return slot ? <span className={styles.slot}>{picture}</span> : picture
}

/** Logo TMDB samo jest nazwą, więc obok niego jej nie powtarzamy. Obrazek administratora może nie mieć napisu. */
export function useSaysName(source: string) {
  const { signs: own } = useSigns()
  return source === 'tmdb' && !own.some((sign) => sign.source === source)
}

/** Znak, ocena w skali źródła i nazwa: tak samo na kafelku i w rankingu. Z even oceny pod sobą zaczynają się w jednej linii. */
export function SourceScore({ rating, even, votes }: { rating: SourceRating; even?: boolean; votes?: boolean }) {
  const { t, i18n } = useTranslation()
  const name = sourceName(t, rating.source)
  const saysName = useSaysName(rating.source)
  const count = votes && rating.votes !== null && t('rating.votes', { count: rating.votes, number: rating.votes.toLocaleString(i18n.language) })
  const text = [!saysName && name, count].filter(Boolean).join(', ')
  return (
    <span className={even ? `${styles.score} ${styles.even}` : styles.score}>
      <SourceSign source={rating.source} alt={saysName ? name : ''} slot={even} />
      <b>{nativeRating(rating, i18n.language)}</b>
      {text && <span>{text}</span>}
    </span>
  )
}
