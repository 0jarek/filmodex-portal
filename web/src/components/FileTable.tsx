import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { channelsName, codecName, doubtText, fixed, type FileRow, type FileServer, type TitleRow } from '../files'
import { formatBytes, formatDay, formatLength, languageName, rangeName } from '../format'
import { seasonName } from '../tidy'
import { useAction, useLoad } from '../useAction'
import { Badge } from './Badge'
import { Button } from './Button'
import { Joined } from './Joined'
import { ServerName } from './ServerIcon'
import styles from './FileTable.module.css'

interface Props {
  rows: TitleRow[]
  columns: string[]
  sort: string
  desc: boolean
  area: string
  skipped: boolean
  servers: FileServer[]
  /** Parametry listy, żeby odcinki spełniały ten sam filtr. */
  search: string
  onSort: (column: string) => void
  onChanged: (done: string) => Promise<void>
}

/** Lista plików. Serial rozwija się do sezonów, a sezon do odcinków. Na telefonie każdy wiersz jest kartą z podpisami kolumn. */
export function FileTable(props: Props) {
  const { t } = useTranslation()
  const { rows, columns, sort, desc, onSort } = props
  return (
    // Po zmianie wyglądu na karty przeglądarka gubi znaczenie tabeli, dlatego role są wpisane wprost.
    // Przy wielu kolumnach przewija się sama tabela, także z klawiatury.
    <div className={styles.scroll} role="region" aria-label={t('files.list')} tabIndex={0}>
      <table role="table" aria-label={t('files.table')} className={styles.table}>
        <thead role="rowgroup">
          <tr role="row">
            {['title', ...columns].map((column) => (
              <th key={column} role="columnheader" scope="col" aria-sort={sort === column ? (desc ? 'descending' : 'ascending') : undefined}>
                <button type="button" onClick={() => onSort(column)}>
                  {t(`files.columns.${column}`)}
                  <span aria-hidden="true">{sort === column ? (desc ? ' ▾' : ' ▴') : ''}</span>
                </button>
              </th>
            ))}
            <th role="columnheader" scope="col">
              {t('files.action')}
            </th>
          </tr>
        </thead>
        {rows.map((row) => (
          <Title key={`${row.instanceId} ${row.mediaId} ${row.file?.mark}`} {...props} row={row} />
        ))}
      </table>
    </div>
  )
}

