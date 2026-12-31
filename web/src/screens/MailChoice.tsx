import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { Card } from '../components/Card'
import { Checkbox } from '../components/Field'
import { Form } from '../components/Form'
import { Select } from '../components/Select'
import { Section } from '../components/Section'
import { useLoad } from '../useAction'

interface Choice {
  canMail: boolean
  verified: boolean
  available: string[]
  topics: string[]
  daily: boolean
  /** Maile wyłączone linkiem z wiadomości. */
  stopped: boolean
}

/** O czym portal ma pisać i jak często. Bez działającej poczty nie ma czego wybierać. */
export function MailChoice() {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<Choice>('/api/account/mail')
  const [saved, setSaved] = useState(false)
  if (!data) return alert || null
  return (
    <Section id="notices">
      <Card>
        {data.canMail ? (
          <Form
            title={t('mailChoice.title')}
            submit={t('mailChoice.save')}
            action={async (form) => {
              setSaved(false)
              const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone
              await api('PUT', '/api/account/mail', { topics: form.getAll('topic'), daily: form.get('daily') === 'true', timeZone, language: i18n.language })
              await reload()
              setSaved(true)
            }}
          >
            <p>{t('mailChoice.hint')}</p>
            {data.stopped && <p>{t('mailChoice.stopped')}</p>}
            {!data.verified && <p>{t('mailChoice.unverified')}</p>}
            <div role="group" aria-label={t('mailChoice.topicsLabel')}>
              {data.available.map((topic) => (
                <Checkbox key={topic} name="topic" value={topic} label={t(`mailChoice.topics.${topic}`)} defaultChecked={!data.stopped && data.topics.includes(topic)} />
              ))}
            </div>
            <Select label={t('mailChoice.when')} name="daily" defaultValue={String(data.daily)} options={['false', 'true'].map((value) => ({ value, label: t(value === 'true' ? 'mailChoice.daily' : 'mailChoice.now') }))} />
            <small>{t('mailChoice.always')}</small>
            {saved && <p role="status">{t('mailChoice.saved')}</p>}
          </Form>
        ) : (
          <>
            <h2>{t('notices.title')}</h2>
            <p>{t('mailChoice.noMail')}</p>
          </>
        )}
      </Card>
    </Section>
  )
}
