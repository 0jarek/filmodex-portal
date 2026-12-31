import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { Card } from '../components/Card'
import { Checkbox } from '../components/Field'
import { Heading } from '../components/Heading'
import { SkinPicker } from '../components/SkinPicker'
import { useAction, useLoad } from '../useAction'
import type { SkinChoice } from '../useSkin'

interface ImportSettings {
  fields: string[]
  autoAdd: boolean
  available: string[]
}

const path = '/api/admin/import-settings'

export function Settings({ skin, onChanged }: { skin?: SkinChoice; onChanged: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const [skinSaved, setSkinSaved] = useState(false)
  const { data: settings, reload, alert: loadAlert } = useLoad<ImportSettings>(path)

  const toggle = ({ fields }: ImportSettings, field: string) =>
    save({ fields: fields.includes(field) ? fields.filter((item) => item !== field) : [...fields, field] })

  const save = (change: Partial<ImportSettings>) =>
    run(async () => {
      try {
        await api('PUT', path, change)
      } finally {
        await reload()
      }
    })

  return (
    <>
      <Heading level={2} text={t('settings.title')}>
        <Link to="/settings/integrations">{t('integrations.title')}</Link>
        <Link to="/mail">{t('mail.title')}</Link>
        <Link to="/settings/google">{t('google.settings')}</Link>
        <Link to="/settings/backups">{t('backups.title')}</Link>
        <Link to="/settings/legal">{t('legal.adminTitle')}</Link>
      </Heading>
      <p>{t('settings.hint')}</p>
      {alert || loadAlert}
      {settings && (
        <Card>
          {settings.available.map((field) => (
            <Checkbox
              key={field}
              label={t(`settings.fields.${field}`)}
              checked={settings.fields.includes(field)}
              disabled={busy}
              onChange={() => void toggle(settings, field)}
            />
          ))}
        </Card>
      )}
      <p>{t('settings.offHint')}</p>
      <p>{t('settings.rights')}</p>
      {settings && (
        <Card>
          <h3>{t('settings.newMovies')}</h3>
          <Checkbox label={t('settings.autoAdd')} checked={settings.autoAdd} disabled={busy} onChange={() => void save({ autoAdd: !settings.autoAdd })} />
          <p>{t('settings.autoAddHint')}</p>
        </Card>
      )}
      {skin && (
        <Card>
          <SkinPicker
            title={t('skin.defaultTitle')}
            value={skin.default}
            onSave={async (value) => {
              await api('PUT', '/api/admin/skin', { skin: value })
              setSkinSaved(true)
              await onChanged()
            }}
          />
          <p>{t('skin.defaultHint')}</p>
          {skinSaved && <p role="status">{t('skin.saved')}</p>}
        </Card>
      )}
    </>
  )
}