function Title({ row, ...props }: Props & { row: TitleRow }) {
  const { t, i18n } = useTranslation()
  const { columns, area, skipped, servers, onChanged } = props
  const { busy, run, alert } = useAction()
  const [open, setOpen] = useState(false)
  const [seasons, setSeasons] = useState<(number | null)[]>([])
  const [version, setVersion] = useState(0)
  const server = servers.find((item) => item.instanceId === row.instanceId)
  const send = (path: string, name: string, body: object) =>
    run(async () => {
      await api('PUT', path, { instanceId: row.instanceId, mediaId: row.mediaId, area, skipped: !skipped, ...body })
      setVersion(version + 1)
      await onChanged(t(skipped ? 'tidy.nowRestored' : 'tidy.nowSkipped', { name }))
    })
  const button = (name: string, text: string, press: () => Promise<void>) => (
    <Button type="button" kind="link" disabled={busy} aria-label={t(skipped ? 'tidy.restoreTitle' : 'tidy.skipTitle', { name })} onClick={() => void press()}>
      {skipped ? t('tidy.restore') : text}
    </Button>
  )
  const whole = (season: number | null) => {
    const name = season === null ? row.title : `${row.title}, ${seasonName(t, season)}`
    return button(name, t(season === null ? (row.series ? 'tidy.skipSeries' : 'tidy.skip') : 'tidy.skipSeason'), () => send('/api/admin/tidy/skips', name, { season }))
  }
  /** Przywrócić można tylko to, co ktoś pominął: plik, sezon albo cały tytuł. */
  const single = (file: FileRow, name: string) =>
    file.skip === null || file.skip === 'file' ? button(name, t('tidy.skip'), () => send('/api/admin/files/skips', name, { file: file.mark })) : file.skip === 'title' && row.file ? whole(null) : null

  const { series } = row
  const serverName = server && <ServerName id={server.instanceId} name={server.name} />
  const facts = [t(`kinds.one.${row.type}`), !columns.includes('year') && row.year, servers.length > 1 && !columns.includes('server') && serverName]
  const cell = (column: string) => {
    if (!series) return <Cell file={row.file!} column={column} server={server} year={row.year} />
    if (column === 'size' && series.size !== null) return formatBytes(series.size, i18n.language)
    if (column === 'duration' && series.duration) return formatLength(series.duration, i18n.language)
    if (column === 'quality') return fixed.quality.filter((quality) => series.qualities.includes(quality)).join(', ') || t('files.unknown')
    if (column === 'doubt') return [series.sure > 0 && <Badge key="sure" tone="danger">{t('files.sure', { count: series.sure })}</Badge>, series.check > 0 && <Badge key="check">{t('files.check', { count: series.check })}</Badge>]
    if (column === 'watched') return t(`files.watched.${series.watched ?? 'unknown'}`)
    if (column === 'year') return row.year
    if (column === 'server') return serverName
    return <span aria-hidden="true">–</span>
  }
  return (
    <tbody role="rowgroup">
      <tr role="row">
        <th role="rowheader" scope="row">
          <Link to={`/movies/${row.mediaId}`}>{row.title}</Link>
          <small><Joined parts={facts} /></small>
          {series && (
            <Button type="button" kind="secondary" aria-expanded={open} aria-label={`${row.title}: ${t('files.matching', { count: series.files })}`} onClick={() => setOpen(!open)}>
              {t('files.matching', { count: series.files })} <span aria-hidden="true">{open ? '▴' : '▾'}</span>
            </Button>
          )}
          {alert}
        </th>
        {columns.map((column) => (
          <td key={column} role="cell">
            <span className={styles.label}>{t(`files.columns.${column}`)}</span>
            <div>{cell(column)}</div>
          </td>
        ))}
        <td role="cell">{series ? (!skipped || series.skip) && whole(null) : single(row.file!, row.title)}</td>
      </tr>
      {open &&
        series?.seasons.map(({ season, files, size, skipped: hidden }) => {
          const shown = seasons.includes(season)
          const name = seasonName(t, season)
          return [
            <tr key={season ?? 'none'} role="row" className={styles.season}>
              <th role="rowheader" scope="row" colSpan={columns.length + 1}>
                <Button type="button" kind="secondary" aria-expanded={shown} aria-label={`${row.title}, ${name}: ${t('files.matching', { count: files })}`} onClick={() => setSeasons(shown ? seasons.filter((item) => item !== season) : [...seasons, season])}>
                  {name}: {t('files.matching', { count: files })}
                  {size !== null && `, ${formatBytes(size, i18n.language)}`} <span aria-hidden="true">{shown ? '▴' : '▾'}</span>
                </Button>
              </th>
              <td role="cell">{season !== null && (!skipped || (hidden && !series.skip)) && whole(season)}</td>
            </tr>,
            shown && <Episodes key={`${season} ${version}`} {...props} row={row} season={season} single={single} />,
          ]
        })}
    </tbody>
  )
}

