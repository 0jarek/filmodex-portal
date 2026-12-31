import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { AddressHint, isPublicAddress } from '../components/AddressHint'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Entry } from '../components/Entry'
import { Field } from '../components/Field'
import { Form } from '../components/Form'
import { NewPassword, readPassword } from '../components/NewPassword'
import { openGoogle } from '../google'
import { passkeyTo } from '../passkey'
import { useAction } from '../useAction'

export interface SetupState {
  required: boolean
  publicRegistration: boolean
  passwordReset: boolean
  google: boolean
  passkeys: boolean
  publicUrl: string
}

type Props = { onSignedIn: () => Promise<void> }

export function SignIn({ setup, secondStep, onSignedIn }: Props & { setup: SetupState; secondStep?: boolean }) {
  const { t } = useTranslation()
  const [creating, setCreating] = useState(setup.required)

  const { busy, run, alert } = useAction()
  const here = isPublicAddress(setup.publicUrl)

  const passkey = setup.passkeys && here && (
    <Button
      kind="secondary"
      disabled={busy}
      onClick={() =>
        void run(async () => {
          await passkeyTo('/api/passkeys/login')
          await onSignedIn()
        })
      }
    >
      {t('passkey.use')}
    </Button>
  )

  if (secondStep) {
    return (
      <Entry>
        <Card>
          <SecondStepForm onSignedIn={onSignedIn} />
        </Card>
        {alert}
        {passkey}
        <Button
          kind="link"
          disabled={busy}
          onClick={() =>
            void run(async () => {
              await api('DELETE', '/api/session/second-step')
              await onSignedIn()
            })
          }
        >
          {t('backToLogin')}
        </Button>
      </Entry>
    )
  }

  return (
    <Entry>
      <Card>{creating ? <SetupForm onSignedIn={onSignedIn} /> : <LoginForm onSignedIn={onSignedIn} />}</Card>
      {setup.required && (
        <Button kind="link" onClick={() => setCreating(!creating)}>
          {t(creating ? 'setup.haveAccount' : 'setup.createFirst')}
        </Button>
      )}
      {alert}
      {!creating && passkey}
      {!creating && setup.google && here && (
        <Button kind="secondary" disabled={busy} onClick={() => void run(() => openGoogle('login'))}>
          {t('google.continue')}
        </Button>
      )}
      {!creating && (setup.passkeys || setup.google) && <AddressHint publicUrl={setup.publicUrl} />}
      {!creating && setup.publicRegistration && <Link to="/register">{t('register.title')}</Link>}
      {!creating && (setup.passwordReset ? <Link to="/forgot">{t('forgot.title')}</Link> : <p>{t('login.noMail')}</p>)}
    </Entry>
  )
}

function LoginForm({ onSignedIn }: Props) {
  const { t } = useTranslation()
  return (
    <Form
      title={t('login.title')}
      submit={t('login.submit')}
      action={async (data) => {
        await api('POST', '/api/session', { email: data.get('email'), password: data.get('password') })
        await onSignedIn()
      }}
    >
      <Field label={t('email')} name="email" type="text" inputMode="email" autoComplete="username" autoCapitalize="none" required />
      <Field label={t('password')} name="password" type="password" autoComplete="current-password" required />
    </Form>
  )
}

/** Kod z aplikacji albo kod odzyskiwania. */
function SecondStepForm({ onSignedIn }: Props) {
  const { t } = useTranslation()
  return (
    <Form
      title={t('secondStep.title')}
      submit={t('login.submit')}
      action={async (data) => {
        await api('POST', '/api/session/second-step', { code: data.get('code') })
        await onSignedIn()
      }}
    >
      <Field label={t('secondStep.code')} hint={t('secondStep.hint')} name="code" autoComplete="one-time-code" autoCapitalize="none" required />
    </Form>
  )
}

function SetupForm({ onSignedIn }: Props) {
  const { t } = useTranslation()
  return (
    <Form
      title={t('setup.title')}
      submit={t('setup.submit')}
      action={async (data) => {
        await api('POST', '/api/setup', { code: data.get('code'), email: data.get('email'), password: readPassword(data) })
        await onSignedIn()
      }}
    >
      <p>{t('setup.hint')}</p>
      <Field label={t('setup.code')} name="code" autoComplete="off" required />
      <Field label={t('email')} name="email" type="email" autoComplete="username" required />
      <NewPassword />
    </Form>
  )
}
