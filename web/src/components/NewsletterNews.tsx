import { useState, type MouseEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { formatDate } from '../format'
import { letters, toLocal, type Draft } from '../newsletters'
import { useLoad } from '../useAction'
import { Actions } from './Actions'
import { Button } from './Button'
import { Cover } from './Cover'
import { Checkbox, Field } from './Field'
import type { Kind } from './Filters'
import { Joined } from './Joined'
import { KindTabs } from './KindTabs'
import styles from './NewsletterNews.module.css'
import { Select } from './Select'
import { ServerIcon, ServerIcons } from './ServerIcon'
import { Tabs } from './Tabs'

interface NewsTitle {
  mediaId: string
  type: 'movie' | 'series'
  title: string
  year: number | null
  servers: string[]
  /** Nowe odcinki serialu. Przy filmie zero. */
  episodes: number
  coverUrl: string | null
  arrivedAt: string
}

const portion = 50
const daysAgo = (days: number) => new Date(Date.now() - days * 86_400_000).toISOString()

/** Co doszło w wybranym czasie: zaznaczanie i kolejność w mailu. */
export function NewsletterNews({ draft, lastUntil, onChange }: { draft: Draft; lastUntil: string | null; onChange: (part: Partial<Draft>) => void }) {
  const { t, i18n } = useTranslation()
  const { data, alert } = useLoad<{ total: number; titles: NewsTitle[] }>(`${letters}/news?${new URLSearchParams({ since: draft.since, until: draft.until, lang: i18n.language })}`, true)
  const [view, setView] = useState<'all' | 'chosen'>('all')
  const [kind, setKind] = useState<Kind>('all')
  const [server, setServer] = useState('')
  const [shown, setShown] = useState(portion)
  const [moved, setMoved] = useState('')

  const known = new Map(data?.titles.map((title) => [title.mediaId, title]))
  // Tytuł spoza okresu i tak nie trafi do maila, więc go nie liczymy. Wraca, gdy okres znów go obejmie.
  const chosen = draft.titles.filter((id) => known.has(id))
  const picked = new Set(chosen)
  const inServer = (data?.titles ?? []).filter((title) => !server || title.servers.includes(server))
  const matching = inServer.filter((title) => kind === 'all' || title.type === kind)
  const list = view === 'all' ? matching : chosen.map((id) => known.get(id)!)
  const servers = [...new Set(data?.titles.flatMap((title) => title.servers))].sort((a, b) => a.localeCompare(b, i18n.language))
  const left = matching.filter((title) => !picked.has(title.mediaId))

  const period = (since: string) => onChange({ since, until: new Date().toISOString() })
  const filter = (action: () => void) => {
    action()
    setShown(portion)
  }
  const move = (event: MouseEvent<HTMLButtonElement>, id: string, to: number) => {
    const from = chosen.indexOf(id)
    if (to < 0 || to >= chosen.length || to === from) return
    const next = chosen.filter((item) => item !== id)
    next.splice(to, 0, id)
    onChange({ titles: next })
    setMoved(t('newsletter.news.moved', { title: known.get(id)!.title, place: to + 1, count: next.length }))
    // Przestawiony wiersz mógłby zgubić klawiaturę.
    const button = event.currentTarget
    setTimeout(() => button.focus())
  }

  return (
    <div className={styles.news}>
      <h3>{t('newsletter.news.title')}</h3>
      <p>{t('newsletter.news.hint')}</p>
      <Actions>
        {lastUntil && (
          <Button type="button" kind="secondary" onClick={() => period(lastUntil)}>
            {t('newsletter.news.sinceLast')}
          </Button>
        )}
        {[7, 30].map((days) => (
          <Button key={days} type="button" kind="secondary" onClick={() => period(daysAgo(days))}>
            {t('newsletter.news.lastDays', { count: days })}
          </Button>
        ))}
      </Actions>
      <div className={styles.period}>
        {(['since', 'until'] as const).map((name) => (
          <Field key={name} label={t(`newsletter.news.${name}`)} type="datetime-local" value={toLocal(draft[name])} onChange={(event) => event.target.value && onChange({ [name]: new Date(event.target.value).toISOString() })} />
        ))}
      </div>
      {alert}
      {data && data.total === 0 && <p role="status">{t('newsletter.news.none')}</p>}
      {data && data.total > data.titles.length && <p>{t('newsletter.news.tooMany', { count: data.titles.length, total: data.total })}</p>}
      {data && data.total > 0 && (
        <>
          <Tabs
            label={t('newsletter.news.view')}
            value={view}
            options={[
              { value: 'all', label: t('newsletter.news.all', { number: data.titles.length }) },
              { value: 'chosen', label: t('newsletter.news.chosen', { number: chosen.length }) },
            ]}
            onChange={(value) => filter(() => setView(value))}
          />
          {view === 'all' && (
            <>
              <KindTabs
                kind={kind}
                counts={{ movie: inServer.filter((title) => title.type === 'movie').length, series: inServer.filter((title) => title.type === 'series').length }}
                onKind={(value) => filter(() => setKind(value))}
              />
              {servers.length > 1 && (
                <Select
                  label={t('newsletter.news.server')}
                  picture={<ServerIcon server={server} />}
                  value={server}
                  options={[{ value: '', label: t('newsletter.news.allServers') }, ...servers.map((name) => ({ value: name, label: name }))]}
                  onChange={(event) => filter(() => setServer(event.target.value))}
                />
              )}
              <Actions>
                <Button type="button" disabled={left.length === 0} onClick={() => onChange({ titles: [...chosen, ...left.map((title) => title.mediaId)] })}>
                  {t('newsletter.news.selectAll', { number: matching.length })}
                </Button>
                <Button
                  type="button"
                  kind="secondary"
                  disabled={left.length === matching.length}
                  onClick={() => onChange({ titles: chosen.filter((id) => !matching.some((title) => title.mediaId === id)) })}
                >
                  {t('newsletter.news.clearAll')}
                </Button>
              </Actions>
            </>
          )}
          <p role="status">{moved || t('newsletter.news.count', { number: chosen.length, count: draft.showMax })}</p>
          {list.length === 0 && <p>{t(view === 'all' ? 'newsletter.news.noMatch' : 'newsletter.news.noneChosen')}</p>}
          <ul className={styles.list} aria-label={t(view === 'all' ? 'newsletter.news.title' : 'newsletter.news.order')}>
            {list.slice(0, shown).map((title, index) => (
              <li key={title.mediaId}>
                <Cover url={title.coverUrl} />
                <div className={styles.facts}>
                  {view === 'all' ? (
                    <Checkbox
                      label={title.year ? `${title.title} (${title.year})` : title.title}
                      checked={picked.has(title.mediaId)}
                      onChange={() => {
                        setMoved('')
                        onChange({ titles: picked.has(title.mediaId) ? chosen.filter((id) => id !== title.mediaId) : [...chosen, title.mediaId] })
                      }}
                    />
                  ) : (
                    <b>
                      {index + 1}. {title.title} {title.year && `(${title.year})`}
                    </b>
                  )}
                  <small>
                    <Joined parts={[t(`kinds.one.${title.type}`), title.episodes > 0 && t('newsletter.news.episodes', { count: title.episodes }), title.servers.length > 0 && <><ServerIcons servers={title.servers} />{title.servers.join(', ')}</>, formatDate(title.arrivedAt, i18n.language)]} />
                  </small>
                  {view === 'chosen' && (
                    <Actions>
                      {([['toTop', 0], ['up', index - 1], ['down', index + 1]] as const).map(([name, to]) => (
                        <Button
                          key={name}
                          type="button"
                          kind="secondary"
                          aria-label={t(`newsletter.news.${name}Title`, { title: title.title })}
                          aria-disabled={name === 'down' ? index === chosen.length - 1 : index === 0}
                          onClick={(event) => move(event, title.mediaId, to)}
                        >
                          {t(`newsletter.news.${name}`)}
                        </Button>
                      ))}
                      <Button type="button" kind="link" aria-label={t('newsletter.news.dropTitle', { title: title.title })} onClick={() => onChange({ titles: chosen.filter((id) => id !== title.mediaId) })}>
                        {t('newsletter.news.drop')}
                      </Button>
                    </Actions>
                  )}
                </div>
              </li>
            ))}
          </ul>
          {list.length > shown && (
            <Button type="button" kind="secondary" onClick={() => setShown(shown + portion)}>
              {t('newsletter.news.more', { number: list.length - shown })}
            </Button>
          )}
        </>
      )}
      <div className={styles.period}>
        <Field
          label={t('newsletter.showMax')}
          hint={t('newsletter.showMaxHint')}
          type="number"
          min={1}
          max={50}
          defaultValue={draft.showMax}
          onChange={(event) => event.target.validity.valid && event.target.value && onChange({ showMax: Number(event.target.value) })}
        />
        <Select
          label={t('newsletter.whenEmpty')}
          value={draft.whenEmpty}
          options={(['text', 'nothing'] as const).map((value) => ({ value, label: t(`newsletter.empties.${value}`) }))}
          onChange={(event) => onChange({ whenEmpty: event.target.value as Draft['whenEmpty'] })}
        />
      </div>
    </div>
  )
}