function Episodes({ row, season, columns, servers, search, single }: Props & { row: TitleRow; season: number | null; single: (file: FileRow, name: string) => React.ReactNode }) {
  const { t, i18n } = useTranslation()
  const { data, alert } = useLoad<FileRow[]>(`/api/admin/files/season/${row.instanceId}/${row.mediaId}?${season === null ? '' : `season=${season}&`}${search}`)
  if (alert || !data)
    return (
      <tr role="row">
        <td role="cell" colSpan={columns.length + 2}>
          {alert || <span role="status">{t('files.loading')}</span>}
        </td>
      </tr>
    )
  return data.map((file) => {
    const name = file.number !== null ? t(file.numberEnd === null ? 'series.episode' : 'series.episodeRange', { number: file.numberEnd === null ? file.number : `${file.number}–${file.numberEnd}` }) : file.airDate ? formatDay(file.airDate, i18n.language) : t('files.noNumber')
    return (
      <tr key={file.mark} role="row" className={styles.episode}>
        <th role="rowheader" scope="row">
          {name}
          {file.name && <small>{file.name}</small>}
        </th>
        {columns.map((column) => (
          <td key={column} role="cell">
            <span className={styles.label}>{t(`files.columns.${column}`)}</span>
            <div>
              <Cell file={file} column={column} server={servers.find((item) => item.instanceId === row.instanceId)} year={row.year} />
            </div>
          </td>
        ))}
        <td role="cell">{single(file, `${row.title}, ${seasonName(t, season)}, ${name}`)}</td>
      </tr>
    )
  })
}

/** Jedna wartość. Brak danych to zawsze „nie wiadomo”, a nie „brak”. */
function Cell({ file, column, server, year }: { file: FileRow; column: string; server?: FileServer; year: number | null }) {
  const { t, i18n } = useTranslation()
  const unknown = t('files.unknown')
  const amount = (value: number | null, digits = 1) => value?.toLocaleString(i18n.language, { maximumFractionDigits: digits })
  const languages = (codes: string[], unnamed: boolean) => [...codes.map((code) => languageName(code, i18n.language)), ...(unnamed ? [t('files.unnamed')] : [])].join(', ') || (file.isRead ? t('files.none') : unknown)
  switch (column) {
    case 'doubt':
      return file.doubts.length === 0 ? <span aria-hidden="true">–</span> : (
        <ul className={styles.doubts}>
          {file.doubts.map((doubt) => (
            <li key={doubt.reason}>
              <Badge tone={doubt.sure ? 'danger' : 'neutral'}>{t(`files.doubts.${doubt.sure ? 'sure' : 'check'}`)}</Badge> <b>{t(`files.reasons.${doubt.reason}`)}.</b> {doubtText(t, i18n.language, doubt)}
            </li>
          ))}
        </ul>
      )
    case 'quality': return file.quality ?? unknown
    case 'audio': return languages(file.audio, file.audioUnnamed)
    case 'subtitles': return languages(file.subtitles, file.subtitlesUnnamed)
    case 'size': return file.size === null ? unknown : formatBytes(file.size, i18n.language)
    case 'duration': return file.duration === null ? unknown : file.duration === 0 ? '0' : formatLength(file.duration, i18n.language)
    case 'bitrate': return file.bitrate === null ? unknown : t('files.units.bitrate', { value: amount(file.bitrate / 1e6, file.bitrate < 1e6 ? 2 : 1) })
    case 'perMinute': return file.perMinute === null ? unknown : t('files.units.size_mb', { value: amount(file.perMinute) })
    case 'videoCodec': return file.videoCodec ? codecName(file.videoCodec) : unknown
    case 'range': return file.range ? (rangeName(file.range) ?? 'SDR') : unknown
    case 'channels': return file.channels ? channelsName(file.channels) : unknown
    case 'container': return file.container?.toUpperCase() ?? unknown
    case 'frameRate': return amount(file.frameRate, 3) ?? unknown
    case 'bitDepth': return file.bitDepth === null ? unknown : t('files.units.bitDepth', { value: file.bitDepth })
    case 'watched': return t(`files.watched.${file.watched ?? 'unknown'}`)
    case 'copies': return file.copies
    case 'added': return file.added ? new Date(file.added).toLocaleDateString(i18n.language, { dateStyle: 'medium' }) : unknown
    case 'year': return year ?? unknown
    case 'server': return server && <ServerName id={server.instanceId} name={server.name} />
    default: return server?.libraries.find((library) => library.libraryId === file.libraryId)?.name ?? unknown
  }
}
