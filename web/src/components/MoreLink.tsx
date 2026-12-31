import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import type { HomeSection } from '../home'

/** Przejście z części strony głównej do pełnej listy. */
export function MoreLink({ section }: { section: HomeSection }) {
  const { t } = useTranslation()
  return (
    section.more && (
      <Link to={section.more} aria-label={t('home.moreOf', { name: section.title })}>
        {t('home.more')}
      </Link>
    )
  )
}
