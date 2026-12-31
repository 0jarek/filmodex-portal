import { useTranslation } from 'react-i18next'
import { countryName, formatDate, rangeName, videoLines } from '../format'
import { Badge } from './Badge'
import { QualityBlock } from './Quality'
import { ServerIcon, ServerName } from './ServerIcon'
import { ServiceLogo, type Service } from './ServiceLogo'
import { Tracks, type AudioTrack, type SubtitleTrack } from './Tracks'
import { VodSource } from './VodSource'
import styles from './WhereToWatch.module.css'

export interface Server {
  instanceId: string
  name: string
  lastSyncAt: string | null
  stale: boolean
  /** silent: serwer się nie odzywa. partial: odpowiada, ale nie może odczytać części dysków. */
  staleReason?: 'silent' | 'partial' | 'old' | null
  /** dvd albo absolute: numery odcinków z tego serwera mogą nie pasować do innych. */
  displayOrder: string | null
  /** Jak ten serwer nazywa tytuł, gdy inaczej niż portal. Najwyżej trzy nazwy. */
  titles?: string[]
  copies: Copy[]
}

export interface Copy {
  id: number
  library: string
  width: number | null
  height: number | null
  videoRange: string | null
  videoCodec: string | null
  edition: string | null
  audio: AudioTrack[]
  subtitles: SubtitleTrack[]
}

// Najpierw to, co można obejrzeć bez dopłaty za pojedynczy film.
const kinds = ['flatrate', 'free', 'ads', 'rent', 'buy'] as const

export type Vod =
  | { status: 'disabled' }
  | {
      status: 'available' | 'none' | 'unchecked' | 'unmatched'
      country: string
      checkedAt: string | null
      link: string | null
      /** own: w mojej subskrypcji. Takie serwisy są pierwsze. */
      offers: { kind: (typeof kinds)[number]; services: (Service & { own?: boolean })[] }[]
    }


/** Wszystkie kopie filmu od najlepszej. */
const bestCopies = (servers: Server[]) =>
  servers
    .flatMap((server) => server.copies.map((copy) => ({ server, copy })))
    .sort((a, b) => videoLines(b.copy.width, b.copy.height) - videoLines(a.copy.width, a.copy.height) || Number(rangeName(b.copy.videoRange) !== null) - Number(rangeName(a.copy.videoRange) !== null))

/** Kopie na serwerach od najlepszej, a pod nimi serwisy VOD. */
export function WhereToWatch({ servers, vod }: { servers: Server[]; vod: Vod }) {
  const { t } = useTranslation()
  const copies = bestCopies(servers)
  return (
    <section className={styles.where} aria-labelledby="where">
      <h3 id="where">{t('movie.where')}</h3>
      <h4>{t('movie.onServers')}</h4>
      {copies.length === 0 && <p>{t('movie.nowhere')}</p>}
      {copies.length > 0 && (
        <ul className={styles.rows}>
          {copies.map(({ server, copy }) => (
            <CopyRow key={copy.id} server={server} copy={copy} named />
          ))}
        </ul>
      )}
      <ServerDates servers={servers} />
      <VodOffers vod={vod} />
    </section>
  )
}

const quoted = (titles: string[], language: string) => titles.map((title) => (language === 'pl' ? `„${title}”` : `“${title}”`)).join(', ')

/** Serwery, które nazywają serial inaczej niż portal. Przy filmie nazwa jest w wierszu kopii. */
export function ServerTitles({ servers }: { servers: Server[] }) {
  const { t, i18n } = useTranslation()
  return servers
    .filter((server) => server.titles?.length)
    .map((server) => (
      <p key={server.instanceId}>
        <ServerIcon server={server.instanceId} />
        {t('serverTitle.on', { name: server.name, titles: quoted(server.titles!, i18n.language) })}
      </p>
    ))
}

/** Cechy pliku, a przy serialu całego sezonu: jakość, serwer i ścieżki. */
export function CopyRow({ server, copy, named }: { server: Server; copy: Copy; named?: boolean }) {
  const { t, i18n } = useTranslation()
  return (
    <li className={styles.row}>
      <QualityBlock width={copy.width} height={copy.height} />
      <div>
        <p className={styles.name}>
          <ServerName id={server.instanceId} name={server.name} />
          {server.stale && <Badge tone="current">{t(`movie.stale.${server.staleReason ?? 'old'}`)}</Badge>}
        </p>
        {named && !!server.titles?.length && <p>{t('serverTitle.here', { titles: quoted(server.titles, i18n.language) })}</p>}
        <p>
          {[rangeName(copy.videoRange), copy.videoCodec?.toUpperCase(), copy.edition, t('movie.library', { name: copy.library })]
            .filter(Boolean)
            .join(' · ')}
        </p>
      </div>
      <Tracks audio={copy.audio} subtitles={copy.subtitles} />
    </li>
  )
}

/** Data danych z każdego serwera. */
export function ServerDates({ servers }: { servers: Server[] }) {
  const { t, i18n } = useTranslation()
  return servers.map((server) => (
    <p key={server.instanceId} className={styles.small}>
      <ServerName id={server.instanceId} name={server.name} />: {server.lastSyncAt ? t('movie.updated', { date: formatDate(server.lastSyncAt, i18n.language) }) : t('movie.neverUpdated')}
    </p>
  ))
}

/** Serwisy VOD. Gdy portal ich nie sprawdza, nie ma nic do pokazania. */
export function VodOffers({ vod, context }: { vod: Vod; context?: 'series' }) {
  const { t, i18n } = useTranslation()
  if (vod.status === 'disabled') return null
  return (
    <>
      <h4>{t('vod.title', { country: countryName(vod.country, i18n.language) })}</h4>
      {vod.status === 'available' ? (
        <ul className={styles.rows}>
          {[...vod.offers]
            .sort((a, b) => kinds.indexOf(a.kind) - kinds.indexOf(b.kind))
            .map(({ kind, services }) => (
              <li key={kind} className={styles.row}>
                <span className={styles.kind}>{t(`vod.kinds.${kind}`)}</span>
                <ul className={styles.services}>
                  {services.map((service) => (
                    <li key={service.name} data-own={service.own || undefined}>
                      <ServiceLogo {...service} />
                      {service.own && <small>{t('subscriptions.own')}</small>}
                    </li>
                  ))}
                </ul>
              </li>
            ))}
        </ul>
      ) : (
        <p>{t(`vod.${vod.status}`, { context })}</p>
      )}
      {vod.link && (
        <p>
          <a href={vod.link} target="_blank" rel="noreferrer">
            {t('vod.link')}
          </a>
        </p>
      )}
      {vod.checkedAt && <p className={styles.small}>{t('vod.checked', { date: formatDate(vod.checkedAt, i18n.language) })}</p>}
      <VodSource />
    </>
  )
}
