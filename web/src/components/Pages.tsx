import { useTranslation } from 'react-i18next'
import { Actions } from './Actions'
import { Button } from './Button'

/** Przejście między stronami listy filmów. */
export function Pages({ list: { total, page, pageSize }, onPage }: { list: { total: number; page: number; pageSize: number }; onPage: (page: number) => void }) {
  const { t } = useTranslation()
  const pages = Math.max(1, Math.ceil(total / pageSize))
  if (pages === 1 && page <= 1) return null
  return (
    <nav aria-label={t('catalog.pages')}>
      <Actions>
        <Button kind="secondary" disabled={page <= 1} onClick={() => onPage(Math.min(page - 1, pages))}>
          {t('catalog.previous')}
        </Button>
        <span>{t('catalog.page', { page, pages })}</span>
        <Button kind="secondary" disabled={page >= pages} onClick={() => onPage(page + 1)}>
          {t('catalog.next')}
        </Button>
      </Actions>
    </nav>
  )
}
