import { useTranslation } from 'react-i18next'
import styles from './Rating.module.css'
import { SourceSign, useSaysName } from './SourceSign'

export interface RatingValue {
  value: number
  source: 'tmdb' | 'jellyfin' | 'community'
  /** Null, gdy źródło nie podaje liczby głosów. */
  votes: number | null
}

/** Ocena ze znakiem źródła. Podpis jest zawsze, a liczba głosów tylko na stronie tytułu. Z brief wąski ekran pokazuje sam znak, a nazwę źródła podaje czytnikowi. */
export function Rating({ rating, small, brief }: { rating: RatingValue | null | undefined; small?: boolean; brief?: boolean }) {
  const { t, i18n } = useTranslation()
  const saysName = useSaysName(rating?.source ?? '')
  if (!rating) return null
  const { source } = rating
  const value = rating.value.toLocaleString(i18n.language, { minimumFractionDigits: 1, maximumFractionDigits: 1 })
  const name = t(`rating.${source}`, { context: small ? 'short' : undefined })
  return (
    <span className={small ? `${styles.rating} ${styles.small}` : styles.rating}>
      <span className={styles.hidden}>{t('rating.label')}</span>
      <SourceSign source={source} alt={saysName ? name : ''} />
      <b>{value}</b>
      <small>
        {!saysName && (brief ? <span className={styles.brief}>{name}</span> : name)}
        {!small && rating.votes !== null && `${saysName ? '' : brief ? ' · ' : ', '}${t('rating.votes', { count: rating.votes, number: rating.votes.toLocaleString(i18n.language) })}`}
      </small>
    </span>
  )
}
