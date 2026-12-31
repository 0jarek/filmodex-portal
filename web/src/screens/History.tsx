import { useTranslation } from 'react-i18next'
import { Heading } from '../components/Heading'
import { HistoryList } from '../components/HistoryList'

export function History() {
  const { t } = useTranslation()
  return (
    <>
      <Heading level={2} text={t('history.title')} />
      <p>{t('history.hint')}</p>
      <HistoryList />
    </>
  )
}
