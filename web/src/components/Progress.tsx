import { useTranslation } from 'react-i18next'
import styles from './Progress.module.css'

/** Postęp z liczbami albo w procentach. Bez niczego do zrobienia się nie pokazuje. */
export function Progress({ label, done, total, percent }: { label: string; done: number; total: number; percent?: boolean }) {
  const { t, i18n } = useTranslation()
  if (total === 0) return null
  return (
    <label className={styles.progress}>
      {label}: {percent ? (done / total).toLocaleString(i18n.language, { style: 'percent' }) : t('tmdb.of', { done: done.toLocaleString(i18n.language), total: total.toLocaleString(i18n.language) })}
      <progress value={done} max={total} />
    </label>
  )
}
