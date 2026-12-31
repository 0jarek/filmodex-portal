import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { Message } from './Message'

const path = '/settings/legal'

/** Przypomnienie dla głównego administratora na każdym ekranie, dopóki nie wpisze, kto prowadzi portal. */
export function LegalAlert({ screen }: { screen: string }) {
  const { t } = useTranslation()
  const [incomplete, setIncomplete] = useState(false)
  useEffect(() => {
    let current = true
    api<{ incomplete: boolean }>('GET', '/api/admin/legal/alert').then(
      (data) => current && setIncomplete(data.incomplete),
      () => undefined,
    )
    return () => {
      current = false
    }
  }, [screen])
  if (!incomplete || screen === path) return null
  return (
    <Message kind="warning">
      {t('legal.incomplete')} <Link to={path}>{t('legal.fillIn')}</Link>
    </Message>
  )
}
