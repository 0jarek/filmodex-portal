import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import type { TrackedData } from '../calendar'
import { useLoad } from '../useAction'
import { Card } from './Card'
import { Form } from './Form'
import { readChoice, TrackFields } from './TrackEditor'
import { Section } from './Section'

/** Co włącza jedno kliknięcie „Śledź”. Już śledzonych tytułów nie zmienia. */
export function TrackDefaults() {
  const { t, i18n } = useTranslation()
  const { data, alert } = useLoad<TrackedData>(`/api/tracking?lang=${i18n.language}`)
  const [saved, setSaved] = useState(false)
  if (!data) return alert || null
  return (
    <Section id="tracking">
      <Card>
        <Form
          title={t('tracking.defaults')}
          submit={t('tracking.saveDefaults')}
          action={async (form) => {
            setSaved(false)
            await api('PUT', '/api/tracking/defaults', readChoice(form))
            setSaved(true)
          }}
        >
          <p>{t('tracking.defaultsHint')}</p>
          <TrackFields kinds={['cinema', 'digital', 'tv', 'air']} choice={data.defaults} whole />
          {saved && <p role="status">{t('tracking.defaultsSaved')}</p>}
        </Form>
        <Link to="/tracked">{t('tracking.title')}</Link>
      </Card>
    </Section>
  )
}
