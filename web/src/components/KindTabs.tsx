import { useTranslation } from 'react-i18next'
import type { FilterOptions, Kind } from './Filters'
import styles from './KindTabs.module.css'

/** Wybór rodzaju tytułów z liczbą wyników każdego z nich. */
export function KindTabs({ kind, counts, kinds = ['all', 'movie', 'series'], onKind }: { kind: Kind; kinds?: Kind[]; counts?: NonNullable<FilterOptions['types']>; onKind: (kind: Kind) => void }) {
  const { t, i18n } = useTranslation()
  const numbers = counts && { ...counts, all: counts.movie + counts.series }
  return (
    <div role="group" aria-label={t('kinds.choose')} className={styles.tabs}>
      {kinds.map((item) => (
        <button key={item} type="button" aria-pressed={kind === item} onClick={() => onKind(item)}>
          {t(`kinds.${item}`)} {numbers && <span>({numbers[item].toLocaleString(i18n.language)})</span>}
        </button>
      ))}
    </div>
  )
}
