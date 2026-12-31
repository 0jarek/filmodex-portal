import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { letters, writtenLanguages, type Written } from '../newsletters'
import { useLoad } from '../useAction'
import styles from './NewsletterPreview.module.css'
import { Select } from './Select'
import { Tabs } from './Tabs'

interface Summary {
  language: Written
  subject: string
  text: string
  shown: number
  total: number
  skipped: boolean
}

/** Gotowy mail w odizolowanej ramce. Z wybranej osoby bierze tylko język i serwery. */
export function NewsletterPreview({ id, version }: { id: string; version: number }) {
  const { t, i18n } = useTranslation()
  const people = useLoad<{ userId: string; displayName: string }[]>('/api/admin/users')
  const [person, setPerson] = useState('')
  const [language, setLanguage] = useState<Written>(i18n.language === 'en' ? 'en' : 'pl')
  const [screen, setScreen] = useState<'desktop' | 'phone'>('desktop')
  const query = new URLSearchParams({ ...(person ? { person } : { lang: language }), v: String(version) })
  const { data, alert } = useLoad<Summary>(`${letters}/${id}/summary?${query}`, true)
  return (
    <div className={styles.preview}>
      <h3>{t('newsletter.preview.title')}</h3>
      <div className={styles.choices}>
        <Select
          label={t('newsletter.preview.person')}
          value={person}
          options={[{ value: '', label: t('newsletter.preview.everyone') }, ...(people.data ?? []).map((item) => ({ value: item.userId, label: item.displayName }))]}
          onChange={(event) => setPerson(event.target.value)}
        />
        {!person && <Tabs label={t('newsletter.preview.language')} value={language} options={writtenLanguages.map((value) => ({ value, label: t(`newsletter.languages.${value}`) }))} onChange={setLanguage} />}
        <Tabs label={t('newsletter.preview.screen')} value={screen} options={(['desktop', 'phone'] as const).map((value) => ({ value, label: t(`newsletter.preview.${value}`) }))} onChange={setScreen} />
      </div>
      {alert}
      {data && (
        <div role="status">
          <p>{t('newsletter.preview.subject', { subject: data.subject || t('newsletter.untitled') })}</p>
          <p>{data.skipped ? t('newsletter.preview.skipped') : data.total === 0 ? t('newsletter.preview.noNews') : t('newsletter.preview.count', { shown: data.shown, count: data.total })}</p>
        </div>
      )}
      <iframe key={screen} title={t('newsletter.preview.frame')} sandbox="" src={`${letters}/${id}/preview?${query}`} className={screen === 'phone' ? `${styles.frame} ${styles.phone}` : styles.frame} />
      {data && (
        <details className={styles.text}>
          <summary>{t('newsletter.preview.plain')}</summary>
          <pre>{data.text}</pre>
        </details>
      )}
    </div>
  )
}
