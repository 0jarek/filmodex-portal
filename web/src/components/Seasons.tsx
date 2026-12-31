import { Fragment, useEffect, useId, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useSearchParams } from 'react-router'
import { formatDay, languageName, rangeName } from '../format'
import type { PartHistory } from '../mine'
import { useAction } from '../useAction'
import { Actions } from './Actions'
import { AskLink } from './AskLink'
import { Badge } from './Badge'
import { Button } from './Button'
import { Joined } from './Joined'
import { QualityMark } from './Quality'
import { ServerIcon, ServerIcons, ServerName } from './ServerIcon'
import styles from './Seasons.module.css'
import { TrackButton } from './TrackEditor'
import { TvdbSource } from './TvdbSource'
import { CopyRow, ServerDates, ServerTitles, VodOffers, type Copy, type Server, type Vod } from './WhereToWatch'
import where from './WhereToWatch.module.css'

interface Episode {
  number: number | null
  numberEnd: number | null
  airDate: string | null
  title: string | null
  runtimeMinutes: number | null
  /** Numery kopii z listy serwerów. */
  copies: number[]
  /** Pliki, które oprócz tego odcinka mają też inne. */
  shared: { copy: number; number: number; numberEnd: number }[]
  /** Pozostałe stany oznaczają odcinek bez pliku, znany tylko z listy TVDB. */
  state: 'here' | 'missing' | 'upcoming' | 'unknown'
  /** Pod jakimi zapisami odcinek jest w historii i ile odcinków trzeba obejrzeć, żeby był cały. */
  parts: string[]
  size: number
}

export interface Season {
  /** 0 to odcinki specjalne, a null to nieznany sezon. */
  number: number | null
  episodeCount: number
  /** Ile z wyemitowanych odcinków jest na serwerach. Null, gdy nie ma z czym porównać. */
  owned: number | null
  aired: number | null
  episodes: Episode[]
}

/** Ile sezonów i odcinków ma cały serial według TMDB, bez specjalnych. */
export interface Whole {
  seasons: number
  episodes: number
}

/** Moje oglądanie odcinków. Null, dopóki się nie wczyta. */
interface Seen {
  parts: Map<string, PartHistory>
  onMark: (parts: string[], watched: boolean) => Promise<void>
}

const isSeen = (episode: Episode, seen: Seen) => episode.parts.filter((part) => seen.parts.get(part)?.watched).length >= episode.size && episode.parts.length > 0
/** Oznaczyć można tylko odcinek, który już był. */
const canMark = (episode: Episode) => episode.parts.length > 0 && (episode.state === 'here' || episode.state === 'missing')

type Known = Map<number, { server: Server; copy: Copy }>

/** Sezony i odcinki serialu, a pod nimi serwisy VOD. */
export function Seasons({ mediaId, seasons, whole, comparison, servers, vod, parts, onMark }: { mediaId: string; seasons: Season[]; whole: Whole | null; comparison: 'same' | 'different' | null; servers: Server[]; vod: Vod; parts?: PartHistory[]; onMark: Seen['onMark'] }) {
  const { t } = useTranslation()
  const seen = parts && { parts: new Map(parts.map((part) => [part.part, part])), onMark }
  // Z wyników szukania po tytule odcinka.
  const wanted = useSearchParams()[0].get('season')
  const found = seasons.some((season) => String(season.number) === wanted)
  const known: Known = new Map(servers.flatMap((server) => server.copies.map((copy) => [copy.id, { server, copy }])))
  const sum = (count: 'owned' | 'aired') => seasons.reduce((total, season) => total + (season[count] ?? 0), 0)
  const [owned, aired] = [sum('owned'), sum('aired')]
  return (
    <section className={where.where} aria-labelledby="where">
      <h3 id="where">{t('movie.where')}</h3>
      <h4>{t('movie.onServers')}</h4>
      {comparison === 'same' && <p>{t(aired === 0 ? 'series.noneAired' : owned === aired ? 'series.ownedAll' : 'series.ownedSome', { owned, aired })}</p>}
      {comparison !== 'same' && whole && <p>{t('series.whole', { seasons: t('series.seasons', { count: whole.seasons }), episodes: t('series.episodes', { count: whole.episodes }) })}</p>}
      {seasons.length === 0 && <p>{t('movie.nowhere', { context: 'series' })}</p>}
      <ServerTitles servers={servers} />
      {servers
        .filter((server) => server.displayOrder)
        .map((server) => (
          <p key={server.instanceId}><ServerIcon server={server.instanceId} />{t([`series.order.${server.displayOrder}`, 'series.order.other'], { name: server.name })}</p>
        ))}
      {comparison === 'different' && <p>{t('series.different')}</p>}
      {seasons.map((season, index) => (
        <SeasonBox key={season.number ?? 'none'} mediaId={mediaId} season={season} known={known} seen={seen} startOpen={found ? String(season.number) === wanted : index === 0} scroll={found && String(season.number) === wanted} />
      ))}
      {/* Bez listy odcinków portal nie wie, czego brakuje, więc wybiera osoba. */}
      {comparison !== 'same' && seasons.length > 0 && <AskLink media={mediaId} text={t('requests.askSeasons')} />}
      {comparison === 'same' && <TvdbSource />}
      <ServerDates servers={servers} />
      <VodOffers vod={vod} context="series" />
    </section>
  )
}

