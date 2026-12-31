import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { rangesText, seasonName, type Area, type SeasonGap, type SeriesGaps, type TidyRow, type TidyServer } from '../tidy'
import { formatBytes } from '../format'
import { useAction } from '../useAction'
import { useSkin } from '../useSkin'
import { Actions } from './Actions'
import { Badge } from './Badge'
import { Button } from './Button'
import { Cover } from './Cover'
import { Joined } from './Joined'
import { ServerName } from './ServerIcon'
import { EpisodeDuplicates, FileGroup } from './TidyFiles'
import styles from './TidyCard.module.css'

interface Props {
  row: TidyRow
  area: Area
  skipped: boolean
  server: TidyServer
  onChanged: (done: string) => Promise<void>
}

/** Tytuł z jednego serwera i to, co w nim zwraca uwagę. Wygląd karty należy do skórki. */
export function TidyCard({ row, area, skipped, server, onChanged }: Props) {
  const { t, i18n } = useTranslation()
  const { Request: View } = useSkin()
  const { busy, run, alert } = useAction()
  const nameOf = (season: number | null) => (season === null ? row.title : `${row.title}, ${seasonName(t, season)}`)
  const skip = (season: number | null) =>
    run(async () => {
      await api('PUT', '/api/admin/tidy/skips', { instanceId: row.instanceId, mediaId: row.mediaId, area, season, skipped: !skipped })
      await onChanged(t(skipped ? 'tidy.nowRestored' : 'tidy.nowSkipped', { name: nameOf(season) }))
    })
  const button = (season: number | null) => {
    const name = nameOf(season)
    return (
      <Button type="button" kind="link" disabled={busy} aria-label={t(skipped ? 'tidy.restoreTitle' : 'tidy.skipTitle', { name })} onClick={() => void skip(season)}>
        {t(season === null ? (skipped ? 'tidy.restore' : row.type === 'series' ? 'tidy.skipSeries' : 'tidy.skip') : skipped ? 'tidy.restore' : 'tidy.skipSeason')}
      </Button>
    )
  }
  // Pominięty cały tytuł przywraca się w całości, a pominięte sezony osobno.
  const wholeTitle = !skipped || row.skippedSeasons === null
  const seasonButton = (season: number | null) => (season === null || (skipped && wholeTitle) ? null : button(season))
  return (
    <View
      poster={<Cover url={row.coverUrl} />}
      heading={
        <h4 className={styles.title}>
          <Link to={`/movies/${row.mediaId}`}>{row.title}</Link>
        </h4>
      }
      facts={<p><Joined parts={[t(`kinds.one.${row.type}`), row.year, <ServerName id={server.instanceId} name={server.name} />]} /></p>}
      stamp={<Stamp row={row} area={area} skipped={skipped} />}
    >
      {row.gaps && <GapList gaps={row.gaps} button={seasonButton} />}
      {row.duplicates?.groups?.map((group, index) => <FileGroup key={index} group={group} server={server} />)}
      {row.duplicates && !row.duplicates.groups && (
        <>
          <p>{t('tidy.duplicateEpisodes', { count: row.duplicates.episodes, number: row.duplicates.episodes.toLocaleString(i18n.language) })}</p>
          <EpisodeDuplicates row={row} server={server} button={seasonButton} />
        </>
      )}
      {wholeTitle && <Actions>{button(null)}</Actions>}
      {alert}
    </View>
  )
}

/** Najważniejsza rzecz jednym spojrzeniem. */
function Stamp({ row, area, skipped }: Pick<Props, 'row' | 'area' | 'skipped'>) {
  const { t, i18n } = useTranslation()
  if (skipped) return <Badge>{t('tidy.skipped')}</Badge>
  const text = (key: string) => t(`tidy.stamps.${key}`, { count: row.count, number: row.count.toLocaleString(i18n.language) })
  if (area === 'gaps') return row.gaps!.state === 'complete' ? <Badge tone="good">{text('complete')}</Badge> : <Badge tone={row.gaps!.state === 'missing' ? 'danger' : 'neutral'}>{text(row.gaps!.state)}</Badge>
  return (
    <Badge tone={row.count > 0 ? 'danger' : 'neutral'}>
      {text(row.count > 0 ? 'extra' : 'versions')}
      {row.bytes > 0 && ` · ${formatBytes(row.bytes, i18n.language)}`}
    </Badge>
  )
}

function GapList({ gaps, button }: { gaps: SeriesGaps; button: (season: number) => React.ReactNode }) {
  const { t } = useTranslation()
  return (
    <>
      {gaps.state === 'different' && <p>{t('tidy.different')}</p>}
      {gaps.state === 'unknown' && <p>{gaps.basis === 'tmdb' && gaps.total ? t('tidy.onlyTotal', { owned: gaps.owned, total: gaps.total }) : t(gaps.basis ? 'tidy.noDates' : 'tidy.noSource')}</p>}
      {gaps.seasons.length > 0 && (
        <ul className={styles.seasons}>
          {gaps.seasons.map((season) => (
            <li key={season.season}>
              <p>
                <b>{seasonName(t, season.season)}:</b>{' '}
                {season.kind === 'whole'
                  ? t('tidy.wholeMissing', { count: season.count })
                  : season.missing.length > 0
                    ? t('tidy.missing', { list: rangesText(season.missing) })
                    : t('tidy.missingCount', { count: season.count, aired: season.aired })}
              </p>
              {button(season.season)}
              <SeasonStrip season={season} />
              {season.kind === 'latest' && <small>{t('tidy.latest')}</small>}
            </li>
          ))}
        </ul>
      )}
      {gaps.unplaced > 0 && gaps.state !== 'complete' && <p>{t('tidy.unplaced', { count: gaps.unplaced })}</p>}
      {gaps.basis && gaps.state !== 'unknown' && <small>{t(`tidy.basis.${gaps.basis}`)}</small>}
    </>
  )
}

/** Sezon jako pasek: pełne pole to odcinki na serwerze, puste to braki. To samo mówi tekst obok. */
function SeasonStrip({ season: { aired, count, missing, first, last } }: { season: SeasonGap }) {
  const [from, size] = missing.length > 0 ? [first, last - first + 1] : [1, aired]
  const holes = missing.length > 0 ? missing : [[aired - count + 1, aired]]
  // Przy setkach odcinków kreski między nimi zlałyby się w całość.
  const lines = size <= 40 ? Array.from({ length: size - 1 }, (_, index) => index + 1) : []
  return (
    <svg className={styles.strip} viewBox={`0 0 ${size} 1`} preserveAspectRatio="none" aria-hidden="true">
      <rect className={styles.here} width={size} height="1" />
      {holes.map(([start, end]) => (
        <rect key={start} className={styles.hole} x={start - from} width={end - start + 1} height="1" />
      ))}
      {lines.map((x) => (
        <line key={x} x1={x} x2={x} y1="0" y2="1" />
      ))}
    </svg>
  )
}
