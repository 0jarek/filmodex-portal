import { useTranslation } from 'react-i18next'
import { CollectionTabs } from '../components/CollectionTabs'
import { CollectionCard, type CollectionSummary } from '../components/CollectionCard'
import { Empty } from '../components/Empty'
import { FilterRow } from '../components/Filters'
import { Heading } from '../components/Heading'
import { Pages } from '../components/Pages'
import { Select } from '../components/Select'
import { useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import styles from './Collections.module.css'

/** Kolekcje, z których coś jest w katalogu. */
export function Collections() {
  const { t, i18n } = useTranslation()
  const { values, change, toPage, query } = useFilters(['filter'] as const)
  const chosen = values.filter.at(-1) ?? ''
  const { data, alert } = useLoad<{ total: number; page: number; pageSize: number; collections: CollectionSummary[] }>(`/api/collections?${query(i18n.language)}`, true)
  return (
    <>
      <Heading level={2} text={t('collections.title')} />
      <CollectionTabs />
      <p>{t('collections.hint')}</p>
      <FilterRow>
        <Select
          label={t('collections.show')}
          value={chosen}
          options={['', 'incomplete', 'started'].map((value) => ({ value, label: t(`collections.filters.${value || 'all'}`) }))}
          onChange={(event) => change({ filter: event.target.value ? [event.target.value] : [] })}
        />
      </FilterRow>
      {alert}
      {data && (data.total > 0 ? <p role="status">{t('collections.count', { count: data.total })}</p> : <Empty picture={chosen ? 'nothing' : 'empty'} text={t(chosen ? 'collections.nothing' : 'collections.empty')} />)}
      {data && data.collections.length > 0 && (
        <ul className={styles.grid}>
          {data.collections.map((collection) => (
            <li key={collection.collectionId}>
              <CollectionCard collection={collection} />
            </li>
          ))}
        </ul>
      )}
      {data && <Pages list={data} onPage={toPage} />}
    </>
  )
}
