import { useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useLocation, useNavigationType } from 'react-router'
import { api } from '../api'
import { columns as allColumns, complete, conditions, parse, sentence, usualColumns, type FileList, type Overview, type Values, type View } from '../files'
import { formatBytes } from '../format'
import { useAction, useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import { Actions } from './Actions'
import { Button } from './Button'
import { ChoiceFilter } from './ChoiceFilter'
import { Empty } from './Empty'
import { Checkbox } from './Field'
import { FileEditor } from './FileEditor'
import { FileLimits } from './FileLimits'
import styles from './Files.module.css'
import { FileSave } from './FileSave'
import { FileTable } from './FileTable'
import { Message } from './Message'
import { Pages } from './Pages'
import { Select } from './Select'
import { ServerIcons } from './ServerIcon'

export const fileParams = ['area', 'kind', 'preset', 'filter', 'sort', 'desc', 'column', 'skipped'] as const

/** Dawne działy „Słaba jakość” i „Bez polskiego” są teraz gotowymi filtrami. Stare linki prowadzą do nich. */
const formerPreset = (area?: string, kind?: string) =>
  area === 'quality' ? (kind === 'unknown' ? 'noData' : 'low') : area === 'polish' ? (kind === 'audio' ? 'noPolishAudio' : kind === 'subtitles' ? 'noPolishSubtitles' : 'noPolish') : undefined

const everything: View = { filter: { match: 'all', items: [] }, area: 'other' }

/** Pliki z filtrem. Na wierzchu są gotowe filtry, a edytor otwiera się dopiero na życzenie. */
export function Files({ isMainAdmin, onChanged }: { isMainAdmin: boolean; onChanged: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { values, change, toPage, page } = useFilters(fileParams)
  const { data: overview, reload: reloadOverview, alert: overviewAlert } = useLoad<Overview>('/api/admin/files/overview')
  const [panel, setPanel] = useState<'edit' | 'limits'>()
  const [hidden, setHidden] = useState(false)
  const [done, setDone] = useState('')
  const heading = useRef<HTMLHeadingElement>(null)
  const { busy, run, alert: hideAlert } = useAction()
  // Edytor pamięta niedokończone warunki, więc po Wstecz i po wyborze innego filtra zaczyna od nowa.
  const [location, type] = [useLocation(), useNavigationType()]
  const [back, setBack] = useState(location.key)
  if (type === 'POP' && back !== location.key) setBack(location.key)

  const key = values.preset.at(-1) ?? formerPreset(values.area.at(-1), values.kind.at(-1)) ?? 'doubt'
  const preset = overview?.presets.find((item) => item.key === key)
  const own = overview?.own.find((item) => item.id === key)
  const shared = overview?.shared.find((item) => item.id === key)
  const base = preset?.view ?? own?.view ?? shared?.view ?? everything
  const filter = parse(values.filter.at(-1)) ?? base.filter
  const sort = ['title', ...allColumns].find((item) => item === values.sort.at(-1)) ?? base.sort ?? 'title'
  const desc = values.sort.length > 0 ? values.desc.at(-1) === 'true' : !!base.desc
  const byWatched = conditions(filter).some((condition) => condition.field === 'watched')
  const chosen = values.column.length > 0 ? values.column : (base.columns ?? (byWatched ? ['watched', 'size', 'added', 'quality', 'library'] : usualColumns(base.area)))
  const shownColumns = allColumns.filter((column) => chosen.includes(column))
  const skipped = values.skipped.at(-1) === 'true'
  const changed = JSON.stringify(filter) !== JSON.stringify(base.filter)
  const search = new URLSearchParams([['lang', i18n.language], ['filter', JSON.stringify(filter)], ['area', base.area], ['sort', sort], ...(desc ? [['desc', 'true']] : []), ...(skipped ? [['skipped', 'true']] : [])] as [string, string][]).toString()
  // Tę kolumnę serwer liczy tylko wtedy, gdy ktoś jej potrzebuje.
  const withWatched = shownColumns.includes('watched') ? `${search}&column=watched` : search

  const pick = (next: string) => {
    setDone('')
    change({ area: ['files'], kind: [], preset: [next], filter: [], sort: [], desc: [], column: [], skipped: [] })
  }
  const refresh = async (text: string, reload: () => Promise<void>) => {
    await Promise.all([reload(), reloadOverview(), onChanged()])
    setDone(text)
    heading.current?.focus()
  }
  const chip = (id: string, name: string, count: number | null) => (
    <button key={id} type="button" aria-pressed={id === key} onClick={() => pick(id)}>
      {name} <b>{count === null ? '–' : count.toLocaleString(i18n.language)}</b>
    </button>
  )
  const option = (id: string, name: string, count: number | null, group: string) => ({ value: id, label: `${name} (${count === null ? '–' : count.toLocaleString(i18n.language)})`, group })
  if (!overview) return overviewAlert || <p role="status">{t('files.loading')}</p>
  const missing = overview.servers.filter((server) => server.hasFiles && !server.fileData)
  const unseen = overview.presets.filter((item) => item.hidden)

  return (
    <>
      <h3 ref={heading} tabIndex={-1}>
        {t('tidy.areas.files')}
      </h3>
      <p>{t('files.about')}</p>
      {missing.length > 0 && <Message kind="warning"><ServerIcons servers={missing.map((server) => server.instanceId)} />{t('files.oldPlugin', { servers: missing.map((server) => server.name).join(', ') })}</Message>}
      <div className={styles.phone}>
        <Select
          label={t('files.pick')}
          value={key}
          options={[
            ...overview.presets.map((item) => option(item.key, t(`files.names.${item.key}`), item.count, t(item.hidden ? 'files.hiddenPresets' : 'files.presets'))),
            option('all', t('files.names.all'), overview.total, t('files.presets')),
            ...overview.own.map((item) => option(item.id, item.name, item.count, t('files.own'))),
            ...overview.shared.map((item) => option(item.id, item.name, item.count, t('files.shared'))),
          ]}
          onChange={(event) => pick(event.target.value)}
        />
      </div>
      <div className={styles.wide}>
        <div className={styles.chips} role="group" aria-label={t('files.presets')}>
          {overview.presets.filter((item) => !item.hidden || item.key === key).map((item) => chip(item.key, t(`files.names.${item.key}`), item.count))}
          {chip('all', t('files.names.all'), overview.total)}
        </div>
        {unseen.length > 0 && (
          <div>
            <Button type="button" kind="link" aria-expanded={hidden} onClick={() => setHidden(!hidden)}>
              {t(hidden ? 'files.hideHidden' : 'files.showHidden', { number: unseen.length })}
            </Button>
            {hidden && (
              <div className={styles.chips} role="group" aria-label={t('files.hiddenPresets')}>
                {unseen.filter((item) => item.key !== key).map((item) => chip(item.key, t(`files.names.${item.key}`), item.count))}
              </div>
            )}
          </div>
        )}
        {overview.own.length > 0 && (
          <div>
            <h4>{t('files.own')}</h4>
            <div className={styles.chips} role="group" aria-label={t('files.own')}>
              {overview.own.map((item) => chip(item.id, item.name, item.count))}
            </div>
          </div>
        )}
        {overview.shared.length > 0 && (
          <div>
            <h4>{t('files.shared')}</h4>
            <div className={styles.chips} role="group" aria-label={t('files.shared')}>
              {overview.shared.map((item) => chip(item.id, item.name, item.count))}
            </div>
          </div>
        )}
      </div>
      <Found
        search={withWatched}
        page={page}
        text={(list) => sentence(t, i18n.language, filter, overview.servers, list)}
        needsValues={conditions(filter).some((condition) => condition.field === 'genre')}
        tools={(reload) => (
          <>
            <Actions>
              <Button type="button" kind="secondary" aria-expanded={panel === 'edit'} onClick={() => setPanel(panel === 'edit' ? undefined : 'edit')}>
                {t('files.edit')}
              </Button>
              <Button type="button" kind="secondary" aria-expanded={panel === 'limits'} onClick={() => setPanel(panel === 'limits' ? undefined : 'limits')}>
                {t('files.limits.title')}
              </Button>
              {changed && (
                <Button type="button" kind="link" onClick={() => {
                  setBack(`${location.key} cofnij`)
                  change({ filter: [] })
                }}>
                  {t('files.undo')}
                </Button>
              )}
              {preset && (
                <Button type="button" kind="link" disabled={busy} onClick={() => void run(async () => {
                  await api('PUT', '/api/admin/files/presets', { preset: preset.key, hidden: !preset.hidden })
                  await reloadOverview()
                })}>
                  {t(preset.hidden ? 'files.showPreset' : 'files.hidePreset')}
                </Button>
              )}
            </Actions>
            {hideAlert}
            {panel === 'edit' && (
              <div className={styles.panel}>
                <FileEditor key={`${key} ${back}`} filter={filter} servers={overview.servers} max={overview.maxConditions} onChange={(next) => change({ filter: JSON.stringify(next) === JSON.stringify(base.filter) ? [] : [JSON.stringify(next)] }, true)} />
                <FileSave
                  key={`zapis ${key}`}
                  view={{ filter: complete(filter), area: base.area, sort, desc, columns: shownColumns }}
                  saved={own}
                  own={overview.own}
                  max={overview.max}
                  isMainAdmin={isMainAdmin}
                  onSaved={async (id, text) => {
                    await reloadOverview()
                    pick(id ?? 'doubt')
                    setDone(text)
                    heading.current?.focus()
                  }}
                />
              </div>
            )}
            {panel === 'limits' && (
              <div className={styles.panel}>
                <FileLimits servers={overview.servers} defaults={overview.defaults} onChanged={(text) => refresh(text, reload)} />
              </div>
            )}
            {(byWatched || shownColumns.includes('watched')) && <WatchedNote servers={overview.servers} />}
            <div role="status">{done && <p>{done}</p>}</div>
            <div className={styles.view}>
              <ChoiceFilter label={t('files.showColumns')} options={allColumns.map((column) => ({ value: column, label: t(`files.columns.${column}`) }))} chosen={{ values: shownColumns, all: false, without: [] }} onChange={({ values: next }) => next.length > 0 && change({ column: next })} />
              {/* Na telefonie nagłówki kolumn są schowane, więc kolejność wybiera się tutaj. */}
              <Select
                label={t('tidy.sort')}
                value={`${sort} ${desc}`}
                options={['title', ...allColumns].flatMap((column) => [false, true].map((down) => ({ value: `${column} ${down}`, label: `${t(`files.columns.${column}`)} ${down ? '▾' : '▴'} ${t(down ? 'files.down' : 'files.up')}` })))}
                onChange={(event) => {
                  const [column, down] = event.target.value.split(' ')
                  change({ sort: [column], desc: down === 'true' ? ['true'] : [] })
                }}
              />
              <Checkbox label={t('files.showSkipped')} checked={skipped} onChange={() => change({ skipped: skipped ? [] : ['true'] })} />
              <a href={`/api/admin/files/export?${search}${shownColumns.map((column) => `&column=${column}`).join('')}`} download>
                {t('tidy.export')}
              </a>
            </div>
          </>
        )}
        table={(list, reload) =>
          list.total === 0 ? (
            <Empty picture={skipped || base.area === 'doubt' ? 'nothing' : 'empty'} text={t(skipped ? 'tidy.noSkipped' : 'files.nothing')} />
          ) : (
            <>
              <FileTable
                rows={list.rows}
                columns={shownColumns}
                sort={sort}
                desc={desc}
                area={base.area}
                skipped={skipped}
                servers={overview.servers}
                search={withWatched}
                onSort={(column) => change({ sort: [column], desc: sort === column && !desc ? ['true'] : [] })}
                onChanged={(text) => refresh(text, reload)}
              />
              <Pages list={list} onPage={toPage} />
            </>
          )
        }
      />
    </>
  )
}

/** „Nikt” bez tej liczby byłoby mylące: ktoś mógłby na tej podstawie usunąć film, który inni oglądają. */
function WatchedNote({ servers }: { servers: Overview['servers'] }) {
  const { t } = useTranslation()
  return (
    <Message kind="warning">
      <ServerIcons servers={servers.filter((server) => server.hasFiles).map((server) => server.instanceId)} />
      {t('files.watched.note')} {servers.filter((server) => server.hasFiles).map((server) => t('files.watched.accounts', { server: server.name, count: server.linked ?? 0, reporting: server.reporting ?? 0 })).join(' ')}
    </Message>
  )
}

interface FoundProps {
  search: string
  page: number
  text: (values?: Values) => string
  /** Nazwy gatunków są tylko w bibliotece, więc wczytują się wtedy, gdy zdanie ich potrzebuje. */
  needsValues: boolean
  tools: (reload: () => Promise<void>) => React.ReactNode
  table: (list: FileList, reload: () => Promise<void>) => React.ReactNode
}

/** Zdanie o tym, co widać, liczby i lista. Do przyjścia nowych wyników zostają poprzednie. */
function Found({ search, page, text, needsValues, tools, table }: FoundProps) {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<FileList>(`/api/admin/files?${search}&page=${page}`, true)
  return (
    <>
      <div className={styles.found}>
        <p className={styles.sentence}>{needsValues ? <Named text={text} /> : text()}</p>
        <p role="status">{data && [t('files.found', { count: data.files, number: data.files.toLocaleString(i18n.language) }), data.bytes > 0 && formatBytes(data.bytes, i18n.language)].filter(Boolean).join(' · ')}</p>
      </div>
      {tools(reload)}
      {alert}
      {data && table(data, reload)}
    </>
  )
}

function Named({ text }: Pick<FoundProps, 'text'>) {
  return text(useLoad<Values>('/api/admin/files/values').data)
}
