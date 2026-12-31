import { useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { formatDay } from '../format'
import { useAction } from '../useAction'
import { AskLink } from './AskLink'
import { AskTitle } from './AskTitle'
import { Badge } from './Badge'
import { Button } from './Button'
import styles from './CollectionPart.module.css'
import { Cover } from './Cover'
import type { MovieTile } from './MovieCard'
import { QualityStrip } from './Quality'

export interface Part {
  title: string | null
  year: number | null
  released: string | null
  /** here: na moim serwerze, catalog: tylko w katalogu, missing: nigdzie, announced: przed premierą. */
  state: 'here' | 'catalog' | 'missing' | 'announced'
  /** Numer filmu w TMDB. Null, gdy portal go nie zna. */
  tmdbId?: number | null
  /** Dalsze pola mają tylko kolekcje „na podstawie”. Link do prośby o tytuł spoza katalogu. */
  link?: string | null
  type?: 'movie' | 'series'
  original?: boolean
  itemId?: number
  canTrack?: boolean
  watched: boolean
  movie: MovieTile | null
}

/** Część z katalogu jest linkiem. Pozostałych portal nie ma, więc nie ma dokąd prowadzić. O każdą, której nie mam, można poprosić, także przed premierą. */
export function PartLink({ part, className, children }: { part: Part; className?: string; children: ReactNode }) {
  const { t } = useTranslation()
  return (
    <>
      {part.movie ? (
        <Link to={`/movies/${part.movie.mediaId}`} className={className}>
          {children}
        </Link>
      ) : (
        <div className={className}>{children}</div>
      )}
      {part.state !== 'here' && (part.movie || part.tmdbId || part.link) && (
        <div className={styles.ask}>
          {part.movie ? (
            <AskTitle mediaId={part.movie.mediaId} title={part.movie.title} state={part.movie} />
          ) : (
            <AskLink {...(part.link ? { link: part.link } : { movie: part.tmdbId! })} text={t('requests.send')} label={`${t('requests.send')}: ${part.title ?? t('collections.untitled')}`} />
          )}
          {!part.movie && part.canTrack && <TrackMissing part={part} />}
        </div>
      )}
    </>
  )
}

/** „Śledź” przy tytule spoza katalogu. Dopiero kliknięcie dodaje go do katalogu, więc stanu śledzenia nie ma o co pytać. */
function TrackMissing({ part }: { part: Part }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const [done, setDone] = useState(false)
  if (done) return <span role="status">{t('works.tracked')}</span>
  return (
    <>
      <Button
        kind="secondary"
        disabled={busy}
        aria-label={`${t('tracking.start')}: ${part.title ?? t('collections.untitled')}`}
        onClick={() =>
          void run(async () => {
            await api('PUT', '/api/tracking', { workItem: part.itemId })
            setDone(true)
          })
        }
      >
        {t('tracking.start')}
      </Button>
      {alert}
    </>
  )
}

/** Okładka z numerem części. Brakująca jest pustą ramką. */
export function PartCover({ part, number }: { part: Part; number: number }) {
  return (
    <div className={part.movie ? styles.cover : `${styles.cover} ${styles.absent}`}>
      <Cover url={part.movie?.coverUrl ?? null} />
      {part.original === undefined && (
        <span className={styles.number} aria-hidden="true">
          {number}
        </span>
      )}
    </div>
  )
}

export function PartText({ part }: { part: Part }) {
  const { t, i18n } = useTranslation()
  const tones = { here: 'good', catalog: 'neutral', missing: 'neutral', announced: 'current' } as const
  return (
    <div className={styles.text}>
      <b>{part.title ?? t('collections.untitled')}</b>
      <span className={styles.year}>{part.state === 'announced' && part.released ? t('collections.premiere', { date: formatDay(part.released, i18n.language) }) : part.year}</span>
      <span className={styles.states}>
        <Badge tone={tones[part.state]}>{t(`collections.states.${part.state}`)}</Badge>
        {part.original && <Badge tone="current">{t('works.original')}</Badge>}
        {part.type === 'series' && <Badge>{t('works.series')}</Badge>}
        {part.watched && <Badge tone="good">{t('mine.watched')}</Badge>}
      </span>
      {part.movie && part.state === 'here' && <QualityStrip movie={part.movie} />}
    </div>
  )
}
