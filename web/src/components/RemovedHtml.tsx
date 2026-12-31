import { useTranslation } from 'react-i18next'
import styles from './RemovedHtml.module.css'

export interface RemovedItem {
  /** Bez języka, gdy tekst jest tylko w jednym. */
  language?: string
  kind: string
  name: string
  count: number
}

/** Co portal usunął z HTML wpisanego przez administratora. */
export function RemovedHtml({ items }: { items: RemovedItem[] }) {
  const { t } = useTranslation()
  return (
    <div role="status">
      <h4>{t('newsletter.removed.title')}</h4>
      {items.length === 0 ? (
        <p>{t('newsletter.removed.none')}</p>
      ) : (
        <ul className={styles.removed}>
          {items.map((item) => (
            <li key={`${item.language} ${item.kind} ${item.name}`}>
              {item.language && `${t(`newsletter.languages.${item.language}`)}: `}
              {t([`newsletter.removed.kinds.${item.kind}`, 'newsletter.removed.kinds.tag'])} {item.name && <code>{item.name}</code>} {item.count > 1 && `× ${item.count}`}
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
