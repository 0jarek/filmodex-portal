import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Field, TextArea } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { LegalBody } from '../components/LegalBody'
import { Message } from '../components/Message'
import { RemovedHtml, type RemovedItem } from '../components/RemovedHtml'
import { Tabs } from '../components/Tabs'
import { formatDate } from '../format'
import { legalPages, type LegalPageName } from '../legal'
import { writtenLanguages, type Written } from '../newsletters'
import { useAction, useLoad } from '../useAction'

interface Saved {
  page: LegalPageName
  language: Written
  html: string
  updatedAt: string | null
}
interface Legal {
  operator: { name: string | null; address: string | null; contact: string | null }
  incomplete: boolean
  termsVersion: number
  termsChangedAt: string
  people: number
  accepted: number
  texts: Saved[]
}

const path = '/api/admin/legal'

/** Kto prowadzi portal, trzy publiczne teksty i ponowne pytanie o regulamin. */
export function LegalSettings() {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<Legal>(path)
  const { busy, run, alert: askAlert } = useAction()
  const [page, setPage] = useState<LegalPageName>('privacy')
  const [language, setLanguage] = useState<Written>(i18n.language === 'en' ? 'en' : 'pl')
  const [saved, setSaved] = useState(false)
  const [asking, setAsking] = useState(false)
  const text = data?.texts.find((item) => item.page === page && item.language === language)
  return (
    <>
      <Heading level={2} text={t('legal.adminTitle')}>
        <Link to="/settings">{t('nav.settings')}</Link>
      </Heading>
      <p>{t('legal.adminHint')}</p>
      <Message kind="warning">{t('legal.notAdvice')}</Message>
      {alert}
      {data && (
        <Card>
          <Form
            title={t('legal.operator')}
            submit={t('legal.save')}
            action={async (form) => {
              setSaved(false)
              await api('PUT', `${path}/operator`, { name: form.get('name'), address: form.get('address'), contact: form.get('contact') })
              await reload()
              setSaved(true)
            }}
          >
            <p>{t('legal.operatorHint')}</p>
            <Field label={t('legal.name')} name="name" defaultValue={data.operator.name ?? ''} maxLength={300} autoComplete="off" />
            <Field label={t('legal.address')} name="address" defaultValue={data.operator.address ?? ''} maxLength={300} autoComplete="off" />
            <Field label={t('legal.contact')} hint={t('legal.contactHint')} name="contact" defaultValue={data.operator.contact ?? ''} maxLength={300} autoComplete="off" />
          </Form>
          {saved && <p role="status">{t(data.incomplete ? 'legal.savedIncomplete' : 'legal.saved')}</p>}
        </Card>
      )}
      {data && text && (
        <Card>
          <h3>{t('legal.texts')}</h3>
          <Tabs label={t('legal.page')} value={page} options={legalPages.map((value) => ({ value, label: t(`legal.pages.${value}`) }))} onChange={setPage} />
          <Tabs label={t('newsletter.language')} value={language} options={writtenLanguages.map((value) => ({ value, label: t(`newsletter.languages.${value}`) }))} onChange={setLanguage} />
          <TextEditor key={`${page} ${language} ${text.updatedAt}`} text={text} onChanged={reload} />
        </Card>
      )}
      {data && (
        <Card>
          <h3>{t('legal.askAgain')}</h3>
          <p>{t('legal.version', { version: data.termsVersion, date: formatDate(data.termsChangedAt, i18n.language) })}</p>
          <p>{t('legal.accepted', { accepted: data.accepted, count: data.people })}</p>
          <p>{t('legal.askAgainHint')}</p>
          {askAlert}
          <Actions>
            <Button
              type="button"
              kind={asking ? 'danger' : 'secondary'}
              disabled={busy}
              onClick={() =>
                asking
                  ? void run(async () => {
                      try {
                        await api('POST', `${path}/ask-again`, { version: data.termsVersion })
                      } finally {
                        setAsking(false)
                        await reload()
                      }
                    })
                  : setAsking(true)
              }
            >
              {t(asking ? 'legal.askAgainSure' : 'legal.askAgainButton')}
            </Button>
            {asking && (
              <Button type="button" kind="secondary" onClick={() => setAsking(false)}>
                {t('links.cancel')}
              </Button>
            )}
          </Actions>
        </Card>
      )}
    </>
  )
}

/** Jeden tekst w jednym języku: treść, podgląd z danymi prowadzącego i powrót do domyślnego. */
function TextEditor({ text, onChanged }: { text: Saved; onChanged: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [html, setHtml] = useState(text.html)
  const [preview, setPreview] = useState<{ html: string; removed: RemovedItem[] }>()
  const [resetting, setResetting] = useState(false)
  const mine = `${path}/texts/${text.page}/${text.language}`
  const marks = text.language === 'pl' ? ['portal', 'prowadzący', 'adres', 'kontakt'] : ['portal', 'operator', 'address', 'contact']
  return (
    <>
      <p role="status">{text.updatedAt ? t('legal.updated', { date: formatDate(text.updatedAt, i18n.language) }) : t('legal.isDefault')}</p>
      <TextArea label={t('legal.html')} hint={t('legal.htmlHint', { marks: marks.map((mark) => `{{${mark}}}`).join(', ') })} lang={text.language} value={html} rows={18} maxLength={200_000} spellCheck={false} onChange={(event) => setHtml(event.target.value)} />
      {alert}
      <Actions>
        <Button type="button" kind="secondary" disabled={busy} onClick={() => void run(async () => setPreview(await api('POST', `${path}/preview/${text.language}`, { html })))}>
          {t('legal.preview')}
        </Button>
        <Button
          type="button"
          disabled={busy || html === text.html}
          onClick={() =>
            void run(async () => {
              await api('PUT', mine, { html })
              await onChanged()
            })
          }
        >
          {t('legal.saveText')}
        </Button>
        {text.updatedAt && (
          <Button
            type="button"
            kind="danger"
            disabled={busy}
            onClick={() =>
              resetting
                ? void run(async () => {
                    await api('DELETE', mine)
                    await onChanged()
                  })
                : setResetting(true)
            }
          >
            {t(resetting ? 'legal.resetSure' : 'legal.reset')}
          </Button>
        )}
      </Actions>
      {preview && (
        <section aria-label={t('legal.preview')}>
          <RemovedHtml items={preview.removed} />
          <LegalBody html={preview.html} />
        </section>
      )}
    </>
  )
}
