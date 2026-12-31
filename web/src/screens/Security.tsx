import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { AddressHint, isPublicAddress } from '../components/AddressHint'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { ConfirmIdentity, type SecurityState } from '../components/ConfirmIdentity'
import { Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { formatDate } from '../format'
import { openGoogle } from '../google'
import { addPasskey } from '../passkey'
import { useAction } from '../useAction'
import styles from './Security.module.css'
import type { SetupState } from './SignIn'

interface Props {
  setup: SetupState
  security: SecurityState
  onChanged: () => Promise<void>
}

/** Drugi krok logowania, passkeys i połączenie z Google. Zmiany są dostępne po potwierdzeniu tożsamości. */
export function Security({ setup, security, onChanged }: Props) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [totp, setTotp] = useState<{ secret: string; qrPath: string; qrSize: number }>()
  const [codes, setCodes] = useState<string[] | null>(null)
  const here = isPublicAddress(setup.publicUrl)
  const locked = !security.confirmed

  // Odświeża też po błędzie, bo potwierdzenie mogło właśnie wygasnąć.
  const change = (action: () => Promise<unknown>) =>
    run(async () => {
      try {
        await action()
      } finally {
        await onChanged()
      }
    })

  return (
    <>
      <Heading level={2} text={t('security.title')} />
      <p>{t('security.hint')}</p>
      {alert}
      {codes && (
        <div role="status">
          <Card>
            <h3>{t('security.newCodes')}</h3>
            <p>{t('security.newCodesHint')}</p>
            <ul className={styles.codes}>
              {codes.map((code) => (
                <li key={code}>{code}</li>
              ))}
            </ul>
            <Button onClick={() => setCodes(null)}>{t('security.codesSaved')}</Button>
          </Card>
        </div>
      )}
      {locked && <ConfirmIdentity onConfirmed={onChanged} />}

      <Card>
        <Heading level={3} text={t('security.totp')}>
          {security.totp && <Badge tone="good">{t('security.on')}</Badge>}
        </Heading>
        <p>{t('security.totpHint')}</p>
        {!locked && security.totp && (
          <Button kind="danger" disabled={busy} onClick={() => void change(() => api('DELETE', '/api/account/totp'))}>
            {t('security.totpRemove')}
          </Button>
        )}
        {!locked && !security.totp && !totp && (
          <Button kind="secondary" disabled={busy} onClick={() => void change(async () => setTotp(await api('POST', '/api/account/totp', {})))}>
            {t('security.totpAdd')}
          </Button>
        )}
        {!locked && !security.totp && totp && (
          <Form
            title={t('security.totpScan')}
            submit={t('security.totpConfirm')}
            action={async (data) => {
              setCodes((await api<{ recoveryCodes: string[] | null }>('POST', '/api/account/totp/confirm', { code: data.get('code') })).recoveryCodes)
              setTotp(undefined)
              await onChanged()
            }}
          >
            <svg className={styles.qr} viewBox={`0 0 ${totp.qrSize} ${totp.qrSize}`} role="img" aria-label={t('security.qr')}>
              <path d={totp.qrPath} />
            </svg>
            <p>{t('security.totpManual')}</p>
            <output className={styles.code}>{totp.secret}</output>
            <Field label={t('security.totpCode')} name="code" inputMode="numeric" autoComplete="one-time-code" required />
          </Form>
        )}
      </Card>

      <Card>
        <Heading level={3} text={t('passkey.title')} />
        <p>{t('passkey.hint')}</p>
        {security.passkeys.map((passkey) => (
          <Actions key={passkey.passkeyId}>
            <span>{passkey.name}</span>
            <small>
              {t(passkey.lastUsedAt ? 'passkey.used' : 'passkey.added', { date: formatDate(passkey.lastUsedAt ?? passkey.createdAt, i18n.language) })}
            </small>
            {!locked && (
              <Button
                kind="danger"
                disabled={busy}
                aria-label={t('passkey.removeNamed', { name: passkey.name })}
                onClick={() => void change(() => api('DELETE', `/api/account/passkeys/${passkey.passkeyId}`))}
              >
                {t('passkey.remove')}
              </Button>
            )}
          </Actions>
        ))}
        {!setup.passkeys && <p>{t('passkey.unavailable')}</p>}
        {setup.passkeys && <AddressHint publicUrl={setup.publicUrl} />}
        {!locked && setup.passkeys && here && (
          <Form
            title={t('passkey.add')}
            submit={t('passkey.add')}
            action={async (data) => {
              const added = await addPasskey(data.get('passkeyName'))
              setCodes(added.recoveryCodes)
              await onChanged()
            }}
          >
            <Field label={t('passkey.name')} hint={t('passkey.nameHint')} name="passkeyName" maxLength={50} required />
          </Form>
        )}
      </Card>

      {(security.totp || security.passkeys.length > 0) && (
        <Card>
          <h3>{t('security.codes')}</h3>
          <p>{t('security.codesLeft', { left: security.recoveryCodesLeft })}</p>
          {!locked && (
            <Button
              kind="secondary"
              disabled={busy}
              onClick={() => void change(async () => setCodes((await api<{ recoveryCodes: string[] }>('POST', '/api/account/recovery-codes', {})).recoveryCodes))}
            >
              {t('security.replaceCodes')}
            </Button>
          )}
        </Card>
      )}

      {(setup.google || security.googleEmail) && (
        <Card>
          <h3>{t('google.title')}</h3>
          <p>{security.googleEmail ? t('google.linked', { email: security.googleEmail }) : t('google.notLinked')}</p>
          {!locked && security.googleEmail && (
            <Button kind="danger" disabled={busy} onClick={() => void change(() => api('DELETE', '/api/account/google'))}>
              {t('google.unlink')}
            </Button>
          )}
          {!security.googleEmail && <AddressHint publicUrl={setup.publicUrl} />}
          {!locked && !security.googleEmail && here && (
            <Button kind="secondary" disabled={busy} onClick={() => void change(() => openGoogle('link'))}>
              {t('google.link')}
            </Button>
          )}
        </Card>
      )}
    </>
  )
}
