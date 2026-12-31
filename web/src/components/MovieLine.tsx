import { useTranslation } from 'react-i18next'
import type { TitlePerson } from './Cast'
import { Rating, type RatingValue } from './Rating'
import type { Season, Whole } from './Seasons'
import type { Trailer } from './TrailerLink'
import type { Server, Vod } from './WhereToWatch'
import type { CalendarEntry, Premiere, Undated } from '../calendar'
import { genreNames } from '../genres'

export interface MovieDetails {
  mediaId: string
  type: 'movie' | 'series'
  title: string
  saved: boolean
  originalTitle: string | null
  year: number | null
  endYear: number | null
  seriesStatus: 'continuing' | 'ended' | 'unreleased' | null
  isAnnouncement: boolean
  coverUrl: string | null
  runtimeMinutes: number | null
  rating: RatingValue | null
  countries: string[]
  detailsLanguage: string | null
  overview: string | null
  genres: string[]
  genreKeys: string[]
  ageRating: string | null
  people: TitlePerson[]
  /** Null, gdy film nie należy do kolekcji. */
  collection: { collectionId: number; name: string } | null
  trailer: Trailer | null
  servers: Server[]
  vod: Vod
  /** Null przy filmie. */
  seasons: Season[] | null
  whole: Whole | null
  /** same: sezony porównano z listą TVDB. different: lista ma inną numerację. */
  comparison: 'same' | 'different' | null
  /** Przy filmie wszystkie daty, a przy serialu najbliższa. Brak w starszym API. */
  premieres?: ({ role?: CalendarEntry['role']; service?: string | null } & ((Omit<Premiere, 'mediaId' | 'here'> & { month: number; year: number }) | (Undated & { day: null; season: number; first: number; last: number; count: number; country: string | null })))[]
}

/** Lata serialu. Przy trwającym ostatni odcinek nie oznacza końca. */
const years = ({ year, endYear, seriesStatus }: MovieDetails) =>
  year && seriesStatus === 'continuing' ? `${year}–` : year && endYear && endYear > year ? `${year}–${endYear}` : year

/** Najważniejsze dane tytułu w jednym wierszu. Na stronie tytułu ocena jest razem z innymi, więc tu jej nie ma. */
export function MovieLine({ movie, unrated }: { movie: MovieDetails; unrated?: boolean }) {
  const { t } = useTranslation()
  return (
    <>
      <p>
        {[movie.type === 'series' && t('kinds.one.series'), years(movie), movie.seriesStatus && t(`series.states.${movie.seriesStatus}`), movie.runtimeMinutes && t('movie.minutes', { count: movie.runtimeMinutes }), genreNames(t, movie).slice(0, 4).join(', ')]
          .filter(Boolean)
          .join(' · ')}
      </p>
      {!unrated && <Rating rating={movie.rating} />}
    </>
  )
}
