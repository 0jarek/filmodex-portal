import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useParams, useSearchParams } from 'react-router'
import type { Group } from '../api'
import { Actions } from '../components/Actions'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Heading } from '../components/Heading'
import { ServerIcon } from '../components/ServerIcon'
import { SourceDetails } from '../components/Sources'
import { useLoad } from '../useAction'

/** Pozycje jednego serwera do odczytu. Administrator instancji poprawia je u siebie, w Jellyfinie. */
export function Pending() {
  const { t } = useTranslation()
  const { instanceId } = useParams()
  const library = useSearchParams()[0].get('library')
  const [page, setPage] = useState(1)
  const { data, alert } = useLoad<{ hasMore: boolean; groups: Group[] }>(`/api/admin/instances/${instanceId}/pending?page=${page}${library ? `&library=${library}` : ''}`)
  return (
    <>
      <Link to="/servers">{t('assignments.back')}</Link>
      <Heading level={2} icon={<ServerIcon server={instanceId} />} text={t('pending.title')} />
      <p>{t('pending.hint')}</p>
      {library && (
        <p>
          {t('moderation.narrowed')} <Link to={`/servers/${instanceId}/pending`}>{t('moderation.showAll')}</Link>
        </p>
      )}
      {alert}
      {data?.groups.length === 0 && <p>{t('moderation.empty')}</p>}
      {data?.groups.map((group) => (
        <Card key={group.key}>
          <Heading level={3} text={group.title}>
            <Badge tone={group.reason === 'conflict' ? 'danger' : 'neutral'}>{t(`moderation.reasons.${group.reason}`)}</Badge>
          </Heading>
          <SourceDetails group={group} />
        </Card>
      ))}
      {data && (page > 1 || data.hasMore) && (
        <Actions>
          <Button kind="secondary" disabled={page === 1} onClick={() => setPage(page - 1)}>
            {t('catalog.previous')}
          </Button>
          <Button kind="secondary" disabled={!data.hasMore} onClick={() => setPage(page + 1)}>
            {t('catalog.next')}
          </Button>
        </Actions>
      )}
    </>
  )
}
