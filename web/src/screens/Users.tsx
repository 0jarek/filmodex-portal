import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api, ApiError, type Instance } from '../api'
import { Actions } from '../components/Actions'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { ConfirmIdentity } from '../components/ConfirmIdentity'
import { Checkbox, Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { LinkBox, type CreatedLink } from '../components/LinkBox'
import { formatDate } from '../format'
import { useAction, useLoad } from '../useAction'

interface Person {
  userId: string
  email: string
  displayName: string
  verified: boolean
  isMainAdmin: boolean
  isModerator: boolean
  blocked: boolean
  mfa: boolean
  isTestAccount: boolean
  lastSeenAt: string | null
  instances: string[]
}

interface Invitation {
  invitationId: string
  email: string
  sent: boolean
  expiresAt: string
}

export function Users() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const people = useLoad<Person[]>('/api/admin/users')
  const invitations = useLoad<Invitation[]>('/api/admin/invitations')
  const instances = useLoad<Instance[]>('/api/admin/instances')
  const mail = useLoad<{ settings: object | null }>('/api/admin/mail')
  const [created, setCreated] = useState<CreatedLink>()
  const [open, setOpen] = useState<string>()
  const [confirming, setConfirming] = useState<Person>()
  const [avatarOf, setAvatarOf] = useState<string>()
  const canSend = Boolean(mail.data?.settings)

  const change = (action: () => Promise<unknown>) =>
    run(async () => {
      try {
        await action()
      } finally {
        await people.reload()
        await invitations.reload()
      }
    })

  const resetLink = (person: Person, send: boolean) =>
    change(async () => {
      const link = await api<CreatedLink>('POST', `/api/admin/users/${person.userId}/reset-link`, { send, language: i18n.language })
      setCreated({ ...link, email: person.email })
    })

  const disableMfa = async (person: Person) => {
    try {
      await api('POST', `/api/admin/users/${person.userId}/disable-mfa`, {})
      setConfirming(undefined)
    } catch (error) {
      // Potwierdzenie własnej tożsamości, a potem ta sama czynność.
      if (!(error instanceof ApiError && error.code === 'confirm_required')) throw error
      setConfirming(person)
    }
  }

  return (
    <>
      <Heading level={2} text={t('users.title')}>
        <Link to="/audit">{t('audit.title')}</Link>
      </Heading>
      {alert || people.alert || invitations.alert}
      {created && <LinkBox created={created} onClose={() => setCreated(undefined)} />}
      <Card>
        <Form
          title={t('users.invite')}
          submit={t('users.createInvitation')}
          action={async (data) => {
            const [email, send] = [String(data.get('email')), data.get('send') === 'on']
            const link = await api<CreatedLink>('POST', '/api/admin/invitations', { email, send, language: i18n.language })
            setCreated({ ...link, email })
            await invitations.reload()
          }}
        >
          <Field label={t('email')} name="email" type="email" autoComplete="off" required />
          {canSend ? <Checkbox label={t('users.send')} name="send" defaultChecked /> : <p>{t('users.noMail')}</p>}
        </Form>
      </Card>
      {invitations.data?.map((invitation) => (
        <Card key={invitation.invitationId}>
          <p>{invitation.email}</p>
          <small>{t('users.invitationExpires', { date: formatDate(invitation.expiresAt, i18n.language) })}</small>
          <Button kind="secondary" disabled={busy} onClick={() => void change(() => api('DELETE', `/api/admin/invitations/${invitation.invitationId}`))}>
            {t('users.revokeInvitation')}
          </Button>
        </Card>
      ))}
      <h2>{t('users.accounts')}</h2>
      {people.data?.map((person) => (
        <Card key={person.userId}>
          <Heading level={3} person={person.userId} text={person.displayName}>
            {person.blocked && <Badge tone="danger">{t('users.blocked')}</Badge>}
            {person.mfa && <Badge>{t('users.mfa')}</Badge>}
            {person.isTestAccount && <Badge>{t('users.test')}</Badge>}
            {person.isMainAdmin && <Badge tone="accent">{t('users.mainAdmin')}</Badge>}
            {person.isModerator && <Badge tone="accent">{t('users.moderator')}</Badge>}
            {person.instances.length > 0 && <Badge tone="accent">{t('users.instanceAdmin')}</Badge>}
          </Heading>
          <p>
            {person.email} {!person.verified && !person.isTestAccount && `(${t('account.unverified')})`}
          </p>
          <small>{person.lastSeenAt ? t('users.lastSeen', { date: formatDate(person.lastSeenAt, i18n.language) }) : t('users.noSession')}</small>
          {!person.isTestAccount && (
            <Actions>
              <Button kind="secondary" aria-expanded={open === person.userId} onClick={() => setOpen(open === person.userId ? undefined : person.userId)}>
                {t('users.roles')}
              </Button>
              {!person.blocked && (
                <Button kind="secondary" disabled={busy} onClick={() => void resetLink(person, canSend)}>
                  {t(canSend ? 'users.sendReset' : 'users.resetLink')}
                </Button>
              )}
              {!person.blocked && canSend && (
                <Button kind="secondary" disabled={busy} onClick={() => void resetLink(person, false)}>
                  {t('users.resetLink')}
                </Button>
              )}
              {person.lastSeenAt && (
                <Button kind="secondary" disabled={busy} onClick={() => void change(() => api('POST', `/api/admin/users/${person.userId}/sign-out`, {}))}>
                  {t('users.signOut')}
                </Button>
              )}
              {person.mfa && (
                <Button kind="danger" disabled={busy} onClick={() => void change(() => disableMfa(person))}>
                  {t('users.disableMfa')}
                </Button>
              )}
              <Button
                kind="danger"
                disabled={busy}
                aria-label={t('users.removeAvatarOf', { name: person.displayName })}
                onClick={() => window.confirm(t('users.removeAvatarConfirm', { name: person.displayName })) && void change(async () => {
                  await api('DELETE', `/api/admin/users/${person.userId}/avatar`)
                  setAvatarOf(person.userId)
                })}
              >
                {t('users.removeAvatar')}
              </Button>
              <Button
                kind={person.blocked ? 'secondary' : 'danger'}
                disabled={busy}
                onClick={() => void change(() => api('POST', `/api/admin/users/${person.userId}/${person.blocked ? 'unblock' : 'block'}`, {}))}
              >
                {t(person.blocked ? 'users.unblock' : 'users.block')}
              </Button>
            </Actions>
          )}
          {avatarOf === person.userId && <p role="status">{t('users.avatarRemoved')}</p>}
          {confirming?.userId === person.userId && <ConfirmIdentity onConfirmed={() => change(() => disableMfa(person))} />}
          {open === person.userId && (
            <Form
              title={t('users.roles')}
              submit={t('users.saveRoles')}
              action={async (data) => {
                await api('PUT', `/api/admin/users/${person.userId}/roles`, {
                  isMainAdmin: data.get('mainAdmin') === 'on',
                  isModerator: data.get('moderator') === 'on',
                  instances: data.getAll('instance'),
                })
                setOpen(undefined)
                await people.reload()
              }}
            >
              <Checkbox label={t('users.mainAdminHint')} name="mainAdmin" defaultChecked={person.isMainAdmin} />
              <Checkbox label={t('users.moderatorHint')} name="moderator" defaultChecked={person.isModerator} />
              {instances.data?.map((instance) => (
                <Checkbox
                  key={instance.instanceId}
                  label={t('users.instanceHint', { name: instance.name })}
                  name="instance"
                  value={instance.instanceId}
                  defaultChecked={person.instances.includes(instance.instanceId)}
                />
              ))}
            </Form>
          )}
        </Card>
      ))}
    </>
  )
}
