import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { searchPath, useMySearches, type MySearch } from '../searches'
import { useAction } from '../useAction'
import { Button } from './Button'
import { Field } from './Field'
import styles from './MySearches.module.css'

/** Zapisane i ostatnie wyszukiwania na pustym ekranie wyników. Widzi je tylko ich właściciel. */
export function MySearches() {
  const { t } = useTranslation()
  const { searches, reload } = useMySearches(true)
  const { busy, run, alert } = useAction()
  if (!searches || searches.saved.length + searches.recent.length === 0) return null
  const remove = (path: string) =>
    run(async () => {
      await api('DELETE', `/api/searches/${path}`)
      await reload()
    })
  const list = (items: MySearch[]) => (
    <ul>
      {items.map((item) => (
        <li key={item.id}>
          <Link to={searchPath(item.query)}>{item.name ?? item.phrase}</Link>
          <Button type="button" kind="link" disabled={busy} aria-label={t('search.forget', { name: item.name ?? item.phrase })} onClick={() => remove(item.id)}>
            ✕
          </Button>
        </li>
      ))}
    </ul>
  )
  return (
    <section className={styles.searches} aria-label={t('search.mine')}>
      {searches.saved.length > 0 && (
        <div>
          <h3>{t('search.saved')}</h3>
          {list(searches.saved)}
        </div>
      )}
      {searches.recent.length > 0 && (
        <div>
          <h3>{t('search.recent')}</h3>
          {list(searches.recent)}
          <Button type="button" kind="secondary" disabled={busy} onClick={() => remove('recent')}>
            {t('search.clearRecent')}
          </Button>
        </div>
      )}
      <p>{t('search.private')}</p>
      {alert}
    </section>
  )
}

/** Zapisuje obecne filtry pod własną nazwą. Ta sama nazwa zastępuje poprzednie wyszukiwanie. */
export function SaveSearch({ query, phrase }: { query: string; phrase: string }) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(false)
  const [saved, setSaved] = useState('')
  const { busy, run, alert } = useAction()
  const save = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const name = String(new FormData(event.currentTarget).get('name')).trim()
    void run(async () => {
      await api('POST', '/api/searches', { query, phrase, name })
      setSaved(query)
      setOpen(false)
    })
  }
  if (saved === query) return <p role="status">{t('search.savedNow')}</p>
  if (!open)
    return (
      <div>
        <Button type="button" kind="secondary" onClick={() => setOpen(true)}>
          {t('search.save')}
        </Button>
      </div>
    )
  return (
    <form className={styles.save} onSubmit={save}>
      <Field label={t('search.name')} name="name" defaultValue={phrase.slice(0, 60)} maxLength={60} required autoFocus />
      <Button disabled={busy}>{t('search.saveNow')}</Button>
      <Button type="button" kind="link" onClick={() => setOpen(false)}>
        {t('search.cancel')}
      </Button>
      {alert}
    </form>
  )
}
