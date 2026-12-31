import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api, ApiError } from '../api'
import { Card } from '../components/Card'
import { Checkbox } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { LegalBody } from '../components/LegalBody'
import type { LegalText } from '../legal'
import { useLoad } from '../useAction'

/** Pyta o regulamin zamiast każdego ekranu portalu, dopóki osoba go nie zaakceptuje. Wylogować się i usunąć konto można bez tego. */
export function TermsQuestion({ name, version, onAccepted }: { name: string; version: number; onAccepted: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  // Numer w adresie pobiera tekst jeszcze raz, gdy regulamin zmieni się w trakcie czytania.
  const { data, alert } = useLoad<LegalText>(`/api/legal/terms?lang=${i18n.language}&v=${version}`, true)
  const [changed, setChanged] = useState(false)
  return (
    <>
      <Heading level={2} text={t('legal.question', { name })} />
      <p>{t(changed ? 'errors.terms_changed' : 'legal.questionHint')}</p>
      {alert}
      {data && (
        <>
          <Card>
            <LegalBody html={data.html} />
          </Card>
          <Card>
            <Form
              submit={t('legal.continue')}
              action={async () => {
                try {
                  await api('POST', '/api/account/terms', { version })
                } catch (error) {
                  if (!(error instanceof ApiError && error.code === 'terms_changed')) throw error
                  setChanged(true)
                }
                await onAccepted()
              }}
            >
              <Checkbox key={version} label={t('legal.accept')} name="terms" required />
              <p>
                <Link to="/privacy">{t('legal.pages.privacy')}</Link> · <Link to="/cookies">{t('legal.pages.cookies')}</Link>
              </p>
            </Form>
            <p>
              {t('legal.refuse')} <Link to="/account">{t('legal.toAccount')}</Link>
            </p>
          </Card>
        </>
      )}
    </>
  )
}
