import { useTranslation } from 'react-i18next'
import { CollectionTabs } from '../components/CollectionTabs'
import { Empty } from '../components/Empty'
import { Heading } from '../components/Heading'
import { Pages } from '../components/Pages'
import { WorkCard } from '../components/WorkCard'
import { NewWork } from '../components/WorkEditor'
import { useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import type { WorkInfo } from '../works'
import styles from './Collections.module.css'

/** Dzieła, na podstawie których powstały co najmniej dwa tytuły, a choć jeden jest w katalogu. */
export function Works({ canModerate }: { canModerate: boolean }) {
  const { t, i18n } = useTranslation()
  const { toPage, query } = useFilters([] as const)
  const { data, alert } = useLoad<{ total: number; page: number; pageSize: number; works: (WorkInfo & { coverUrls: string[] })[] }>(`/api/works?${query(i18n.language)}`, true)
  return (
    <>
      <Heading level={2} text={t('works.title')} label={t('works.beta')} />
      <p>{t('works.warning')}</p>
      <CollectionTabs />
      <p>{t('works.hint')}</p>
      {canModerate && <NewWork />}
      {alert}
      {data && (data.total > 0 ? <p role="status">{t('collections.count', { count: data.total })}</p> : <Empty picture="empty" text={t('works.empty')} />)}
      {data && data.works.length > 0 && (
        <ul className={styles.grid}>
          {data.works.map((work) => (
            <li key={work.workId}>
              <WorkCard work={work} />
            </li>
          ))}
        </ul>
      )}
      {data && <Pages list={data} onPage={toPage} />}
    </>
  )
}
