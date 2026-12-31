import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { workLine, type WorkInfo } from '../works'
import card from './CollectionCard.module.css'
import { Cover } from './Cover'
import { Icon } from './Icon'
import styles from './WorkCard.module.css'

/** Karta dzieła. Ikona książki albo filmu i pełne zdanie odróżniają ją od serii. */
export function WorkCard({ work }: { work: WorkInfo & { coverUrls: string[] } }) {
  const { t } = useTranslation()
  return (
    <Link to={`/works/${work.workId}`} className={card.card}>
      <span className={card.fan}>
        {(work.coverUrls.length > 0 ? work.coverUrls.slice(0, 3) : [null]).map((url, index) => (
          <span key={url ?? index}>
            <Cover url={url} />
          </span>
        ))}
      </span>
      <b className={styles.line}>
        <WorkIcon kind={work.kind} /> <span>{workLine(t, work)}</span>
      </b>
      <span className={card.numbers}>{t('works.have', { owned: work.owned, total: work.total })}</span>
    </Link>
  )
}

export function WorkIcon({ kind }: Pick<WorkInfo, 'kind'>) {
  return <Icon name={kind === 'film' ? 'movie' : kind === 'series' ? 'series' : 'book'} />
}
