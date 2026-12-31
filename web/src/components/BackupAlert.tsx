import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { Message } from './Message'

const path = '/settings/backups'

/** Ostrzeżenie dla głównego administratora na każdym ekranie, gdy nie działa magazyn obrazków albo włączone kopie. */
export function BackupAlert({ screen }: { screen: string }) {
  const { t } = useTranslation()
  const [alert, setAlert] = useState<{ alert: string | null; pictures: string | null }>()
  useEffect(() => {
    let current = true
    api<{ alert: string | null; pictures: string | null }>('GET', '/api/admin/backups/alert').then(
      (data) => current && setAlert(data),
      () => undefined,
    )
    return () => {
      current = false
    }
  }, [screen])
  if (!alert || (!alert.alert && !alert.pictures) || screen === path) return null
  return (
    <Message kind="warning">
      {t(alert.pictures ? 'backups.pictures.alert' : alert.alert === 'pictures_missing' ? 'backups.alertPictures' : 'backups.alert')} <Link to={path}>{t('backups.open')}</Link>
    </Message>
  )
}
