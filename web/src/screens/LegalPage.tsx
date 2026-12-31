import { useTranslation } from 'react-i18next'
import { Card } from '../components/Card'
import { Heading } from '../components/Heading'
import { LegalBody } from '../components/LegalBody'
import { formatDate } from '../format'
import type { LegalPageName, LegalText } from '../legal'
import { useLoad } from '../useAction'

/** Polityka prywatności, ciasteczka albo regulamin. Otwiera się też bez logowania. */
export function LegalPage({ page }: { page: LegalPageName }) {
  const { t, i18n } = useTranslation()
  const { data, alert } = useLoad<LegalText>(`/api/legal/${page}?lang=${i18n.language}`, true)
  return (
    <>
      <Heading level={2} text={t(`legal.pages.${page}`)} />
      {alert}
      {data && (
        <Card>
          <LegalBody html={data.html} />
          {page === 'terms' && <small>{t('legal.version', { version: data.termsVersion, date: formatDate(data.termsChangedAt, i18n.language) })}</small>}
          {data.updatedAt && <small>{t('legal.updated', { date: formatDate(data.updatedAt, i18n.language) })}</small>}
        </Card>
      )}
    </>
  )
}
