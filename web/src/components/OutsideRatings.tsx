import { useTranslation } from 'react-i18next'
import { nativeRating, sourceName, type OutsideRating } from '../ratings'
import type { Community } from '../mine'
import type { RatingValue } from './Rating'
import { useLoad } from '../useAction'
import { useRefill } from '../useRefill'
import styles from './OutsideRatings.module.css'
import { RatingCredits } from './RatingCredits'
import { SourceSign } from './SourceSign'

/** Wszystkie oceny tytułu: społeczności portalu, TMDB albo Jellyfina i z innych serwisów. Oceny, której nie ma, tu nie widać. Brakujące worker pobiera, gdy ktoś otworzy stronę, więc mogą dojść po chwili. */
export function OutsideRatings({ mediaId, main, community }: { mediaId: string; main: RatingValue | null; community?: Community | null }) {
  const { t, i18n } = useTranslation()
  const { data, reload } = useLoad<{ ratings: OutsideRating[]; waiting: boolean }>(`/api/movies/${mediaId}/ratings`)
  useRefill(data?.waiting ?? false, reload)
  // Oceny są dodatkiem, więc ich błąd nie zasłania strony.
  const outside = data?.ratings ?? []
  const ratings = [...(community ? [{ ...community, source: 'community', scale: 10, url: null }] : []), ...(main ? [{ ...main, scale: 10, url: null }] : []), ...outside]
  if (ratings.length === 0) return null
  const from = (origin: string) => outside.some((rating) => rating.origin === origin)
  return (
    <section aria-label={t('ratings.title')} className={styles.ratings}>
      <ul>
        {ratings.map((rating) => (
          <li key={rating.source}>
            <SourceSign source={rating.source} />
            {rating.url ? (
              <a href={rating.url} target="_blank" rel="noopener noreferrer">
                {sourceName(t, rating.source)}
              </a>
            ) : (
              <span className={styles.name}>{sourceName(t, rating.source)}</span>
            )}
            <b>{nativeRating(rating, i18n.language)}</b>
            {rating.votes !== null && <small>{t('rating.votes', { count: rating.votes, number: rating.votes.toLocaleString(i18n.language) })}</small>}
          </li>
        ))}
      </ul>
      <RatingCredits imdb={from('imdb')} mdblist={from('mdblist')} />
    </section>
  )
}
