import { useTranslation } from 'react-i18next'
import type { Group } from '../api'

/** Co serwer podał o filmie albo serialu. Tytuł może być nazwą pliku. Serial nie ma wersji, bo nie jest plikiem. */
export function SourceDetails({ group }: { group: Group }) {
  const { t } = useTranslation()
  const ids = Object.entries(group.ids).filter(([, value]) => value)
  return (
    <div>
      <p>{[group.year, group.originalTitle, group.type !== 'series' && t('moderation.copies', { count: group.copies })].filter(Boolean).join(' · ')}</p>
      <p>{ids.length > 0 ? ids.map(([provider, value]) => `${provider.toUpperCase()}: ${value}`).join(', ') : t('moderation.noIds')}</p>
    </div>
  )
}
