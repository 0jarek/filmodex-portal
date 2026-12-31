import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { letters, toLocal, type Check, type LetterList, type Written } from '../newsletters'
import { useAction, useLoad } from '../useAction'
import { Actions } from './Actions'
import { Button } from './Button'
import { Field } from './Field'
import { Form } from './Form'
import { NoMail } from './NewsletterParts'
import { Tabs } from './Tabs'

interface Props {
  id: string
  check: Check
  /** Język próbnego maila: ten, w którym administrator właśnie pisze. */
  language: Written
  /** Zapisuje szkic. Bez udanego zapisu nic nie wychodzi, bo wyszłaby stara treść. */
  save: () => Promise<boolean>
  onStarted: () => Promise<void>
}

/** Próbny mail do siebie i wysyłka z potwierdzeniem. */
export function NewsletterSend({ id, check, language, save, onStarted }: Props) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<LetterList>(letters)
  const [confirming, setConfirming] = useState(false)
  const [when, setWhen] = useState<'now' | 'later'>('now')
  const [tested, setTested] = useState(false)
  if (!data) return loadAlert || null
  const ready = data.canMail && check.missing.length === 0
  return (
    <>
      <h3>{t('newsletter.send.title')}</h3>
      {!data.canMail && <NoMail />}
      {check.missing.length > 0 && <p>{t('newsletter.send.missing', { what: check.missing.map((item) => t(`newsletter.missing.${item}`)).join(', ') })}</p>}
      {!check.withList && <p>{t('newsletter.send.noList')}</p>}
      {alert}
      <Actions>
        <Button
          type="button"
          kind="secondary"
          disabled={busy || !ready}
          onClick={() =>
            void run(async () => {
              setTested(false)
              if (!(await save())) return
              await api('POST', `${letters}/${id}/test?lang=${language}`)
              setTested(true)
            })
          }
        >
          {t('newsletter.send.test')}
        </Button>
        {!confirming && (
          <Button
            type="button"
            disabled={busy || !ready}
            onClick={() =>
              void run(async () => {
                if (!(await save())) return
                await reload()
                setConfirming(true)
              })
            }
          >
            {t('newsletter.send.start')}
          </Button>
        )}
      </Actions>
      {tested && <p role="status">{t('newsletter.send.tested')}</p>}
      {confirming && (
        <Form
          submit={t(when === 'now' ? 'newsletter.send.now' : 'newsletter.send.plan')}
          before={
            <Button type="button" kind="secondary" onClick={() => setConfirming(false)}>
              {t('links.cancel')}
            </Button>
          }
          action={async (form) => {
            if (!(await save())) return
            await api('POST', `${letters}/${id}/send`, { at: when === 'later' ? new Date(String(form.get('at'))).toISOString() : null })
            await onStarted()
          }}
        >
          <h4>{t('newsletter.send.confirm')}</h4>
          <p role="status">
            <b>{t('newsletter.send.people', { count: data.readers })}</b>
          </p>
          <Tabs label={t('newsletter.send.when')} value={when} options={(['now', 'later'] as const).map((value) => ({ value, label: t(`newsletter.send.whens.${value}`) }))} onChange={setWhen} />
          {when === 'later' && (
            <Field label={t('newsletter.send.at')} hint={t('newsletter.send.atHint', { zone: Intl.DateTimeFormat(i18n.language).resolvedOptions().timeZone })} name="at" type="datetime-local" min={toLocal(new Date().toISOString())} required />
          )}
          <p>{t('newsletter.send.hint')}</p>
        </Form>
      )}
    </>
  )
}
