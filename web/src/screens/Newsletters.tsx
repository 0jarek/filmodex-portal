import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useNavigate } from 'react-router'
import { api } from '../api'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Empty } from '../components/Empty'
import { Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { LetterFacts, LetterStateBadge, NoMail } from '../components/NewsletterParts'
import { letters, type LetterList } from '../newsletters'
import { useAction, useLoad } from '../useAction'
import styles from './Newsletter.module.css'

/** Szkice i wysłane newslettery. */
export function Newsletters() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<LetterList>(letters)
  const [saved, setSaved] = useState(false)
  return (
    <>
      <Heading level={2} text={t('newsletter.title')}>
        <Button
          type="button"
          disabled={busy}
          onClick={() =>
            void run(async () => {
              const { newsletterId } = await api<{ newsletterId: string }>('POST', letters, {})
              await navigate(`/newsletters/${newsletterId}`)
            })
          }
        >
          {t('newsletter.create')}
        </Button>
      </Heading>
      <p>{t('newsletter.hint')}</p>
      {alert || loadAlert}
      {data && !data.canMail && <NoMail />}
      {data && <p>{t('newsletter.readers', { count: data.readers })}</p>}
      {data?.newsletters.length === 0 && <Empty picture="empty" text={t('newsletter.none')} />}
      {data && data.newsletters.length > 0 && (
        <ul className={styles.letters}>
          {data.newsletters.map((row) => (
            <li key={row.newsletterId}>
              <Card>
                <div className={styles.name}>
                  <h3>
                    <Link to={`/newsletters/${row.newsletterId}`}>{row.subject || t('newsletter.untitled')}</Link>
                  </h3>
                  <LetterStateBadge state={row.state} />
                </div>
                <LetterFacts row={row} />
              </Card>
            </li>
          ))}
        </ul>
      )}
      {data && (
        <Card>
          <Form
            title={t('newsletter.pace')}
            submit={t('newsletter.paceSave')}
            action={async (form) => {
              setSaved(false)
              await api('PUT', `${letters}/settings`, { perMinute: Number(form.get('perMinute')) })
              await reload()
              setSaved(true)
            }}
          >
            <Field label={t('newsletter.perMinute')} hint={t('newsletter.paceHint')} name="perMinute" type="number" min={1} max={600} defaultValue={data.perMinute} required />
            {saved && <p role="status">{t('newsletter.paceSaved')}</p>}
          </Form>
        </Card>
      )}
    </>
  )
}
