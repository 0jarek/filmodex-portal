import { useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router'
import { Empty } from '../components/Empty'
import { Checkbox } from '../components/Field'
import { Files } from '../components/Files'
import { FilterRow } from '../components/Filters'
import { Heading } from '../components/Heading'
import { Message } from '../components/Message'
import { Pages } from '../components/Pages'
import { Select } from '../components/Select'
import { ServerIcon, ServerIcons } from '../components/ServerIcon'
import { TidyCard } from '../components/TidyCard'
import { formatBytes } from '../format'
import { areas, kinds, type Area, type TidyList } from '../tidy'
import { useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import styles from './Tidy.module.css'

const sorts = { gaps: ['title', 'count', 'newest'], duplicates: ['title', 'count', 'size', 'newest'] }

/** Braki w serialach i porządki w bibliotekach. Portal tylko podpowiada, więc nie ma tu przycisku, który coś kasuje. */
export function Tidy({ isMainAdmin }: { isMainAdmin: boolean }) {
  const { t, i18n } = useTranslation()
  const navigate = useNavigate()
  const { values, change, toPage, query } = useFilters(['area', 'kind', 'server', 'library', 'sort', 'skipped', 'specials'] as const)
  // Dział plików ma własne filtry w adresie i własny ekran.
  const files = ['files', 'quality', 'polish'].includes(values.area.at(-1) ?? '')
  const area: Area = areas.find((item) => item === values.area.at(-1)) ?? 'gaps'
  const kind = kinds[area].find((item) => item === values.kind.at(-1)) ?? kinds[area][0]
  const skipped = values.skipped.at(-1) === 'true'
  const search = files ? `lang=${i18n.language}` : query(i18n.language)
  const { data, reload, alert } = useLoad<TidyList>(`/api/admin/tidy?${search}`, true)
  const counts = data?.counts[area]
  // Do przyjścia nowych danych widać poprzednie, ale tylko z tego samego działu.
  const list = !files && data?.area === area && data.skipped === skipped ? data : undefined
  const number = (value: number) => value.toLocaleString(i18n.language)
  const server = data?.servers.find((item) => item.instanceId === values.server.at(-1)) ?? (data?.servers.length === 1 ? data.servers[0] : undefined)
  const importing = data?.servers.filter((item) => item.importing && (!server || item === server)) ?? []
  const heading = useRef<HTMLHeadingElement>(null)
  const [done, setDone] = useState('')
  /** Karta mogła zniknąć razem z przyciskiem, więc klawiatura wraca na początek listy. */
  const changed = async (text: string) => {
    await reload()
    setDone(text)
    heading.current?.focus()
  }
  const one = (value: string) => (value ? [value] : [])

  const lists = () => (
    <>
      <h3 ref={heading} tabIndex={-1}>
        {t(`tidy.areas.${area}`)}
      </h3>
      <p>{t(`tidy.about.${area}`)}</p>
      <FilterRow>
        {!skipped && (
          <Select
            label={t('tidy.show')}
            value={kind}
            options={kinds[area].map((value) => ({ value, label: `${t(`tidy.kinds.${area}.${value}`)}${counts ? ` (${number(counts[value])})` : ''}` }))}
            onChange={(event) => change({ kind: event.target.value === kinds[area][0] ? [] : [event.target.value] })}
          />
        )}
        {data && data.servers.length > 1 && (
          <Select
            label={t('requests.filterServer')}
            picture={<ServerIcon server={values.server.at(-1)} />}
            value={values.server.at(-1) ?? ''}
            options={[{ value: '', label: t('requests.allServers') }, ...data.servers.map((item) => ({ value: item.instanceId, label: item.name }))]}
            onChange={(event) => change({ server: one(event.target.value), library: [] })}
          />
        )}
        {server && server.libraries.length > 1 && (
          <Select
            label={t('tidy.library')}
            value={values.library.at(-1) ?? ''}
            options={[{ value: '', label: t('tidy.allLibraries') }, ...server.libraries.map((item) => ({ value: item.libraryId, label: item.name }))]}
            onChange={(event) => change({ library: one(event.target.value) })}
          />
        )}
        <Select
          label={t('tidy.sort')}
          value={values.sort.at(-1) ?? 'title'}
          options={sorts[area].map((value) => ({ value, label: t(`tidy.sorts.${value}`) }))}
          onChange={(event) => change({ sort: event.target.value === 'title' ? [] : [event.target.value] })}
        />
      </FilterRow>
      <div className={styles.switches}>
        {area === 'gaps' && <Checkbox label={t('tidy.specials')} checked={values.specials.at(-1) === 'true'} onChange={(event) => change({ specials: event.target.checked ? ['true'] : [] })} />}
        <Checkbox label={t('tidy.showSkipped', { number: counts?.skipped ?? 0 })} checked={skipped} onChange={() => change({ skipped: skipped ? [] : ['true'], kind: [] })} />
        {list && list.total > 0 && (
          <a href={`/api/admin/tidy/export?${search}`} download>
            {t('tidy.export')}
          </a>
        )}
      </div>
      {importing.length > 0 && <Message kind="warning"><ServerIcons servers={importing.map((item) => item.instanceId)} />{t('tidy.importing', { servers: importing.map((item) => item.name).join(', ') })}</Message>}
      {alert}
      <div role="status">{done && <p>{done}</p>}</div>
      {list?.total === 0 && <Empty picture={skipped || kind === kinds[area][0] ? 'nothing' : 'empty'} text={t(skipped ? 'tidy.noSkipped' : kind === kinds[area][0] ? `tidy.none.${area}` : 'tidy.noneHere')} />}
      {list && list.rows.length > 0 && (
        <ul className={area === 'duplicates' ? `${styles.list} ${styles.wide}` : styles.list}>
          {list.rows.map((row) => (
            <li key={`${area} ${row.instanceId} ${row.mediaId}`}>
              <TidyCard row={row} area={area} skipped={skipped} server={list.servers.find((item) => item.instanceId === row.instanceId)!} onChanged={changed} />
            </li>
          ))}
        </ul>
      )}
      {list && <Pages list={list} onPage={toPage} />}
    </>
  )

  return (
    <>
      <Heading level={2} text={t('tidy.title')} />
      <p>{t('tidy.hint')}</p>
      <div role="group" aria-label={t('tidy.choose')} className={styles.areas}>
        {areas.map((item) => (
          <button key={item} type="button" aria-pressed={!files && item === area} onClick={() => {
            setDone('')
            navigate(item === 'gaps' ? '/library' : `/library?area=${item}`)
          }}>
            <b>{data ? number(data.counts[item][kinds[item][0]]) : '–'}</b>
            <span>{t(`tidy.areas.${item}`)}</span>
            {data && (
              <small>
                {t(`tidy.items.${item}`, { count: data.counts[item].items, number: number(data.counts[item].items) })}
                {item === 'duplicates' && data.extraBytes > 0 && `, ${formatBytes(data.extraBytes, i18n.language)}`}
              </small>
            )}
          </button>
        ))}
        <button type="button" aria-pressed={files} onClick={() => navigate('/library?area=files')}>
          <b>{data ? number(data.counts.files.doubt) : '–'}</b>
          <span>{t('tidy.areas.files')}</span>
          {data && <small>{t('tidy.items.files', { count: data.counts.files.sure, number: number(data.counts.files.sure) })}</small>}
        </button>
      </div>
      {files ? <Files isMainAdmin={isMainAdmin} onChanged={reload} /> : lists()}
    </>
  )
}
