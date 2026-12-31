import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Checkbox, Field } from '../components/Field'
import { Heading } from '../components/Heading'
import { Section } from '../components/Section'
import { Select } from '../components/Select'
import { ServiceLogo } from '../components/ServiceLogo'
import { VodSource } from '../components/VodSource'
import { countryName } from '../format'
import type { SubscriptionState } from '../subscriptions'
import { useAction, useLoad } from '../useAction'
import styles from './SubscriptionChoice.module.css'

const path = '/api/account/subscriptions'
/** Tyle najczęstszych serwisów widać od razu. */
const fewServices = 12

/** Które platformy ta osoba opłaca i kto to widzi. Każda zmiana zapisuje się od razu. */
export function SubscriptionChoice() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<SubscriptionState>(path)
  const [typed, setTyped] = useState('')
  const [all, setAll] = useState(false)
  const [notice, setNotice] = useState<string>()
  if (!data) return loadAlert || null

  const save = (action: () => Promise<unknown>, done: string) => {
    setNotice(undefined)
    void run(async () => {
      await action()
      await reload()
      setNotice(done)
    })
  }
  const mark = (service: string, subscribed: boolean) => save(() => api('PUT', path, { service, subscribed }), 'subscriptions.saved')
  const wanted = typed.trim().toLocaleLowerCase(i18n.language)
  const found = data.services.filter(({ names }) => names.some((name) => name.toLocaleLowerCase(i18n.language).includes(wanted)))
  // Zaznaczony serwis widać zawsze, choćby był rzadki.
  const shown = wanted || all ? found : found.filter(({ service }, index) => index < fewServices || data.own.includes(service))

  return (
    <Section id="subscriptions">
      <Card>
        <Heading level={2} text={t('subscriptions.title')} />
        <p>{t('subscriptions.hint', { country: countryName(data.country, i18n.language) })}</p>
        {alert}
        <p role="status" className={styles.status}>
          {notice && t(notice)}
        </p>
        {!data.enabled && <p>{t('subscriptions.off')}</p>}
        {data.enabled && data.services.length === 0 && <p>{t('subscriptions.empty')}</p>}
        {data.services.length > fewServices && <Field label={t('subscriptions.find')} type="search" value={typed} onChange={(event) => setTyped(event.target.value)} />}
        {data.services.length > 0 && (
          <fieldset className={styles.services}>
            <legend>{t('subscriptions.choose')}</legend>
            <div className={styles.grid}>
            {shown.map(({ service, name, logoUrl, names }) => (
              <div key={service}>
                <Checkbox
                  // Obok jest nazwa, więc logo jest tylko ozdobą.
                  picture={logoUrl && <span aria-hidden="true"><ServiceLogo name={name} logoUrl={logoUrl} /></span>}
                  label={name}
                  checked={data.own.includes(service)}
                  aria-disabled={busy}
                  onChange={() => busy || mark(service, !data.own.includes(service))}
                />
                {names.length > 1 && <small>{t('subscriptions.also', { names: names.filter((other) => other !== name).join(', ') })}</small>}
              </div>
            ))}
            {data.gone.map(({ service, name }) => (
              <div key={service}>
                <Checkbox label={name} checked aria-disabled={busy} onChange={() => busy || mark(service, false)} />
                <small>{t('subscriptions.gone')}</small>
              </div>
            ))}
            </div>
            {wanted && shown.length === 0 && <p role="status">{t('subscriptions.notFound')}</p>}
          </fieldset>
        )}
        {shown.length < found.length && (
          <div>
            <Button kind="secondary" onClick={() => setAll(true)}>
              {t('subscriptions.all', { count: found.length })}
            </Button>
          </div>
        )}
        <Checkbox label={t('subscriptions.free')} checked={data.free} aria-disabled={busy} onChange={() => busy || save(() => api('PUT', `${path}/settings`, { free: !data.free }), 'subscriptions.saved')} />
        <Section id="subscriptions-visibility">
          <Select
            label={t('subscriptions.visibility')}
            value={data.visibility}
            disabled={busy}
            options={['me', 'friends', 'everyone'].map((value) => ({ value, label: t(`mine.visible.${value}`) }))}
            onChange={(event) => {
              const visibility = event.target.value
              save(() => api('PUT', `${path}/settings`, { visibility }), 'subscriptions.visibilitySaved')
            }}
          />
          <p>{t('subscriptions.visibilityHint')}</p>
        </Section>
        <Link to="/movies?subscribed=true">{t('subscriptions.open')}</Link>
        <VodSource />
      </Card>
    </Section>
  )
}