const hasAll = (episode: Episode, copies: number[]) => copies.every((copy) => episode.copies.includes(copy))

/** Zwinięty sezon nie rysuje odcinków, więc strona z kilkuset odcinkami działa płynnie. */
function SeasonBox({ mediaId, season, known, seen, startOpen, scroll }: { mediaId: string; season: Season; known: Known; seen?: Seen; startOpen: boolean; scroll: boolean }) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(startOpen)
  const id = useId()
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (scroll) box.current?.scrollIntoView()
  }, [scroll])
  const here = season.episodes.filter((episode) => episode.state === 'here')
  const all = [...new Set(here.flatMap((episode) => [...episode.copies, ...episode.shared.map((file) => file.copy)]))]
  // To, co ma większość odcinków, pokazujemy raz. Odcinek, któremu czegoś z tego brakuje, ma przy sobie pełną listę plików.
  const common = all.filter((copy) => here.filter((episode) => episode.copies.includes(copy)).length * 2 > here.length)
  const whole = here.every((episode) => hasAll(episode, common))
  const markable = season.episodes.filter(canMark)
  const watched = seen ? markable.filter((episode) => isSeen(episode, seen)).length : 0
  const names = [...new Set(all.map((copy) => known.get(copy)!.server))]
  return (
    <div ref={box} className={styles.season}>
      <h5>
        <button type="button" aria-expanded={open} aria-controls={id} onClick={() => setOpen(!open)}>
          <span>{season.number === null ? t('series.unknownSeason') : season.number === 0 ? t('series.specials') : t('series.season', { number: season.number })}</span>{' '}
          <small>
            <Joined parts={[season.aired === null ? t('series.episodes', { count: season.episodeCount }) : t(season.aired === 0 ? 'series.notAired' : 'series.owned', { owned: season.owned, aired: season.aired }), names.length > 0 && names.map((server, index) => <Fragment key={server.instanceId}>{index > 0 && ', '}<ServerName id={server.instanceId} name={server.name} /></Fragment>), watched > 0 && t('mine.seasonSeen', { seen: watched, total: markable.length })]} />
          </small>
        </button>
      </h5>
      <div id={id} hidden={!open} className={styles.inside}>
        {open && (
          <>
            {common.length > 0 && (
              <>
                <p>{t(here.length === 1 ? 'series.commonOne' : !whole ? 'series.commonMost' : (season.aired ?? 0) > (season.owned ?? 0) ? 'series.commonOwned' : 'series.common')}</p>
                <ul className={where.rows}>
                  {common.map((copy) => (
                    <CopyRow key={copy} {...known.get(copy)!} />
                  ))}
                </ul>
              </>
            )}
            <Actions>
              {!!season.number && (season.aired ?? 0) > (season.owned ?? 0) && <AskLink media={mediaId} season={season.number} text={t('requests.askEpisodes')} label={t('requests.askEpisodesTitle', { number: season.number })} />}
              {seen && markable.length > 0 && <SeasonMarks episodes={markable} watched={watched} seen={seen} />}
              {!!season.number && <TrackButton target={{ mediaId, season: season.number }} type="series" title={t('series.season', { number: season.number })} />}
            </Actions>
            {seen && markable.length > 0 && (
              <p className={styles.column} aria-hidden="true">
                {t('mine.watched')}
              </p>
            )}
            <ol className={styles.episodes}>
              {season.episodes.map((episode, index) => (
                <EpisodeRow key={index} episode={episode} known={known} common={common} seen={seen} />
              ))}
            </ol>
          </>
        )}
      </div>
    </div>
  )
}

