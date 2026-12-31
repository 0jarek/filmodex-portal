import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { passkeyTo } from '../passkey'
import { useAction, useLoad } from '../useAction'
import { Button } from './Button'
import { Card } from './Card'
import { Field } from './Field'
import { Form } from './Form'

export interface SecurityState {
  hasPassword: boolean
  totp: boolean
  recoveryCodesLeft: number
  googleEmail: string | null
  passkeys: { passkeyId: string; name: string; createdAt: string; lastUsedAt: string | null }[]
  confirmed: boolean
}

/** Ponowne potwierdzenie tożsamości przed zmianą zabezpieczeń. Ważne 10 minut. */
export function ConfirmIdentity({ onConfirmed }: { onConfirmed: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, alert: loadAlert } = useLoad<SecurityState>('/api/account/security')
  if (!data) return loadAlert || null
  return (
    <Card>
      {data.hasPassword ? (
        <Form
          title={t('confirm.title')}
          submit={t('confirm.submit')}
          action={async (form) => {
            await api('POST', '/api/account/confirm', { password: form.get('confirmPassword'), code: form.get('code') })
            await onConfirmed()
          }}
        >
          <p>{t('confirm.hint')}</p>
          <Field label={t('password')} name="confirmPassword" type="password" autoComplete="current-password" required />
          {(data.totp || data.passkeys.length > 0) && <Field label={t('secondStep.code')} hint={t('secondStep.hint')} name="code" autoComplete="one-time-code" required />}
        </Form>
      ) : (
        <>
          <h2>{t('confirm.title')}</h2>
          <p>{t(data.passkeys.length > 0 ? 'confirm.hint' : 'confirm.signInAgain')}</p>
        </>
      )}
      {alert}
      {data.passkeys.length > 0 && (
        <Button
          kind="secondary"
          disabled={busy}
          onClick={() =>
            void run(async () => {
              await passkeyTo('/api/account/confirm/passkey')
              await onConfirmed()
            })
          }
        >
          {t('passkey.use')}
        </Button>
      )}
    </Card>
  )
}
