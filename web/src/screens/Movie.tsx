import { useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useParams } from 'react-router'
import { OtherAdaptations } from '../components/OtherAdaptations'
import { AskTitle } from '../components/AskTitle'
import { AddToList } from '../components/AddToList'
import { Badge } from '../components/Badge'
import { Cast, Names } from '../components/Cast'
import { Crew } from '../components/Crew'
import { DraftTitle } from '../components/JointChoice'
import { Facts } from '../components/Facts'
import { Heading } from '../components/Heading'
import { MovieLine, type MovieDetails } from '../components/MovieLine'
import { MyRating } from '../components/MyRating'
import { MyTitle } from '../components/MyTitle'
import { OutsideRatings } from '../components/OutsideRatings'
import { RefreshCard } from '../components/RefreshCard'
import { SameCollection } from '../components/SameCollection'
import { Seasons } from '../components/Seasons'
import { TrackButton } from '../components/TrackEditor'
import { TrailerLink } from '../components/TrailerLink'
import { TvdbSource } from '../components/TvdbSource'
import { WatchButton } from '../components/WatchButton'
import { WhereToWatch } from '../components/WhereToWatch'
import { askOnce } from '../asked'
import { placeText, premiereText, someday, sourceText } from '../calendar'
import { countryName, formatDay, languageName } from '../format'
import { genreNames } from '../genres'
import type { Mine } from '../mine'
import { api } from '../api'
import { useLoad } from '../useAction'
import { FacesProvider } from '../useFaces'
import { useSkin } from '../useSkin'
import styles from './Movie.module.css'

