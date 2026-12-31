import type { TFunction } from 'i18next'
import { useTranslation } from 'react-i18next'
import { useLocation } from 'react-router'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { AskLink } from '../components/AskLink'
import { Button } from '../components/Button'
import { Empty } from '../components/Empty'
import { Heading } from '../components/Heading'
import { RequestCard, RequestState, useTitleName, type RequestTitle, type TitleRequest } from '../components/RequestCard'
import { ServerIcon } from '../components/ServerIcon'
import { formatAgo } from '../format'
import { useAction, useLoad } from '../useAction'
import styles from './Requests.module.css'

interface MyRequests {
  limit: number
  open: number
  servers: number
  requests: { request: TitleRequest; title?: RequestTitle }[]
}

const isOpen = (request: TitleRequest) => request.state === 'new' || request.state === 'accepted'

/** Moje prośby: otwarte na górze, zakończone pod spodem. */
export function Requests() {
  const { t, i18n } = useTranslation()
  const sent = (useLocation().state as { sent?: string } | null)?.sent
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<MyRequests>(`/api/requests?lang=${i18n.language}`)
  const nameOf = useTitleName()
  const remove = (request: TitleRequest, name: string) =>
    run(async () => {
      if (isOpen(request) && !window.confirm(t('requests.withdrawConfirm', { title: name }))) return
      await api('DELETE', `/api/requests/${request.requestId}`)
      await reload()
    })
  return (
    <>
      <Heading level={2} text={t('requests.title')}>
        {data && data.servers > 0 && <AskLink text={t('requests.new')} />}
      </Heading>
      <p>{t('requests.hint')}</p>
      {sent && <p role="status">{t('requests.sent', { title: sent })}</p>}
      {alert || loadAlert}
      {data?.servers === 0 && <p>{t('requests.noServers')}</p>}
      {data && data.servers > 0 && <p>{t('requests.used', { open: data.open, limit: data.limit })}</p>}
      {data?.requests.length === 0 && <Empty picture="empty" text={t('requests.empty')} />}
      {data && data.requests.length > 0 && (
        <ul className={styles.list}>
          {data.requests.map(({ request, title }) => (
            <li key={request.requestId}>
              <RequestCard title={title} type={request.type} stamp={<RequestState state={request.state} />}>
                <RequestFacts request={request} />
                {request.state === 'rejected' && request.reason && <p>{t('requests.reason', { reason: request.reason })}</p>}
                <small>{t(`requests.dates.${request.state}`, { date: formatAgo(request.changedAt, i18n.language) })}</small>
                <Actions>
                  <Button kind="secondary" disabled={busy} aria-label={t(isOpen(request) ? 'requests.withdrawTitle' : 'requests.forgetTitle', { title: nameOf(title) })} onClick={() => void remove(request, nameOf(title))}>
                    {t(isOpen(request) ? 'requests.withdraw' : 'requests.forget')}
                  </Button>
                </Actions>
              </RequestCard>
            </li>
          ))}
        </ul>
      )}
    </>
  )
}

/** Serwer, sezony i liczba chętnych. */
export function RequestFacts({ request }: { request: TitleRequest }) {
  const { t } = useTranslation()
  return (
    <p>
      <ServerIcon server={request.serverId ?? request.server} />
      {[t('requests.onServer', { server: request.server }), request.type === 'series' && seasonsText(t, request.seasons), t('requests.people', { count: request.people })].filter(Boolean).join(' · ')}
    </p>
  )
}

/** Sezon 0 to odcinki specjalne. */
export const seasonsText = (t: TFunction, seasons: number[]) => {
  const numbers = seasons.filter((season) => season > 0)
  if (seasons.length === 0) return t('requests.wholeSeries')
  if (numbers.length === 0) return t('requests.specials')
  return t('requests.seasonList', { count: numbers.length, list: numbers.join(', ') }) + (numbers.length < seasons.length ? t('requests.andSpecials') : '')
}
