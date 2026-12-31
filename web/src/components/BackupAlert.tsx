import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { Message } from './Message'

const path = '/settings/backups'

/** Ostrzeżenie dla głównego administratora na każdym ekranie, gdy włączone kopie się nie robią. */
export function BackupAlert({ screen }: { screen: string }) {
  const { t } = useTranslation()
  const [alert, setAlert] = useState<string | null>(null)
  useEffect(() => {
    let current = true
    api<{ alert: string | null }>('GET', '/api/admin/backups/alert').then(
      (data) => current && setAlert(data.alert),
      () => undefined,
    )
    return () => {
      current = false
    }
  }, [screen])
  if (!alert || screen === path) return null
  return (
    <Message kind="warning">
      {t('backups.alert')} <Link to={path}>{t('backups.open')}</Link>
    </Message>
  )
}
