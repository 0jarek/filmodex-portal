import { useId, useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { channelLayout, formatBytes, formatDay, languageName, rangeName, soundFormat } from '../format'
import { seasonName, type DuplicateGroup, type TidyFile, type TidyRow, type TidyServer } from '../tidy'
import { useLoad } from '../useAction'
import { Badge } from './Badge'
import { Button } from './Button'
import { QualityMark } from './Quality'
import styles from './TidyFiles.module.css'

const tones = { best: 'good', extra: 'danger', version: 'neutral' } as const

/** Pliki tego samego filmu albo odcinka, od najlepszego. */
export function FileGroup({ group, server }: { group: DuplicateGroup; server: TidyServer }) {
  const { t } = useTranslation()
  const spare = group.files.some((file) => file.role === 'extra')
  const film = group.number === null && group.airDate === null
  return (
    <>
      <p className={styles.why}>
        {group.reasons.length > 0 ? t('tidy.bestBecause', { reasons: group.reasons.map((reason) => t(`tidy.reasons.${reason}`)).join(', ') }) : t(spare ? 'tidy.same' : 'tidy.sameButDifferent')}
      </p>
      <ul className={styles.files}>
        {group.files.map((file, index) => (
          <FileLine key={index} file={file} server={server} equal={file.role === 'best' && group.reasons.length === 0} />
        ))}
      </ul>
      {film && spare && group.files.some((file) => file.runtimeMinutes === null) && <p>{t('tidy.noRuntime')}</p>}
    </>
  )
}

function FileLine({ file, server, equal }: { file: TidyFile; server: TidyServer; equal: boolean }) {
  const { t, i18n } = useTranslation()
  const language = (code: string | null) => (code && code !== 'und' ? languageName(code, i18n.language) : t('movie.unknownLanguage'))
  const audio = file.audio.map((track) => [language(track.language), soundFormat(track.codec), track.channels && channelLayout(track.channels)].filter(Boolean).join(' '))
  const library = server.libraries.find((item) => item.libraryId === file.libraryId)?.name
  return (
    <li className={file.role === 'extra' ? `${styles.file} ${styles.extra}` : styles.file}>
      <QualityMark width={file.width} height={file.height} />
      <div>
        <p>
          <Badge tone={tones[file.role]}>{t(`tidy.roles.${equal ? 'equal' : file.role}`)}</Badge>{' '}
          {file.differences.length > 0 && file.role !== 'extra' && <b>{file.differences.map((name) => t(`tidy.differences.${name}`)).join(', ')}</b>}
        </p>
        <p>
          {[
            file.numberEnd !== null && t('series.episodeRange', { number: `${file.number}–${file.numberEnd}` }),
            file.width && file.height && `${file.width}×${file.height}`,
            file.videoRange && (rangeName(file.videoRange) ?? 'SDR'),
            file.videoCodec?.toUpperCase(),
            file.edition,
            file.runtimeMinutes && t('movie.minutes', { count: file.runtimeMinutes }),
            file.size !== null && formatBytes(file.size, i18n.language),
            library,
          ]
            .filter(Boolean)
            .join(' · ')}
        </p>
        <p>
          {t('movie.audio')}: {audio.join(', ') || t('movie.noAudioData')}
        </p>
        <p>
          {t('movie.subtitles')}: {[...new Set(file.subtitles.map((track) => language(track.language)))].join(', ') || t('movie.noSubtitles')}
        </p>
      </div>
    </li>
  )
}

/** Odcinki serialu z kilkoma plikami. Wczytują się dopiero po rozwinięciu, bo bywa ich kilkaset. */
export function EpisodeDuplicates({ row, server, button }: { row: TidyRow; server: TidyServer; button: (season: number | null) => ReactNode }) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(false)
  const id = useId()
  return (
    <>
      <ul className={styles.seasons}>
        {row.duplicates!.seasons.map((season) => (
          <li key={season ?? 'none'}>
            {seasonName(t, season)} {button(season)}
          </li>
        ))}
      </ul>
      <Button type="button" kind="secondary" aria-expanded={open} aria-controls={id} aria-label={`${t(open ? 'tidy.hideEpisodes' : 'tidy.showEpisodes')}: ${row.title}`} onClick={() => setOpen(!open)}>
        {t(open ? 'tidy.hideEpisodes' : 'tidy.showEpisodes')}
      </Button>
      <div id={id} hidden={!open} className={styles.episodes}>
        {open && <EpisodeGroups row={row} server={server} />}
      </div>
    </>
  )
}

function EpisodeGroups({ row, server }: { row: TidyRow; server: TidyServer }) {
  const { t, i18n } = useTranslation()
  const { data, alert } = useLoad<DuplicateGroup[]>(`/api/admin/tidy/duplicates/${row.instanceId}/${row.mediaId}`)
  // Pominięte sezony są na osobnej liście.
  const groups = data?.filter((group) => row.duplicates!.seasons.includes(group.season))
  return (
    <>
      {alert}
      {groups?.map((group, index) => {
        const name =
          group.number !== null
            ? t(group.numberEnd === null ? 'series.episode' : 'series.episodeRange', { number: group.numberEnd === null ? group.number : `${group.number}–${group.numberEnd}` })
            : group.airDate && formatDay(group.airDate, i18n.language)
        return (
          <section key={index}>
            <h5>
              {seasonName(t, group.season)}, {name}
              {group.title && `: ${group.title}`}
            </h5>
            <FileGroup group={group} server={server} />
          </section>
        )
      })}
    </>
  )
}
