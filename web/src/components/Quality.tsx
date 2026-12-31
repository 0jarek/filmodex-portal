import { useTranslation } from 'react-i18next'
import { resolution } from '../format'
import type { MovieTile } from './MovieCard'
import { OtherServers, ServerName } from './ServerIcon'
import styles from './Quality.module.css'

const tones: Record<string, string> = { '4K': styles.q4k, '1440p': styles.q1440p, '1080p': styles.q1080p, '720p': styles.q720p }

/** Pasek pod filmem: po lewej jakość najlepszej kopii albo większości odcinków, obok serwer i liczba pozostałych. */
export function QualityStrip({ movie }: { movie: Pick<MovieTile, 'best' | 'serverCount' | 'onVod' | 'isAnnouncement' | 'isHidden' | 'subscribed'> }) {
  const { t } = useTranslation()
  const { best } = movie
  if (movie.isHidden || (movie.isAnnouncement && !best && !movie.onVod)) return null
  const quality = best ? resolution(best.width, best.height) : undefined
  const better = best?.part && resolution(best.part.width, best.part.height)
  return (
    <span className={styles.frame}>
      <span className={styles.strip}>
        {best ? (
          <>
            <span className={`${styles.mark} ${tones[quality ?? ''] ?? styles.other}`}>
              {quality ?? <span aria-label={t('movie.unknownQuality')} role="img">?</span>}
            </span>{' '}
            <span className={styles.server}>
              {better && better !== quality && <small>{t('catalog.part', { quality: better })}</small>}
              <ServerName id={best.serverId} name={best.server} />
              {movie.serverCount > 1 && (
                <small>
                  {t('catalog.more', { count: movie.serverCount - 1 })} <OtherServers ids={best.others ?? []} />
                </small>
              )}
              <OwnServices movie={movie} />
            </span>
          </>
        ) : (
          <span className={styles.server}>{movie.subscribed ? <OwnServices movie={movie} /> : t(movie.onVod ? 'catalog.onlyVod' : 'catalog.unavailable')}</span>
        )}
      </span>
    </span>
  )
}

/** „W Twojej subskrypcji: Netflix i jeszcze 1”. Nazwy tekstem, bo na małym kafelku logo bez podpisu trudno rozpoznać. */
function OwnServices({ movie: { subscribed } }: { movie: Pick<MovieTile, 'subscribed'> }) {
  const { t } = useTranslation()
  if (!subscribed) return null
  const left = subscribed.count - subscribed.services.length
  return (
    <small>
      {t('subscriptions.tile', { names: subscribed.services.map(({ name }) => name).join(', ') })}
      {left > 0 && ` ${t('subscriptions.tileMore', { count: left })}`}
    </small>
  )
}

/** Mały znak jakości w wierszu odcinka. */
export function QualityMark({ width, height }: { width: number | null; height: number | null }) {
  const { t } = useTranslation()
  const quality = resolution(width, height)
  return <span className={`${styles.small} ${tones[quality ?? ''] ?? styles.other}`}>{quality ?? <span aria-label={t('movie.unknownQuality')} role="img">?</span>}</span>
}

/** Duży blok jakości na stronie filmu, z podpisem słowami. */
export function QualityBlock({ width, height }: { width: number | null; height: number | null }) {
  const { t } = useTranslation()
  const quality = resolution(width, height)
  return (
    <span className={`${styles.block} ${tones[quality ?? ''] ?? styles.other}`}>
      {quality ?? '?'} <small>{t(`quality.${quality ?? 'unknown'}`)}</small>
    </span>
  )
}
