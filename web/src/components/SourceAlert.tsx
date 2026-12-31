import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { serviceName } from '../ratings'
import { Message } from './Message'

/** Ostrzeżenie dla głównego administratora na każdym ekranie, żeby zatrzymane pobieranie nie przeszło niezauważone. */
export function SourceAlert({ service, screen }: { service: string; screen: string }) {
  const { t } = useTranslation()
  const name = serviceName(service)
  const [alert, setAlert] = useState<string | null>(null)
  useEffect(() => {
    let current = true
    api<{ alert: string | null }>('GET', `/api/admin/${service}/alert`).then(
      (data) => current && setAlert(data.alert),
      () => undefined,
    )
    return () => {
      current = false
    }
  }, [screen])
  // Na tym ekranie wszystko jest opisane dokładniej.
  if (!alert || screen === '/settings/integrations') return null
  return (
    <Message kind="warning">
      {t(`tmdb.alerts.${alert}`, { service: name })} <Link to="/settings/integrations">{t('tmdb.open', { service: name })}</Link>
    </Message>
  )
}
