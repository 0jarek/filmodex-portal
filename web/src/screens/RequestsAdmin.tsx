import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api, type Instance, type User } from '../api'
import { Actions } from '../components/Actions'
import { Faces } from '../components/Avatar'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Empty } from '../components/Empty'
import { Field } from '../components/Field'
import { FilterRow } from '../components/Filters'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { Pages } from '../components/Pages'
import { RequestCard, RequestState, useTitleName, type RequestTitle, type TitleRequest } from '../components/RequestCard'
import { Select } from '../components/Select'
import { ServerIcon } from '../components/ServerIcon'
import { formatAgo } from '../format'
import { refreshNotices } from '../notices'
import { useAction, useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import { RequestFacts } from './Requests'
import styles from './RequestsAdmin.module.css'
import lists from './Requests.module.css'

const states = ['new', 'accepted', 'rejected', 'done'] as const

interface Entry {
  request: TitleRequest
  title?: RequestTitle
  /** Nazwy chętnych. Widzi je tylko administrator serwera. */
  people: string[]
  personIds: string[]
}

interface AllRequests {
  page: number
  pageSize: number
  counts: Record<(typeof states)[number], number>
  requests: Entry[]
}

/** Prośby na serwerach, którymi ta osoba zarządza. */
export function RequestsAdmin({ user }: { user: User }) {
  const { t, i18n } = useTranslation()
  const { values, change, toPage, page } = useFilters(['state', 'server', 'media'] as const)
  const state = states.find((item) => item === values.state.at(-1)) ?? 'new'
  const server = values.server.at(-1) ?? ''
  // Z liczby chętnych przy tytule: otwarte prośby tylko o niego.
  const media = values.media.at(-1)
  const servers = useLoad<Instance[]>('/api/admin/instances')
  const { data, reload, alert } = useLoad<AllRequests>(`/api/admin/requests?${new URLSearchParams({ state, page: String(page), lang: i18n.language, ...(server && { server }), ...(media && { media }) })}`)
  const active = servers.data?.filter((item) => item.status === 'active') ?? []
  const done = async () => {
    refreshNotices()
    await reload()
  }
  return (
    <>
      <Heading level={2} text={t('requests.adminTitle')} />
      <p>{t('requests.adminHint')}</p>
      <FilterRow>
        {media ? (
          <p>
            {t('requests.oneTitle')} <Link to="/requests/manage">{t('requests.allTitles')}</Link>
          </p>
        ) : (
          <Select
            label={t('requests.show')}
            value={state}
            options={states.map((value) => ({ value, label: `${t(`requests.lists.${value}`)}${data ? ` (${data.counts[value]})` : ''}` }))}
            onChange={(event) => change({ state: event.target.value === 'new' ? [] : [event.target.value] })}
          />
        )}
        {active.length > 1 && (
          <Select
            label={t('requests.filterServer')}
            picture={<ServerIcon server={server} />}
            value={server}
            options={[{ value: '', label: t('requests.allServers') }, ...active.map((item) => ({ value: item.instanceId, label: item.name }))]}
            onChange={(event) => change({ server: event.target.value ? [event.target.value] : [] })}
          />
        )}
      </FilterRow>
      {alert || servers.alert}
      {data?.requests.length === 0 && <Empty picture={state === 'new' ? 'empty' : 'nothing'} text={t(media ? 'requests.none.title' : `requests.none.${state}`)} />}
      {data && data.requests.length > 0 && (
        <ul className={lists.list}>
          {data.requests.map((entry) => (
            <li key={entry.request.requestId}>
              <Decide entry={entry} onDone={done} />
            </li>
          ))}
        </ul>
      )}
      {data && !media && <Pages list={{ ...data, total: data.counts[state] }} onPage={toPage} />}
      {user.isMainAdmin && <Limit />}
    </>
  )
}

function Decide({ entry: { request, title, people, personIds }, onDone }: { entry: Entry; onDone: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [rejecting, setRejecting] = useState(false)
  const name = useTitleName()(title)
  const decide = async (state: 'accepted' | 'rejected', reason?: string) => {
    await api('PUT', `/api/admin/requests/${request.requestId}`, { state, reason })
    await onDone()
  }
  return (
    <RequestCard title={title} type={request.type} stamp={<RequestState state={request.state} />}>
      <RequestFacts request={request} />
      <p className={styles.people}><Faces people={people.map((name, index) => ({ id: personIds[index], name }))} /> {t('requests.askedBy', { names: people.join(', ') })}</p>
      <small>{t('requests.askedAt', { date: formatAgo(request.createdAt, i18n.language) })}</small>
      {request.state === 'rejected' && <p>{t('requests.reason', { reason: request.reason })}</p>}
      {alert}
      {request.state !== 'done' && !rejecting && (
        <Actions>
          {request.state !== 'accepted' && (
            <Button type="button" disabled={busy} aria-label={t('requests.acceptTitle', { title: name })} onClick={() => void run(() => decide('accepted'))}>
              {t('requests.accept')}
            </Button>
          )}
          {request.state !== 'rejected' && (
            <Button type="button" kind="secondary" disabled={busy} aria-label={t('requests.rejectTitle', { title: name })} onClick={() => setRejecting(true)}>
              {t('requests.reject')}
            </Button>
          )}
        </Actions>
      )}
      {rejecting && (
        <div className={styles.reason}>
          <Form
            submit={t('requests.reject')}
            before={
              <Button type="button" kind="secondary" onClick={() => setRejecting(false)}>
                {t('links.cancel')}
              </Button>
            }
            action={(data) => decide('rejected', String(data.get('reason')))}
          >
            <Field label={t('requests.reasonLabel')} hint={t('requests.reasonHint')} name="reason" maxLength={300} required autoFocus />
          </Form>
        </div>
      )}
    </RequestCard>
  )
}

/** Ile otwartych próśb może mieć jedna osoba. */
function Limit() {
  const { t } = useTranslation()
  const { data, reload, alert } = useLoad<{ maxOpen: number }>('/api/admin/requests/settings')
  const [saved, setSaved] = useState(false)
  if (!data) return alert || null
  return (
    <Card>
      <Form
        title={t('requests.limitTitle')}
        submit={t('requests.limitSave')}
        action={async (form) => {
          setSaved(false)
          await api('PUT', '/api/admin/requests/settings', { maxOpen: Number(form.get('maxOpen')) })
          await reload()
          setSaved(true)
        }}
      >
        <Field label={t('requests.limitLabel')} hint={t('requests.limitHint')} name="maxOpen" type="number" min={1} max={100} defaultValue={data.maxOpen} required />
        {saved && <p role="status">{t('requests.limitSaved')}</p>}
      </Form>
    </Card>
  )
}