/** „Obejrzane” dla całego sezonu. */
function SeasonMarks({ episodes, watched, seen }: { episodes: Episode[]; watched: number; seen: Seen }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const parts = [...new Set(episodes.flatMap((episode) => episode.parts))]
  return (
    <>
      {watched < episodes.length && (
        <Button kind="secondary" disabled={busy} onClick={() => void run(() => seen.onMark(parts, true))}>
          {t('mine.markSeason')}
        </Button>
      )}
      {watched > 0 && (
        <Button kind="secondary" disabled={busy} onClick={() => void run(() => seen.onMark(parts, false))}>
          {t('mine.unmarkSeason')}
        </Button>
      )}
      {alert}
    </>
  )
}

/** Stan odcinka w portalu i na serwerach. */
function EpisodeMark({ episode, name, known, seen }: { episode: Episode; name: string; known: Known; seen: Seen }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const done = isSeen(episode, seen)
  const mine = episode.parts.flatMap((part) => seen.parts.get(part) ?? [])
  const percent = Math.max(0, ...mine.map((part) => part.percent ?? 0))
  const names = new Map([...known.values()].map(({ server }) => [server.instanceId, server.name]))
  const ids = [...new Set(mine.flatMap((part) => part.servers))].filter((id) => names.has(id))
  return (
    <div className={styles.mark}>
      {/* Bez disabled, bo pole straciłoby zaznaczenie klawiatury. */}
      <label title={t('mine.watched')}>
        <input type="checkbox" checked={done} aria-label={t('mine.markTitle', { title: name })} onChange={() => busy || void run(() => seen.onMark(episode.parts, !done))} />
      </label>
      {percent > 0 && <small>{t('mine.episodeStarted', { percent })}</small>}
      {ids.length > 0 && <small><ServerIcons servers={ids} />{t('mine.onServer', { servers: ids.map((id) => names.get(id)).join(', ') })}</small>}
      {alert}
    </div>
  )
}

function EpisodeRow({ episode, known, common, seen }: { episode: Episode; known: Known; common: number[]; seen?: Seen }) {
  const { t, i18n } = useTranslation()
  const { number, numberEnd, airDate, title } = episode
  const date = airDate && formatDay(airDate, i18n.language)
  const range = numberEnd === null ? `${number}` : `${number}–${numberEnd}`
  // Numer nie powtarza się w nazwie zastępczej, a bez numeru odcinek wskazuje data.
  const name = title ?? (number !== null ? t(numberEnd === null ? 'series.episode' : 'series.episodeRange', { number: range }) : date ? t('series.dated', { date }) : t('series.unnumbered'))
  const facts = [number === null && !title ? null : date, episode.runtimeMinutes && t('movie.minutes', { count: episode.runtimeMinutes })].filter(Boolean)
  const isHere = episode.state === 'here'
  const differs = isHere && !hasAll(episode, common)
  const files = [...episode.copies.filter((copy) => differs || !common.includes(copy)).map((copy) => ({ copy, note: '' })), ...episode.shared.map((file) => ({ copy: file.copy, note: t('series.sharedFile', { number: `${file.number}–${file.numberEnd}` }) }))]
  return (
    <li className={isHere ? undefined : styles.absent}>
      <span className={styles.number}>{title && number !== null && range}</span>
      <div>
        <b>{name}</b> {facts.length > 0 && <small>{facts.join(' · ')}</small>}
        {!isHere && (
          <p className={styles.state}>
            <Badge>{t(`series.${episode.state}`)}</Badge>
          </p>
        )}
        {differs && <p className={styles.differs}>{t('series.differs')}</p>}
        {files.map(({ copy, note }) => (
          <CopyLine key={`${copy} ${note}`} {...known.get(copy)!} note={note} />
        ))}
      </div>
      {seen && canMark(episode) && <EpisodeMark episode={episode} name={name} known={known} seen={seen} />}
    </li>
  )
}

/** Plik odcinka w jednym wierszu. */
function CopyLine({ server, copy, note }: { server: Server; copy: Copy; note: string }) {
  const { t, i18n } = useTranslation()
  const names = (tracks: { language: string | null }[]) =>
    [...new Set(tracks.map((track) => (track.language && track.language !== 'und' ? languageName(track.language, i18n.language) : t('movie.unknownLanguage'))))].join(', ')
  return (
    <p className={styles.file}>
      <QualityMark width={copy.width} height={copy.height} />
      <span>
        <b><ServerName id={server.instanceId} name={server.name} /></b>
        {note && ` · ${note}`}
        {rangeName(copy.videoRange) && ` · ${rangeName(copy.videoRange)}`} · {t('movie.audio')}: {names(copy.audio) || t('movie.noAudioData')} · {t('movie.subtitles')}: {names(copy.subtitles) || t('movie.noSubtitles')}
      </span>
    </p>
  )
}
