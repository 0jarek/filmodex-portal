import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import type { ReactNode } from 'react'
import { useSkin } from '../useSkin'
import { Badge } from './Badge'
import { Cover } from './Cover'

export interface RequestTitle {
  title: string | null
  year: number | null
  posterUrl: string | null
  /** Strona tytułu w TMDB albo IMDb. */
  link: string | null
  mediaId: string | null
}

export interface TitleRequest {
  requestId: string
  type: 'movie' | 'series'
  /** Puste: cały tytuł. */
  seasons: number[]
  state: 'new' | 'accepted' | 'rejected' | 'done'
  reason: string | null
  createdAt: string
  changedAt: string
  server: string
  serverId?: string
  people: number
}

/** Ostatnia część adresu, np. „603” albo „tt0133093”. */
const numberOf = (link: string | null) => link?.split('/').at(-1) ?? ''

/** Nazwa tytułu. Zanim TMDB odpowie, zastępuje ją numer z linku. */
export function useTitleName() {
  const { t } = useTranslation()
  return (title?: RequestTitle) => title?.title ?? t('requests.unnamed', { number: numberOf(title?.link ?? null) })
}

export function RequestState({ state }: { state: TitleRequest['state'] }) {
  const { t } = useTranslation()
  const tones = { new: 'neutral', accepted: 'current', rejected: 'danger', done: 'good' } as const
  return <Badge tone={tones[state]}>{t(`requests.states.${state}`)}</Badge>
}

/** Tytuł z plakatem na karcie, której wygląd należy do skórki. */
export function RequestCard({ level = 3, title, type, stamp, children }: { level?: 2 | 3; title?: RequestTitle; type: TitleRequest['type'] | null; stamp?: ReactNode; children: ReactNode }) {
  const { t } = useTranslation()
  const { Request: View } = useSkin()
  const name = useTitleName()(title)
  const Tag = `h${level}` as const
  return (
    <View
      poster={<Cover url={title?.posterUrl ?? null} />}
      heading={<Tag>{title?.mediaId ? <Link to={`/movies/${title.mediaId}`}>{name}</Link> : name}</Tag>}
      facts={
        <p>
          {[type && t(`kinds.one.${type}`), title?.year].filter(Boolean).join(' · ')}
          {title?.link && (
            <>
              {(type || title.year) && ' · '}
              <a href={title.link} target="_blank" rel="noopener noreferrer">
                {title.link.includes('imdb') ? 'IMDb' : 'TMDB'} <span aria-hidden="true">↗</span>
              </a>
            </>
          )}
        </p>
      }
      stamp={stamp}
    >
      {children}
    </View>
  )
}
