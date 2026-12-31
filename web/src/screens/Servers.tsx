import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api, type Instance, type InstanceStatus, type User } from '../api'
import { Actions } from '../components/Actions'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { Libraries } from '../components/Libraries'
import { ScanFields, scanOptions } from '../components/ScanFields'
import { ServerIcon } from '../components/ServerIcon'
import { formatDate } from '../format'
import { useAction, useLoad } from '../useAction'
import { ServerIconChoice } from './ServerIconChoice'
import styles from './Servers.module.css'

interface Code {
  code: string
  expiresAt: string
  instanceName?: string
}

const actions: Record<InstanceStatus, { status: InstanceStatus; label: string; confirm?: boolean; danger?: boolean }[]> = {
  pending: [
    { status: 'active', label: 'approve' },
    { status: 'revoked', label: 'reject', confirm: true, danger: true },
  ],
  active: [
    { status: 'blocked', label: 'block', danger: true },
    { status: 'revoked', label: 'revoke', confirm: true, danger: true },
  ],
  blocked: [
    { status: 'active', label: 'unblock' },
    { status: 'revoked', label: 'revoke', confirm: true, danger: true },
  ],
  revoked: [],
}

const tones = { pending: 'neutral', active: 'good', blocked: 'danger', revoked: 'danger' } as const

/** Administrator instancji widzi tylko swoje serwery i nie zmienia ich stanu. */
export function Servers({ user }: { user: User }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data: instances, reload, alert: loadAlert } = useLoad<Instance[]>('/api/admin/instances')
  const [code, setCode] = useState<Code>()
  const [approved, setApproved] = useState<string>()
  const [drawing, setDrawing] = useState<string>()

  const date = (value: string) => formatDate(value, i18n.language)

  const createCode = (instance?: Instance) =>
    run(async () => {
      const created = await api<Code>('POST', '/api/admin/registration-codes', { instanceId: instance?.instanceId ?? null })
      setCode({ ...created, instanceName: instance?.name })
    })

  const change = (instance: Instance, status: InstanceStatus, confirm?: boolean) => {
    if (confirm && !window.confirm(t('servers.confirmRevoke', { name: instance.name }))) return
    void run(async () => {
      // Odświeżamy listę także po błędzie, bo stan mógł się w międzyczasie zmienić.
      try {
        await api('POST', `/api/admin/instances/${instance.instanceId}/status`, { status })
      } finally {
        await reload()
      }
    })
  }

  return (
    <>
      <Heading level={2} text={t('servers.title')}>
        <Button kind="secondary" disabled={busy} onClick={() => void run(reload)}>
          {t('servers.refresh')}
        </Button>
        {user.isMainAdmin && (
          <Button disabled={busy} onClick={() => void createCode()}>
            {t('servers.add')}
          </Button>
        )}
      </Heading>
      {alert || loadAlert}
      {code && (
        <div role="status">
          <Card>
            <h3>{code.instanceName ? t('servers.reconnectCode', { name: code.instanceName }) : t('servers.newCode')}</h3>
            <output className={styles.code}>{code.code}</output>
            <p>{t('servers.codeHint', { date: date(code.expiresAt) })}</p>
            <Button kind="secondary" onClick={() => setCode(undefined)}>
              {t('servers.hideCode')}
            </Button>
          </Card>
        </div>
      )}
      {instances?.length === 0 && <p>{t('servers.empty')}</p>}
      {instances?.map((instance) => (
        <Card key={instance.instanceId}>
          <Heading level={3} icon={<ServerIcon server={instance.instanceId} />} text={instance.name}>
            <Badge tone={tones[instance.status]}>{t(`status.${instance.status}`)}</Badge>
          </Heading>
          <div>
            <p>
              Jellyfin {instance.jellyfinVersion ?? '?'}, plugin {instance.pluginVersion ?? '?'}
            </p>
            <p>{instance.lastSeenAt ? t('servers.lastSeen', { date: date(instance.lastSeenAt) }) : t('servers.neverSeen')}</p>
            <p>
              {instance.lastSyncAt
                ? t(instance.comparedAt === instance.lastSyncAt ? 'servers.compared' : 'servers.lastSync', { date: date(instance.lastSyncAt) })
                : t('servers.neverSynced')}
            </p>
            <Trouble instance={instance} date={date} />
            {instance.pendingCount > 0 && (
              <p>
                <Link to={user.canModerate ? '/moderation' : `/servers/${instance.instanceId}/pending`}>{t('servers.pending', { count: instance.pendingCount })}</Link>
              </p>
            )}
          </div>
          {instance.status !== 'pending' && <Libraries key={`${instance.lastSyncAt}`} instanceId={instance.instanceId} canModerate={user.canModerate} />}
          {approved === instance.instanceId && instance.status === 'pending' && (
            <Form
              submit={t('servers.approveNow')}
              action={async (form) => {
                await api('POST', `/api/admin/instances/${instance.instanceId}/status`, { status: 'active', scan: scanOptions(form) })
                setApproved(undefined)
                await reload()
              }}
            >
              <p>{t('scan.approveHint')}</p>
              <ScanFields />
            </Form>
          )}
          <div>
            <Button kind="secondary" aria-expanded={drawing === instance.instanceId} aria-label={t('serverIcon.title', { name: instance.name })} onClick={() => setDrawing(drawing === instance.instanceId ? undefined : instance.instanceId)}>
              {t('serverIcon.change')}
            </Button>
          </div>
          {drawing === instance.instanceId && <ServerIconChoice instanceId={instance.instanceId} name={instance.name} />}
          <Link to={`/servers/${instance.instanceId}/users`}>{t('servers.users')}</Link>
          {user.isMainAdmin && (
            <Actions>
              {actions[instance.status].map((action) => (
                <Button
                  key={action.status}
                  kind={action.danger ? 'danger' : 'primary'}
                  disabled={busy}
                  onClick={() => (action.label === 'approve' ? setApproved(instance.instanceId) : change(instance, action.status, action.confirm))}
                >
                  {t(`servers.${action.label}`)}
                </Button>
              ))}
              <Button kind="secondary" disabled={busy} onClick={() => void createCode(instance)}>
                {t('servers.reconnect')}
              </Button>
            </Actions>
          )}
        </Card>
      ))}
    </>
  )
}

/** Milczący serwer to co innego niż serwer, który odpowiada, ale stracił dysk. */
function Trouble({ instance, date }: { instance: Instance; date: (value: string) => string }) {
  const { t } = useTranslation()
  if (instance.isSilent) return <p><Badge tone="danger">{t('servers.silent')}</Badge> {t('servers.silentHint')}</p>
  if (instance.status !== 'active' || !instance.partialAt) return null
  return <p><Badge tone="current">{t('servers.partial')}</Badge> {t('servers.partialHint', { date: date(instance.partialAt) })}</p>
}
