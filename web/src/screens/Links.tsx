import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useLocation, useNavigate } from 'react-router'
import { api, ApiError } from '../api'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Entry } from '../components/Entry'
import { Checkbox, Field } from '../components/Field'
import { Form } from '../components/Form'
import { LegalLinks } from '../components/LegalLinks'
import { Message } from '../components/Message'
import { NewPassword, readPassword } from '../components/NewPassword'
import { openGoogle } from '../google'
import { useAction } from '../useAction'

/** Token z części adresu po #. Od razu znika z paska adresu i historii przeglądarki. */
export function useToken() {
  const { hash, pathname } = useLocation()
  const navigate = useNavigate()
  const [token] = useState(hash.slice(1))
  useEffect(() => {
    if (hash) void navigate(pathname, { replace: true })
  }, [hash])
  return token
}

/** Prośba o link: reset hasła albo publiczna rejestracja. Odpowiedź jest zawsze taka sama. */
export function RequestLink({ kind }: { kind: 'forgot' | 'register' }) {
  const { t, i18n } = useTranslation()
  const [sent, setSent] = useState(false)
  return (
    <Entry>
      <Card>
        {sent ? (
          <p role="status">{t(`${kind}.sent`)}</p>
        ) : (
          <Form
            title={t(`${kind}.title`)}
            submit={t(`${kind}.submit`)}
            action={async (data) => {
              const path = kind === 'forgot' ? '/api/password-reset/request' : '/api/registration'
              await api('POST', path, { email: data.get('email'), language: i18n.language })
              setSent(true)
            }}
          >
            <p>{t(`${kind}.hint`)}</p>
            <Field label={t('email')} name="email" type="email" autoComplete="username" required />
            {kind === 'register' && <LegalLinks newTab />}
          </Form>
        )}
      </Card>
      <Link to="/">{t('backToLogin')}</Link>
    </Entry>
  )
}

export function Join({ google, onSignedIn }: { google: boolean; onSignedIn: () => Promise<void> }) {
  const { t } = useTranslation()
  const token = useToken()
  const navigate = useNavigate()
  const { run, alert } = useAction()
  const [invited, setInvited] = useState<{ email: string; termsVersion: number }>()
  const [viaGoogle, setViaGoogle] = useState(false)

  const check = async () => setInvited(await api('POST', '/api/join/check', { token }))
  useEffect(() => void run(check), [])
  const email = invited?.email

  return (
    <Entry>
      {alert}
      {invited && (
        <Card>
          <Form
            title={t('join.title')}
            submit={t(viaGoogle ? 'google.continue' : 'join.submit')}
            action={async (data) => {
              if (viaGoogle) return openGoogle('join', { token, displayName: data.get('displayName') })
              try {
                await api('POST', '/api/join', { token, displayName: data.get('displayName'), password: readPassword(data), terms: invited.termsVersion })
              } catch (error) {
                // Nowa wersja odznacza pole, bo zgoda dotyczyła poprzedniej.
                if (error instanceof ApiError && error.code === 'terms_changed') await check()
                throw error
              }
              await navigate('/')
              await onSignedIn()
            }}
          >
            <Field label={t('email')} value={email} autoComplete="username" readOnly />
            <Field label={t('displayName')} hint={t('displayNameHint')} name="displayName" autoComplete="nickname" minLength={2} maxLength={50} required />
            {!viaGoogle && <NewPassword />}
            {/* Przez Google konto powstaje na stronie Google, więc portal pyta o regulamin zaraz po powrocie. */}
            {!viaGoogle && <Checkbox key={invited.termsVersion} label={t('legal.accept')} name="terms" required />}
            <LegalLinks newTab />
          </Form>
          {google && (
            <Button kind="link" onClick={() => setViaGoogle(!viaGoogle)}>
              {t(viaGoogle ? 'google.withPassword' : 'google.withoutPassword')}
            </Button>
          )}
        </Card>
      )}
      {!email && <Link to="/">{t('backToLogin')}</Link>}
    </Entry>
  )
}

export function ResetPassword({ onSignedOut }: { onSignedOut: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const token = useToken()
  const [done, setDone] = useState(false)
  return (
    <Entry>
      <Card>
        {done ? (
          <p role="status">{t('reset.done')}</p>
        ) : (
          <Form
            title={t('reset.title')}
            submit={t('reset.submit')}
            action={async (data) => {
              await api('POST', '/api/password-reset', { token, password: readPassword(data), language: i18n.language })
              setDone(true)
              await onSignedOut()
            }}
          >
            <NewPassword />
          </Form>
        )}
      </Card>
      <Link to="/">{t('backToLogin')}</Link>
    </Entry>
  )
}

/** Powód, dla którego logowanie przez Google się nie udało. Przy powodzeniu API prowadzi od razu dalej. */
export function GoogleResult() {
  const { t } = useTranslation()
  const code = useToken()
  return (
    <Entry>
      <Message kind="error">{t([`errors.${code}`, 'errors.google_failed'])}</Message>
      <Link to="/">{t('verify.home')}</Link>
    </Entry>
  )
}

/** Potwierdza dopiero po kliknięciu, bo programy pocztowe same otwierają linki i zużyłyby token. */
export function VerifyEmail() {
  const { t, i18n } = useTranslation()
  const token = useToken()
  const { busy, run, alert } = useAction()
  const [done, setDone] = useState(false)
  const confirm = () =>
    run(async () => {
      await api('POST', '/api/email-verification', { token, language: i18n.language })
      setDone(true)
    })
  return (
    <Entry>
      <Card>
        <h2>{t('verify.title')}</h2>
        {alert}
        {done ? (
          <p role="status">{t('verify.done')}</p>
        ) : (
          <Button disabled={busy} onClick={() => void confirm()}>
            {t('verify.submit')}
          </Button>
        )}
      </Card>
      <Link to="/">{t('verify.home')}</Link>
    </Entry>
  )
}

/** Wyłącza powiadomienia albo newsletter zaraz po otwarciu linku. Gdy zrobił to program pocztowy albo ktoś przez pomyłkę, jest przycisk powrotu. */
export function Unsubscribe({ from }: { from: 'notices' | 'newsletter' }) {
  const { t } = useTranslation()
  const token = useToken()
  const texts = from === 'newsletter' ? 'newsletter.unsubscribe' : 'unsubscribe'
  const { busy, run, alert } = useAction()
  const [state, setState] = useState<'off' | 'on' | 'invalid'>()
  const send = (undo: boolean) =>
    run(async () => {
      try {
        await api('POST', `/api/unsubscribe/${from === 'newsletter' ? 'newsletter/' : ''}${encodeURIComponent(token)}${undo ? '/undo' : ''}`)
        setState(undo ? 'on' : 'off')
      } catch (error) {
        if (!(error instanceof ApiError && error.status === 404)) throw error
        setState('invalid')
      }
    })
  useEffect(() => void send(false), [])
  return (
    <Entry>
      <Card>
        <h2>{t(`${texts}.title`)}</h2>
        {alert}
        {state && <p role="status">{t(state === 'invalid' ? 'unsubscribe.invalid' : `${texts}.${state}`)}</p>}
        {state && state !== 'invalid' && (
          <Button kind="secondary" disabled={busy} onClick={() => void send(state === 'off')}>
            {t(state === 'off' ? 'unsubscribe.undo' : 'unsubscribe.again')}
          </Button>
        )}
      </Card>
      <Link to={`/account#${from}`}>{t(`${texts}.settings`)}</Link>
    </Entry>
  )
}
