import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { formatDate } from '../format'
import { nameOf } from '../together'
import { useAction } from '../useAction'
import { Actions } from './Actions'
import { Button } from './Button'
import { Field } from './Field'
import { Form } from './Form'

/** Mój jednorazowy kod i link. Działa też wtedy, gdy nie można mnie znaleźć. */
export function MyCode({ waiting, onChanged }: { waiting: number; onChanged: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [made, setMade] = useState<{ code: string; expiresAt: string }>()
  return (
    <>
      <h4>{t('together.myCode')}</h4>
      <p>{t('together.myCodeHint')}</p>
      {made && (
        <div role="status">
          <p>
            {t('together.code')} <code>{made.code}</code>
          </p>
          <p>
            {t('together.link')} <code>{`${location.origin}/friend#${made.code}`}</code>
          </p>
          <p>{t('together.codeUntil', { date: formatDate(made.expiresAt, i18n.language) })}</p>
        </div>
      )}
      <Actions>
        <Button
          kind="secondary"
          disabled={busy}
          onClick={() =>
            void run(async () => {
              setMade(await api('POST', '/api/friends/code'))
              await onChanged()
            })
          }
        >
          {t('together.makeCode')}
        </Button>
        {waiting > 0 && (
          <Button
            kind="link"
            disabled={busy}
            onClick={() =>
              void run(async () => {
                await api('DELETE', '/api/friends/code')
                setMade(undefined)
                await onChanged()
              })
            }
          >
            {t('together.cancelCodes', { count: waiting })}
          </Button>
        )}
      </Actions>
      {alert}
    </>
  )
}

/** Najpierw kod, potem nazwa osoby do potwierdzenia. Kod z linku sprawdza się sam. */
export function UseCode({ code: given, onJoined }: { code?: string; onJoined: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const [found, setFound] = useState<{ code: string; name: string }>()
  const check = async (code: string) => setFound({ code, ...(await api<{ name: string }>('POST', '/api/friends/code/check', { code })) })
  useEffect(() => {
    if (given) void run(() => check(given))
  }, [given])
  if (found)
    return (
      <>
        <p role="status">
          <b>{t('together.codeOf', { name: nameOf(t, found.name) })}</b> {t('together.friendMeans')}
        </p>
        <Actions>
          <Button
            autoFocus
            disabled={busy}
            onClick={() =>
              void run(async () => {
                await api('POST', '/api/friends/code/use', { code: found.code })
                await onJoined()
                setFound(undefined)
              })
            }
          >
            {t('together.becomeFriends')}
          </Button>
          <Button kind="link" onClick={() => setFound(undefined)}>
            {t('together.cancel')}
          </Button>
        </Actions>
        {alert}
      </>
    )
  return (
    <>
      {alert}
      <Form submit={t('together.checkCode')} action={(data) => check(String(data.get('code')))}>
        <Field label={t('together.theirCode')} name="code" defaultValue={given} autoComplete="off" autoCapitalize="characters" spellCheck={false} maxLength={20} required />
      </Form>
    </>
  )
}
