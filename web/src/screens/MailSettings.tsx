import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Checkbox, Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { Select } from '../components/Select'
import { formatDate } from '../format'
import { useAction, useLoad } from '../useAction'

interface Mail {
  settings: { host: string; port: number; security: string; username: string | null; senderAddress: string; senderName: string; hasPassword: boolean } | null
  log: { mailId: string; kind: string; recipient: string; status: 'queued' | 'sent' | 'failed' | 'skipped'; attempts: number; error: string | null; createdAt: string; nextAttemptAt: string | null }[]
}

const tones = { queued: 'neutral', sent: 'good', failed: 'danger', skipped: 'neutral' } as const

/** Poczta wychodząca i publiczna rejestracja, która bez niej nie działa. */
export function MailSettings({ name }: { name: string }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const mail = useLoad<Mail>('/api/admin/mail')
  const registration = useLoad<{ enabled: boolean }>('/api/admin/registration')
  const [saved, setSaved] = useState(false)
  const settings = mail.data?.settings

  const reload = async () => {
    await mail.reload()
    await registration.reload()
  }

  return (
    <>
      <Heading level={2} text={t('mail.title')} />
      <p>{t('mail.hint')}</p>
      {alert || mail.alert || registration.alert}
      {saved && <p role="status">{t('mail.saved')}</p>}
      {mail.data && (
        <Card key={settings ? 'set' : 'empty'}>
          <Form
            title={t('mail.server')}
            submit={t('mail.save')}
            action={async (data) => {
              setSaved(false)
              await api('PUT', '/api/admin/mail', {
                host: data.get('host'),
                port: Number(data.get('port')),
                security: data.get('security'),
                username: data.get('username'),
                password: data.get('smtpPassword'),
                senderAddress: data.get('senderAddress'),
                senderName: data.get('senderName'),
              })
              setSaved(true)
              await reload()
            }}
          >
            <Field label={t('mail.host')} name="host" defaultValue={settings?.host} placeholder="smtp.example.org" required />
            <Field label={t('mail.port')} name="port" type="number" min={1} max={65535} defaultValue={settings?.port ?? 587} required />
            <Select
              label={t('mail.security')}
              name="security"
              defaultValue={settings?.security ?? 'starttls'}
              options={['starttls', 'tls', 'none'].map((value) => ({ value, label: t(`mail.securities.${value}`) }))}
            />
            <Field label={t('mail.username')} name="username" autoComplete="off" defaultValue={settings?.username ?? ''} />
            <Field label={t('mail.password')} hint={t(settings?.hasPassword ? 'mail.passwordSet' : 'mail.passwordHint')} name="smtpPassword" type="password" autoComplete="new-password" />
            <Field label={t('mail.senderAddress')} name="senderAddress" type="email" defaultValue={settings?.senderAddress} required />
            <Field label={t('mail.senderName')} name="senderName" defaultValue={settings?.senderName ?? name} maxLength={100} />
          </Form>
          {settings && (
            <Button
              kind="danger"
              disabled={busy}
              onClick={() =>
                void run(async () => {
                  setSaved(false)
                  await api('DELETE', '/api/admin/mail')
                  await reload()
                })
              }
            >
              {t('mail.remove')}
            </Button>
          )}
        </Card>
      )}
      {settings && (
        <Card>
          <Form
            title={t('mail.test')}
            submit={t('mail.sendTest')}
            action={async (data) => {
              await api('POST', '/api/admin/mail/test', { email: data.get('testEmail'), language: i18n.language })
              await mail.reload()
            }}
          >
            <Field label={t('email')} name="testEmail" type="email" required />
          </Form>
        </Card>
      )}
      {registration.data && (
        <Card>
          <h3>{t('mail.registration')}</h3>
          <Checkbox
            label={t('mail.publicRegistration')}
            checked={registration.data.enabled}
            disabled={busy || (!settings && !registration.data.enabled)}
            onChange={() =>
              void run(async () => {
                try {
                  await api('PUT', '/api/admin/registration', { enabled: !registration.data!.enabled })
                } finally {
                  await registration.reload()
                }
              })
            }
          />
          <p>{t('mail.registrationHint')}</p>
        </Card>
      )}
      {mail.data && mail.data.log.length > 0 && (
        <Card>
          <Heading level={3} text={t('mail.log')}>
            <Button kind="secondary" disabled={busy} onClick={() => void run(mail.reload)}>
              {t('servers.refresh')}
            </Button>
          </Heading>
          {mail.data.log.map((entry) => (
            <div key={entry.mailId}>
              <Actions>
                <Badge tone={tones[entry.status]}>{t(`mail.statuses.${entry.status}`)}</Badge>
                {t(`mail.kinds.${entry.kind}`)}
              </Actions>
              <p>{entry.recipient}</p>
              <small>
                {formatDate(entry.createdAt, i18n.language)}
                {entry.error && ` · ${t([`mail.errors.${entry.error.split(' ')[0]}`, 'mail.errors.connection'])} (${entry.error})`}
                {entry.error && entry.nextAttemptAt && ` · ${t('mail.next', { date: formatDate(entry.nextAttemptAt, i18n.language) })}`}
              </small>
            </div>
          ))}
        </Card>
      )}
    </>
  )
}
