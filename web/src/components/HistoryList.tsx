import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { formatDate, languageName } from '../format'
import { useAction, useLoad } from '../useAction'
import { PersonAvatar } from './Avatar'
import { Badge } from './Badge'
import { Button } from './Button'
import { Card } from './Card'
import { ServerIcon, ServerName } from './ServerIcon'
import { describeWork } from '../works'

interface Entry {
  historyId: string
  at: string
  user: string | null
  userId: string | null
  instance: string | null
  mediaId: string | null
  movieTitle: string | null
  action: 'create' | 'edit' | 'decision' | 'undo'
  field: string | null
  language: string
  old: any
  new: any
  undone: boolean
  canUndo: boolean
}

/** Historia całego katalogu albo jednego filmu. */
export function HistoryList({ mediaId, onUndone }: { mediaId?: string; onUndone?: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [page, setPage] = useState(1)
  const { data, reload, alert: loadAlert } = useLoad<{ hasMore: boolean; entries: Entry[] }>(
    `/api/admin/history?page=${page}${mediaId ? `&mediaId=${mediaId}` : ''}`,
  )

  const text = (field: string, state: any): string => {
    const value = state?.value
    if (field === 'cover') return t(value ? 'history.coverSet' : 'history.empty')
    if (typeof value === 'boolean') return t(value ? 'history.yes' : 'history.no')
    if (field === 'seriesStatus' && value) return t(`series.states.${value}`)
    if (Array.isArray(value)) return value.join(', ')
    return value == null ? t('history.empty') : String(value)
  }

  const describe = (entry: Entry) => {
    if (entry.action === 'create') return t('history.create')
    if (entry.field === 'work') return describeWork(t, entry.old, entry.new)
    if (entry.action === 'edit') {
      const language = entry.language ? ` (${languageName(entry.language, i18n.language)})` : ''
      const [before, after] = [text(entry.field!, entry.old), text(entry.field!, entry.new)]
      const replaced = entry.field === 'cover' && entry.old?.value && entry.new?.value && entry.old.value.sha256 !== entry.new.value.sha256
      const change = replaced ? t('history.coverReplaced') : before === after ? t(entry.new?.manual ? 'history.protected' : 'history.released') : `${before} → ${after}`
      return `${t(`history.fields.${entry.field}`)}${language}: ${change}`
    }
    const decision = entry.action === 'decision' ? entry.new : entry.old
    const what = t(decision.action === 'ignore' ? 'history.ignored' : 'history.matched', { title: decision.title })
    return entry.action === 'undo' ? t('history.undo', { what }) : what
  }

  const undo = (entry: Entry) =>
    run(async () => {
      try {
        await api('POST', `/api/admin/history/${entry.historyId}/undo`, {})
      } finally {
        await reload()
        await onUndone?.()
      }
    })

  return (
    <>
      {alert || loadAlert}
      {data?.entries.length === 0 && <p>{t('history.none')}</p>}
      {data?.entries.map((entry) => (
        <Card key={entry.historyId}>
          <p>{describe(entry)}</p>
          <small>
            {entry.user && <PersonAvatar person={entry.userId} name={entry.user} />} {formatDate(entry.at, i18n.language)} · {!entry.user && <ServerIcon server={entry.instance} />}{entry.user ?? t('history.import', { name: entry.instance ?? '?' })}
            {entry.user && entry.instance && <> · <ServerName name={entry.instance} /></>}
          </small>
          {!mediaId && entry.mediaId && <Link to={`/movies/${entry.mediaId}/edit`}>{entry.movieTitle}</Link>}
          {entry.undone && <Badge>{t('history.undone')}</Badge>}
          {entry.canUndo && (
            <Button kind="secondary" disabled={busy} onClick={() => void undo(entry)}>
              {t('history.undoButton')}
            </Button>
          )}
        </Card>
      ))}
      {data && (page > 1 || data.hasMore) && (
        <div>
          <Button kind="secondary" disabled={page === 1} onClick={() => setPage(page - 1)}>
            {t('history.newer')}
          </Button>{' '}
          <Button kind="secondary" disabled={!data.hasMore} onClick={() => setPage(page + 1)}>
            {t('history.older')}
          </Button>
        </div>
      )}
    </>
  )
}
