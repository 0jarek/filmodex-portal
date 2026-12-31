import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { AddToList } from './AddToList'
import { AskTitle, type Asking } from './AskTitle'
import { Badge } from './Badge'
import buttons from './Button.module.css'
import { Cover } from './Cover'
import { OwnRating } from './Face'
import styles from './MovieCard.module.css'
import { QualityStrip } from './Quality'
import { SourceScore } from './SourceSign'
import type { Community } from '../mine'
import { PersonLink, type PersonRef } from './PersonLink'
import type { Score } from '../ratings'
import { Rating, type RatingValue } from './Rating'
import { SelectMovie } from './RefreshBar'
import type { ShownService } from '../subscriptions'
import { WatchButton } from './WatchButton'

/** Najlepsza kopia. W serialu to jakość większości odcinków, a part to lepsza, którą ma tylko część z nich. */
export interface BestCopy {
  server: string
  serverId?: string
  /** Pozostałe moje serwery z tym tytułem. */
  others?: string[]
  width: number | null
  height: number | null
  part?: { width: number | null; height: number | null } | null
}

export interface MovieTile extends Asking {
  mediaId: string
  type: 'movie' | 'series'
  /** Na liście z filmami i serialami rodzaj jest podpisany. */
  labelled?: boolean
  title: string
  originalTitle: string | null
  year: number | null
  genres: string[]
  genreKeys: string[]
  serverCount: number
  best: BestCopy | null
  onVod: boolean
  /** Moje subskrypcje, w których jest ten tytuł: najwyżej dwie do pokazania i ile jest razem. Null, gdy w żadnej. */
  subscribed?: { services: ShownService[]; count: number } | null
  rating: RatingValue | null
  /** Oceny z wybranych źródeł. Zastępują zwykłe, żeby było widać, według czego lista jest ułożona. */
  chosen?: Score['ratings']
  /** Średnia głosów z portalu. Null, gdy nikt nie głosował. */
  community?: Community | null
  /** Moja ocena. Widzę ją tylko ja. */
  myRating?: number | null
  coverUrl: string | null
  isAnnouncement: boolean
  isHidden: boolean
  saved: boolean
  /** Co z moją historią. */
  seen?: 'watched' | 'progress' | null
  /** Dlaczego tytuł pasuje, gdy wpisanych słów nie ma w tytule. */
  reason?: { kind: string; text: string | null; season: number | null; person?: PersonRef | null; collectionId?: number | null } | null
}

/** Rodzaj i rok. */
export function KindAndYear({ movie }: { movie: MovieTile }) {
  const { t } = useTranslation()
  return <span>{[movie.labelled && t(`kinds.one.${movie.type}`), movie.year].filter(Boolean).join(' · ')}</span>
}

/** Ukryty tytuł nie ma strony, więc nie jest linkiem. */
export function MovieLink({ movie, className, children }: { movie: MovieTile; className: string; children: ReactNode }) {
  if (movie.isHidden) return <div className={className}>{children}</div>
  return (
    // Odcinek prowadzi do serialu z otwartym sezonem.
    <Link to={`/movies/${movie.mediaId}${movie.reason?.kind === 'episode' && movie.reason.season !== null ? `?season=${movie.reason.season}` : ''}`} className={className}>
      {children}
    </Link>
  )
}

/** Ocena z zewnątrz i ocena społeczności, a po wyborze źródeł oceny z nich, i moja. Każda ma podpis. */
export function TileRatings({ movie }: { movie: MovieTile }) {
  if (movie.chosen)
    return (
      <>
        {movie.chosen.map((rating) => (
          <SourceScore key={rating.source} rating={rating} />
        ))}
        <OwnRating value={movie.myRating} />
      </>
    )
  return (
    <>
      <Rating rating={movie.rating} small />
      <Rating rating={movie.community && { ...movie.community, source: 'community' }} small />
      <OwnRating value={movie.myRating} />
    </>
  )
}

/** Informacja o ukryciu, zapowiedzi albo o tym, że już to oglądam. */
export function MovieNote({ movie }: { movie: MovieTile }) {
  const { t } = useTranslation()
  if (movie.isHidden) return <small>{t('watchlist.hidden')}</small>
  return (
    <>
      {movie.isAnnouncement && <Badge>{t('movie.announcement')}</Badge>}
      {movie.seen && <Badge tone={movie.seen === 'watched' ? 'good' : 'current'}>{t(movie.seen === 'watched' ? 'mine.watched' : 'mine.inProgress')}</Badge>}
    </>
  )
}

/** Dlaczego tytuł jest w wynikach, np. „Odcinek: Ozymandiasz”. Osoba i kolekcja prowadzą na swoją stronę, więc nie może to być w linku do tytułu. */
export function MatchReason({ movie }: { movie: MovieTile }) {
  const { t } = useTranslation()
  if (!movie.reason?.text) return null
  const { text, person, collectionId } = movie.reason
  return (
    <span className={styles.arrival}>
      <span>
        <b>{t(`search.reasons.${movie.reason.kind}`, { defaultValue: t('search.reasons.mixed') })}:</b>{' '}
        {person ? <PersonLink person={person}>{text}</PersonLink> : collectionId ? <Link to={`/collections/${collectionId}`}>{text}</Link> : text}
      </span>
    </span>
  )
}

/** Co i kiedy przybyło, np. „Sezon 2 · Odcinek 1, wczoraj”. */
export function Arrival({ when, what }: { when?: string | null; what?: string | null }) {
  const { t } = useTranslation()
  if (!when && !what) return null
  return (
    <span className={styles.arrival}>
      {what && <b>{what}</b>} {when && <span>{t('home.added', { when })}</span>}
    </span>
  )
}

/** Okładka z podpisem i paskiem jakości. W wierszach strony głównej jest bez przycisku listy. */
export function MovieCard({ movie, plain, when, what, onChanged }: { movie: MovieTile; plain?: boolean; when?: string | null; what?: string | null; onChanged?: () => Promise<void> }) {
  return (
    <div className={styles.card}>
      <MovieLink movie={movie} className={styles.tile}>
        <Cover url={movie.coverUrl} />
        <span className={styles.title}>{movie.title}</span>
        <span className={styles.year}>
          <KindAndYear movie={movie} />
          <TileRatings movie={movie} />
        </span>
        <Arrival when={when} what={what} />
        <QualityStrip movie={movie} />
      </MovieLink>
      <MatchReason movie={movie} />
      <MovieNote movie={movie} />
      <AskTitle mediaId={movie.mediaId} title={movie.title} state={movie} />
      {!plain && (
        <>
          <span className={buttons.pair}>
            <WatchButton mediaId={movie.mediaId} title={movie.title} saved={movie.saved} onChanged={onChanged} />
            {!movie.isHidden && <AddToList small mediaId={movie.mediaId} title={movie.title} />}
          </span>
          <SelectMovie mediaId={movie.mediaId} title={movie.title} />
        </>
      )}
    </div>
  )
}
