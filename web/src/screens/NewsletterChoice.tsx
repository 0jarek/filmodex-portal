import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { Card } from '../components/Card'
import { Checkbox } from '../components/Field'
import { Section } from '../components/Section'
import { formatDate } from '../format'
import { useAction, useLoad } from '../useAction'

interface Consent {
  canMail: boolean
  verified: boolean
  enabled: boolean
  agreedAt: string | null
}

const path = '/api/account/newsletter'

/** Zgoda na newsletter, osobna od powiadomień. Bez działającej poczty pokazuje się tylko temu, kto już się zgodził. */
export function NewsletterChoice() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload } = useLoad<Consent>(path)
  if (!data || !(data.canMail || data.enabled)) return null
  return (
    <Section id="newsletter">
      <Card>
        <h2>{t('newsletter.choice.title')}</h2>
        <p>{t('newsletter.choice.hint')}</p>
        <Checkbox
          label={t('newsletter.choice.enable')}
          checked={data.enabled}
          disabled={busy}
          onChange={() =>
            void run(async () => {
              await api('PUT', path, { enabled: !data.enabled })
              await reload()
            })
          }
        />
        {alert}
        <p role="status">{data.enabled ? t('newsletter.choice.on', { date: formatDate(data.agreedAt!, i18n.language) }) : t('newsletter.choice.off')}</p>
        {data.enabled && !data.verified && <p>{t('mailChoice.unverified')}</p>}
      </Card>
    </Section>
  )
}
