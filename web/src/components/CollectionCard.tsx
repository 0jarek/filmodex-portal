import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import styles from './CollectionCard.module.css'
import { Cover } from './Cover'

export interface CollectionSummary {
  collectionId: number
  name: string
  owned: number
  total: number
  watched: number
  /** Części przed premierą. Nie ma ich w total. */
  announced: number
  /** Czy portal zna już wszystkie części. */
  ready: boolean
  coverUrls: string[]
}

/** Rozłożony wachlarz okładek, nazwa i to, ile części mam. */
export function CollectionCard({ collection }: { collection: CollectionSummary }) {
  const { t } = useTranslation()
  const { collectionId, name, owned, total, watched, announced, ready, coverUrls } = collection
  return (
    <Link to={`/collections/${collectionId}`} className={styles.card}>
      <span className={styles.fan}>
        {(coverUrls.length > 0 ? coverUrls.slice(0, 3) : [null]).map((url, index) => (
          <span key={url ?? index}>
            <Cover url={url} />
          </span>
        ))}
      </span>
      <b>{name}</b>
      <span className={styles.numbers}>
        {ready ? t('collections.have', { owned, total }) : t('collections.haveKnown', { count: owned })}
        {watched > 0 && ` · ${t('collections.watched', { count: watched })}`}
        {announced > 0 && ` · ${t('collections.coming', { count: announced })}`}
      </span>
      {ready && total > 0 && (
        <span className={styles.steps} aria-hidden="true">
          {Array.from({ length: Math.min(total, 30) }, (_, index) => (
            <span key={index} data-full={index < Math.min(owned, 30) || undefined} />
          ))}
        </span>
      )}
    </Link>
  )
}
