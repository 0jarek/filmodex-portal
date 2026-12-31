import { useTranslation } from 'react-i18next'
import { formatDate } from '../format'
import { Button } from './Button'
import { Card } from './Card'
import styles from './LinkBox.module.css'

export interface CreatedLink {
  email: string
  link: string | null
  expiresAt: string
}

/** Link jednorazowy do skopiowania albo potwierdzenie, że poszedł pocztą. */
export function LinkBox({ created, onClose }: { created: CreatedLink; onClose: () => void }) {
  const { t, i18n } = useTranslation()
  const date = formatDate(created.expiresAt, i18n.language)
  return (
    <div role="status">
      <Card>
        <p>{t(created.link ? 'link.copy' : 'link.sent', { email: created.email, date })}</p>
        {created.link && <output className={styles.link}>{created.link}</output>}
        <Button kind="secondary" onClick={onClose}>
          {t('link.close')}
        </Button>
      </Card>
    </div>
  )
}
