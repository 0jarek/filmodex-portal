import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useSearchParams } from 'react-router'
import type { Group, MovieRow } from '../api'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { DecisionForm } from '../components/DecisionForm'
import { Checkbox } from '../components/Field'
import { Heading } from '../components/Heading'
import { ListReports } from '../components/ListReports'
import { ServerName } from '../components/ServerIcon'
import { SourceDetails } from '../components/Sources'
import { useLoad } from '../useAction'

interface Queue {
  total: number
  pageSize: number
  groups: { item: Group; candidates: MovieRow[] }[]
}

export function Moderation() {
  const { t } = useTranslation()
  const [params, setParams] = useSearchParams()
  const ignored = params.get('ignored') === 'true'
  const page = Math.max(1, Number.parseInt(params.get('page') ?? '1', 10) || 1)
  // Zawężenie do serwera albo biblioteki przychodzi z ekranu Serwery.
  const narrowed = ['instance', 'library'].flatMap((name) => (params.get(name) ? [[name, params.get(name)!]] : []))
  const { data, reload, alert } = useLoad<Queue>(`/api/admin/moderation?${new URLSearchParams([['ignored', String(ignored)], ['page', String(page)], ...narrowed])}`)
  const [open, setOpen] = useState<string>()

  const show = (nextPage: number, nextIgnored: boolean) => setParams({ page: String(nextPage), ...(nextIgnored ? { ignored: 'true' } : {}), ...Object.fromEntries(narrowed) })
  const done = async () => {
    setOpen(undefined)
    await reload()
  }

  return (
    <>
      <Heading level={2} text={t('moderation.title')}>
        <Checkbox label={t('moderation.showIgnored')} checked={ignored} onChange={() => show(1, !ignored)} />
      </Heading>
      <p>
        {t('moderation.hint')} <Link to="/movies/new">{t('edit.newMovie')}</Link>
      </p>
      {narrowed.length > 0 && (
        <p>
          {t('moderation.narrowed')} <Link to="/moderation">{t('moderation.showAll')}</Link>
        </p>
      )}
      {alert}
      {data?.total === 0 && <p>{t(ignored ? 'moderation.noIgnored' : 'moderation.empty')}</p>}
      {data?.groups.map(({ item, candidates }) => {
        const id = item.instanceId + item.key
        return (
          <Card key={id}>
            <Heading level={3} text={item.title}>
              <Badge tone={item.reason === 'conflict' ? 'danger' : 'neutral'}>{t(`moderation.reasons.${item.reason}`, { context: item.type })}</Badge>
              {item.type === 'series' && <Badge>{t('moderation.series')}</Badge>}
            </Heading>
            <p><ServerName id={item.instanceId} name={item.instanceName} /></p>
            <SourceDetails group={item} />
            {candidates.map((movie) => (
              <p key={movie.mediaId}>
                {t('moderation.sameId')} <Link to={`/movies/${movie.mediaId}/edit`}>{movie.title}</Link> {movie.year && `(${movie.year})`}
              </p>
            ))}
            <Button kind={open === id ? 'secondary' : 'primary'} aria-expanded={open === id} onClick={() => setOpen(open === id ? undefined : id)}>
              {t(open === id ? 'moderation.close' : 'moderation.decide')}
            </Button>
            {open === id && <DecisionForm group={item} candidates={candidates} onDone={done} />}
          </Card>
        )
      })}
      {data && (page > 1 || data.total > page * data.pageSize) && (
        <div>
          <Button kind="secondary" disabled={page === 1} onClick={() => show(page - 1, ignored)}>
            {t('catalog.previous')}
          </Button>{' '}
          <Button kind="secondary" disabled={data.total <= page * data.pageSize} onClick={() => show(page + 1, ignored)}>
            {t('catalog.next')}
          </Button>
        </div>
      )}
      <ListReports />
    </>
  )
}