/** Dane i części strony filmu albo serialu. Układ jest w skórce. */
export function Movie({ canModerate, canRefresh }: { canModerate: boolean; canRefresh: boolean }) {
  const { t, i18n } = useTranslation()
  const { Movie: View } = useSkin()
  const { mediaId } = useParams()
  const { data: movie, reload, alert } = useLoad<MovieDetails>(`/api/movies/${mediaId}?lang=${i18n.language}`)
  // Osobno, bo po kliknięciu zmienia się tylko to, a strona serialu ma czasem kilkaset odcinków.
  const { data: mine, reload: reloadMine, alert: mineAlert } = useLoad<Mine>(`/api/movies/${mediaId}/mine`)
  // Tytuł, o który pytamy po oznaczeniu go jako obejrzany.
  const [asked, setAsked] = useState<string>()
  if (!movie) return alert || null

  const mark = async (parts: string[], watched: boolean) => {
    await api('PUT', '/api/history', { mediaId, watched, parts })
    await reloadMine()
  }

  // Serial bez ani jednego odcinka też jest brakiem.
  const asking = mine && { ask: movie.servers.some((server) => server.copies.length > 0) ? null : mine.ask, wanted: mine.wanted }
  const people = (role: 'actor' | 'director') => movie.people.filter((person) => person.role === role)
  // Dzień, miesiąc albo sam rok, zawsze z rodzajem i źródłem.
  const premieres = (movie.premieres ?? []).map((entry) =>
    [entry.day ? formatDay(entry.day, i18n.language) : someday(entry, i18n.language), entry.role && ['later', 'again', 'unsure'].includes(entry.role) && t(`calendar.roles.${entry.role}`), premiereText(t, entry), entry.service, placeText(t, i18n.language, entry), sourceText(t, entry.source)].filter(Boolean).join(' · '),
  )
  const facts: [string, ReactNode][] = [
    [
      movie.type === 'series' ? 'calendar.nextEpisode' : 'calendar.premieres',
      premieres.length > 0 && (
        <ul className={styles.dates}>
          {premieres.map((text) => (
            <li key={text}>{text}</li>
          ))}
        </ul>
      ),
    ],
    // Pierwsze cztery są już pod tytułem.
    ['movie.genres', genreNames(t, movie).length > 4 && genreNames(t, movie).join(', ')],
    ['movie.countries', movie.countries.map((code) => countryName(code, i18n.language)).join(', ')],
    ['movie.ageRating', movie.ageRating],
    ['movie.directors', people('director').length > 0 && <Names people={people('director')} />],
  ]
  // Opis może być w innym języku niż wybrany. Mówimy o tym zamiast udawać tłumaczenie.
  const otherLanguage =
    movie.overview && movie.detailsLanguage && !['und', i18n.language].includes(movie.detailsLanguage) ? movie.detailsLanguage : undefined

  return (
    <FacesProvider key={mediaId}>
      <View
        coverUrl={movie.coverUrl}
        heading={
          <Heading level={2} text={movie.title}>
            {movie.isAnnouncement && <Badge tone="current">{t('movie.announcement')}</Badge>}
            {canModerate && <Link to={`/movies/${mediaId}/edit`}>{t('movie.edit')}</Link>}
          </Heading>
        }
        line={
          <>
            {movie.originalTitle && movie.originalTitle !== movie.title && (
              <p className={styles.original}>
                <span>{t('titleChoice.original')} </span>
                {movie.originalTitle}
              </p>
            )}
            <MovieLine movie={movie} unrated />
            {movie.collection && (
              <p>
                {t('movie.collection')} <Link to={`/collections/${movie.collection.collectionId}`}>{movie.collection.name}</Link>
              </p>
            )}
            <OutsideRatings key={mediaId} mediaId={mediaId!} main={movie.rating} community={mine?.community} />
          </>
        }
        save={
          <>
            {mineAlert}
            <MyTitle key={mediaId} mediaId={mediaId!} type={movie.type} title={movie.title} mine={mine} servers={movie.servers} reload={reloadMine} onWatched={() => askOnce(mediaId!) && setAsked(mediaId)}>
              <AskTitle main mediaId={mediaId!} title={movie.title} state={asking} />
              <WatchButton main={!asking?.ask} mediaId={mediaId!} title={movie.title} saved={movie.saved} />
              <TrackButton key={`track ${mediaId}`} target={{ mediaId }} type={movie.type} title={movie.title} />
              <AddToList key={`list ${mediaId}`} mediaId={mediaId!} title={movie.title} />
              <DraftTitle movie={movie} />
              {movie.trailer && <TrailerLink trailer={movie.trailer} />}
            </MyTitle>
          </>
        }
        rate={
          mine && (
            <MyRating
              key={mediaId}
              mediaId={mediaId!}
              title={movie.title}
              initial={mine.rating}
              community={mine.community}
              asking={asked === mediaId}
              onSkip={() => setAsked(undefined)}
              onSaved={reloadMine}
            />
          )
        }
        overview={
          movie.overview && (
            <div className={styles.overview}>
              <p lang={movie.detailsLanguage ?? undefined}>{movie.overview}</p>
              {otherLanguage && <small>{t('movie.otherLanguage', { language: languageName(otherLanguage, i18n.language) })}</small>}
            </div>
          )
        }
        where={movie.seasons ? <Seasons key={mediaId} mediaId={mediaId!} seasons={movie.seasons} whole={movie.whole} comparison={movie.comparison} servers={movie.servers} vod={movie.vod} parts={mine?.parts} onMark={mark} /> : <WhereToWatch servers={movie.servers} vod={movie.vod} />}
        facts={
          <>
            <Facts facts={facts.map(([label, value]) => [t(label), value])} />
            {movie.comparison !== 'same' && movie.premieres?.some(({ source }) => source === 'tvdb') && <TvdbSource />}
            <Crew key={`crew ${mediaId}`} people={movie.people} />
            <Cast key={`cast ${mediaId}`} people={people('actor')} />
            {movie.collection && <SameCollection key={`collection ${mediaId}`} mediaId={mediaId!} collection={movie.collection} />}
            <OtherAdaptations key={`works ${mediaId}`} mediaId={mediaId!} />
            {canRefresh && <RefreshCard key={`refresh ${mediaId}`} mediaId={mediaId!} type={movie.type} onDone={reload} />}
          </>
        }
      />
    </FacesProvider>
  )
}
