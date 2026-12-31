import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { Message } from '../components/Message'
import { useAction, useLoad } from '../useAction'
import styles from './Security.module.css'

const path = '/api/admin/google'

export function GoogleSettings({ onChanged }: { onChanged: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<{ clientId: string | null; redirectUri: string; allowed: boolean }>(path)
  const [saved, setSaved] = useState(false)

  const finish = async (done: boolean) => {
    setSaved(done)
    await reload()
    await onChanged()
  }

  return (
    <>
      <Heading level={2} text={t('google.settings')} />
      <p>{t('google.settingsHint')}</p>
      {alert || loadAlert}
      {data && !data.allowed && <Message kind="warning">{t('google.blocked')}</Message>}
      {saved && <p role="status">{t('google.saved')}</p>}
      {data && (
        <Card key={data.clientId ?? ''}>
          <p>{t('google.redirectUri')}</p>
          <output className={styles.code}>{data.redirectUri}</output>
          <Form
            title={t('google.client')}
            submit={t('google.save')}
            action={async (form) => {
              await api('PUT', path, { clientId: form.get('clientId'), clientSecret: form.get('clientSecret') })
              await finish(true)
            }}
          >
            <Field label={t('google.clientId')} name="clientId" autoComplete="off" defaultValue={data.clientId ?? ''} maxLength={255} required />
            <Field label={t('google.clientSecret')} hint={data.clientId ? t('google.secretSet') : undefined} name="clientSecret" type="password" autoComplete="new-password" required={!data.clientId} />
          </Form>
          {data.clientId && (
            <Button
              kind="danger"
              disabled={busy}
              onClick={() =>
                void run(async () => {
                  await api('DELETE', path)
                  await finish(false)
                })
              }
            >
              {t('google.remove')}
            </Button>
          )}
        </Card>
      )}
    </>
  )
}
