import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api, type User } from '../api'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import type { SecurityState } from '../components/ConfirmIdentity'
import { Field } from '../components/Field'
import { Findable } from '../components/Findable'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { NewPassword, readPassword } from '../components/NewPassword'
import { Section } from '../components/Section'
import { SkinPicker } from '../components/SkinPicker'
import { formatDate } from '../format'
import { useAction, useLoad } from '../useAction'
import type { TogetherData } from '../together'
import type { SkinChoice } from '../useSkin'
import { AccountLinks } from './AccountLinks'
import { AvatarChoice } from './AvatarChoice'
import { MailChoice } from './MailChoice'
import { NewsletterChoice } from './NewsletterChoice'
import { OwnAccountChanges } from './OwnAccountChanges'
import { Security } from './Security'
import type { SetupState } from './SignIn'
import { TrackDefaults } from '../components/TrackDefaults'
import { SubscriptionChoice } from './SubscriptionChoice'
import { SuggestionChoice } from './SuggestionChoice'
import { TitleChoice } from './TitleChoice'

interface OwnAccount {
  email: string
  displayName: string
  verified: boolean
  canVerify: boolean
  canMail: boolean
  isTestAccount: boolean
}

interface Session {
  sessionId: string
  createdAt: string
  lastSeenAt: string
  userAgent: string | null
  current: boolean
}

/** Tyle ostatnich urządzeń widać od razu. Pierwsze jest zawsze to, z którego ktoś korzysta. */
const fewSessions = 5

export function Account({ user, setup, skin, onChanged }: { user: User; setup: SetupState; skin?: SkinChoice; onChanged: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const account = useLoad<OwnAccount>('/api/account')
  const sessions = useLoad<Session[]>('/api/account/sessions')
  const security = useLoad<SecurityState>('/api/account/security')
  const [notice, setNotice] = useState<string>()
  const [allSessions, setAllSessions] = useState(false)
  const date = (value: string) => formatDate(value, i18n.language)

  const reload = async () => {
    await security.reload()
    await sessions.reload()
  }

  const end = (path: string) =>
    run(async () => {
      await api('DELETE', path)
      await sessions.reload()
    })

  return (
    <>
      <Heading level={2} text={t('account.title')} />
      {alert || account.alert || sessions.alert || security.alert}
      {notice && <p role="status">{t(notice)}</p>}
      {account.data && (
        <Card>
          <p>
            {account.data.email} {!account.data.isTestAccount && <Badge>{t(account.data.verified ? 'account.verified' : 'account.unverified')}</Badge>}
          </p>
          {account.data.canVerify && (
            <Button
              kind="secondary"
              disabled={busy}
              onClick={() =>
                void run(async () => {
                  await api('POST', '/api/account/verification', { language: i18n.language })
                  setNotice('account.verificationSent')
                })
              }
            >
              {t('account.verify')}
            </Button>
          )}
          <Form
            title={t('displayName')}
            submit={t('account.save')}
            action={async (data) => {
              await api('PUT', '/api/account', { displayName: data.get('displayName') })
              setNotice('account.saved')
              await onChanged()
            }}
          >
            <Field label={t('displayName')} hint={t('displayNameHint')} name="displayName" defaultValue={account.data.displayName} minLength={2} maxLength={50} required />
          </Form>
        </Card>
      )}
      <AvatarChoice user={user} publicUrl={setup.publicUrl} onChanged={onChanged} />
      {skin && (
        <Section id="skin">
          <Card>
            <SkinPicker
              title={t('skin.title')}
              value={skin.own}
              standard={skin.default}
              onSave={async (own) => {
                await api('PUT', '/api/account/skin', { skin: own })
                setNotice('skin.saved')
                await onChanged()
              }}
            />
          </Card>
        </Section>
      )}
      <TitleChoice />
      <AccountFindable />
      <AccountLinks />
      <SubscriptionChoice />
      <SuggestionChoice />
      <TrackDefaults />
      <MailChoice />
      <NewsletterChoice />
      {account.data && !account.data.isTestAccount && security.data && (
        <Section id="password">
          <Card>
            <Form
              title={t('account.password')}
              submit={t('account.changePassword')}
              action={async (data) => {
                await api('POST', '/api/account/password', { current: data.get('current'), password: readPassword(data), language: i18n.language })
                setNotice('account.passwordChanged')
                await reload()
              }}
            >
              <p>{t('account.passwordHint')}</p>
              {security.data.hasPassword && <Field label={t('account.current')} name="current" type="password" autoComplete="current-password" required />}
              <NewPassword />
            </Form>
          </Card>
        </Section>
      )}
      {account.data && !account.data.isTestAccount && security.data && <Section id="security"><Security setup={setup} security={security.data} onChanged={reload} /></Section>}
      {account.data && !account.data.isTestAccount && security.data && (
        <OwnAccountChanges confirmed={security.data.confirmed} canMail={account.data.canMail} onDeleted={onChanged} />
      )}
      <Section id="sessions">
        <Heading level={2} text={t('account.sessions')}>
          {sessions.data && sessions.data.length > 1 && (
            <Button kind="secondary" disabled={busy} onClick={() => void end('/api/account/sessions')}>
              {t('account.endOthers')}
            </Button>
          )}
        </Heading>
        {sessions.data?.slice(0, allSessions ? undefined : fewSessions).map((session) => (
          <Card key={session.sessionId}>
            <p>{session.userAgent || t('account.unknownDevice')}</p>
            <small>{t('account.sessionDates', { created: date(session.createdAt), seen: date(session.lastSeenAt) })}</small>
            {session.current ? (
              <Badge tone="accent">{t('account.thisSession')}</Badge>
            ) : (
              <Button kind="secondary" disabled={busy} onClick={() => void end(`/api/account/sessions/${session.sessionId}`)}>
                {t('account.end')}
              </Button>
            )}
          </Card>
        ))}
        {sessions.data && sessions.data.length > fewSessions && !allSessions && (
          <div>
            <Button kind="secondary" onClick={() => setAllSessions(true)}>
              {t('account.allSessions', { count: sessions.data.length })}
            </Button>
          </div>
        )}
      </Section>
    </>
  )
}

function AccountFindable() {
  const { t } = useTranslation()
  const { data, reload, alert } = useLoad<TogetherData>('/api/together')
  if (!data) return alert || null
  return (
    <Section id="findable">
      <Findable name={data.people.name} findable={data.people.findable} onSaved={reload}>
        <Link to="/together">{t('together.openTogether')}</Link>
      </Findable>
    </Section>
  )
}
