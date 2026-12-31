import { useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Actions } from '../components/Actions'
import { PersonAvatar } from '../components/Avatar'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Heading } from '../components/Heading'
import { Joined } from '../components/Joined'
import { ServerName } from '../components/ServerIcon'
import { countryName, formatDate } from '../format'
import { sourceName } from '../ratings'
import { useLoad } from '../useAction'

interface Entry {
  id: number
  at: string
  action: string
  actor: string | null
  actorId: string | null
  subject: string | null
  instance: string | null
  details: Record<string, unknown> | null
}

export function Audit() {
  const { t, i18n } = useTranslation()
  const [page, setPage] = useState(1)
  const { data, alert } = useLoad<{ hasMore: boolean; entries: Entry[] }>(`/api/admin/audit?page=${page}`)

  const describe = ({ actor, subject, instance, details }: Entry) => {
    const roles = details && 'mainAdmin' in details
      ? [details.mainAdmin && t('users.mainAdmin'), details.moderator && t('users.moderator'), (details.instances as string[]).length > 0 && t('users.instanceAdmin')]
          .filter(Boolean).join(', ') || t('audit.noRoles')
      : undefined
    const status = typeof details?.status === 'string' ? t(`status.${details.status}`) : undefined
    const method = typeof details?.method === 'string' ? details.method.split('+').map((part) => t(`audit.methods.${part}`)).join(' + ') : undefined
    const vod = typeof details?.country === 'string' ? `${t(details.enabled ? 'audit.on' : 'audit.off')}, ${countryName(details.country, i18n.language)}` : undefined
    const sign = typeof details?.ratingSource === 'string' ? sourceName(t, details.ratingSource) : undefined
    const refreshed = typeof details?.titles === 'number' ? t('audit.refreshed', details) : undefined
    const age = typeof details?.oldDays === 'number' ? t('audit.dataAge', details) : undefined
    const limit = typeof details?.sixMonths === 'boolean' ? t(details.sixMonths ? 'audit.sixMonthsOn' : 'audit.sixMonthsOff') : undefined
    const legal = typeof details?.legalPage === 'string' ? `${t(`legal.pages.${details.legalPage}`)}, ${t(`newsletter.languages.${details.language}`)}` : undefined
    return [subject !== actor && subject, instance && <ServerName name={instance} />, roles, status, method, sign, vod, limit, age, refreshed, legal, details?.email, details?.name, details?.host].filter(Boolean) as ReactNode[]
  }

  return (
    <>
      <Heading level={2} text={t('audit.title')} />
      <p>{t('audit.hint')}</p>
      {alert}
      {data?.entries.map((entry) => (
        <Card key={entry.id}>
          <p>
            {t(`audit.actions.${entry.action}`)}
            {describe(entry).length > 0 && <>: <Joined parts={describe(entry)} /></>}
          </p>
          <small>
            {entry.actor && <PersonAvatar person={entry.actorId} name={entry.actor} />} {formatDate(entry.at, i18n.language)} · {entry.actor ?? '?'}
          </small>
        </Card>
      ))}
      {data && (page > 1 || data.hasMore) && (
        <Actions>
          <Button kind="secondary" disabled={page === 1} onClick={() => setPage(page - 1)}>
            {t('history.newer')}
          </Button>
          <Button kind="secondary" disabled={!data.hasMore} onClick={() => setPage(page + 1)}>
            {t('history.older')}
          </Button>
        </Actions>
      )}
    </>
  )
}
