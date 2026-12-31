import { useTranslation } from 'react-i18next'
import { Link, useParams } from 'react-router'
import { api, type Instance } from '../api'
import { PersonAvatar } from '../components/Avatar'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Checkbox, Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { ServerIcon } from '../components/ServerIcon'
import { useAction, useLoad } from '../useAction'

interface AssignableUser {
  userId: string
  displayName: string
  email: string | null
  assigned: boolean
}

/** Główny administrator zaznacza osoby na liście. Administrator instancji dodaje je po adresie. */
export function Assignments({ isMainAdmin }: { isMainAdmin: boolean }) {
  const { t } = useTranslation()
  const { instanceId } = useParams()
  const path = `/api/admin/instances/${instanceId}/users`
  const { busy, run, alert } = useAction()
  const { data: users, reload, alert: loadAlert } = useLoad<AssignableUser[]>(path)
  const { data: instances } = useLoad<Instance[]>('/api/admin/instances')
  const name = instances?.find((instance) => instance.instanceId === instanceId)?.name ?? ''

  const toggle = (user: AssignableUser) =>
    run(async () => {
      try {
        await api(user.assigned ? 'DELETE' : 'PUT', `${path}/${user.userId}`)
      } finally {
        await reload()
      }
    })

  return (
    <>
      <Link to="/servers">{t('assignments.back')}</Link>
      <Heading level={2} icon={<ServerIcon server={instanceId} />} text={t('assignments.title', { name })} />
      <p>{t(isMainAdmin ? 'assignments.hint' : 'assignments.ownHint')}</p>
      {alert || loadAlert}
      {!isMainAdmin && (
        <Card>
          <Form
            title={t('assignments.add')}
            submit={t('assignments.addButton')}
            action={async (data) => {
              await api('POST', path, { email: data.get('email') })
              await reload()
            }}
          >
            <Field label={t('email')} name="email" type="email" autoComplete="off" required />
          </Form>
        </Card>
      )}
      {users && users.length > 0 && (
        <Card>
          {users.map((user) =>
            isMainAdmin ? (
              <Checkbox key={user.userId} picture={<PersonAvatar person={user.userId} name={user.displayName} />} label={`${user.displayName} (${user.email})`} checked={user.assigned} disabled={busy} onChange={() => void toggle(user)} />
            ) : (
              <Heading key={user.userId} level={3} person={user.userId} text={user.displayName}>
                <Button kind="secondary" disabled={busy} onClick={() => void toggle(user)}>
                  {t('assignments.remove')}
                </Button>
              </Heading>
            ),
          )}
        </Card>
      )}
    </>
  )
}
