import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import type { Overview, Saved, View } from '../files'
import { useAction } from '../useAction'
import { Actions } from './Actions'
import { Button } from './Button'
import { Checkbox, Field } from './Field'
import styles from './FileEditor.module.css'

interface Props {
  view: View
  /** Własny filtr, od którego zaczęto. */
  saved?: Saved
  own: Saved[]
  max: Overview['max']
  isMainAdmin: boolean
  onSaved: (id: string | null, done: string) => Promise<void>
}

/** Zapis filtra pod nazwą, a przy własnym także zmiana, kopia, kolejność i usunięcie. */
export function FileSave({ view, saved, own, max, isMainAdmin, onSaved }: Props) {
  const { t } = useTranslation()
  const [name, setName] = useState(saved?.name ?? '')
  const [shared, setShared] = useState(saved?.shared ?? false)
  const [asking, setAsking] = useState(false)
  const { busy, run, alert } = useAction()
  const place = own.findIndex((item) => item.id === saved?.id)
  const save = (id?: string) =>
    run(async () => {
      const { id: next } = await api<{ id: string }>(id ? 'PUT' : 'POST', `/api/admin/files/filters${id ? `/${id}` : ''}`, { name: name.trim(), shared, view })
      await onSaved(next, t('files.saved', { name: name.trim() }))
    })
  const move = (step: number) =>
    run(async () => {
      const ids = own.map((item) => item.id)
      ;[ids[place], ids[place + step]] = [ids[place + step], ids[place]]
      await api('PUT', '/api/admin/files/filters/order', ids)
      await onSaved(saved!.id, t('files.moved', { name: saved!.name }))
    })
  return (
    <form
      aria-label={t('files.save')}
      className={styles.editor}
      onSubmit={(event) => {
        event.preventDefault()
        void save(saved?.id)
      }}
    >
      <div className={styles.row}>
        <Field label={t('files.name')} required maxLength={60} value={name} onChange={(event) => setName(event.target.value)} />
        {isMainAdmin && <Checkbox label={t('files.share')} checked={shared} onChange={() => setShared(!shared)} />}
      </div>
      <Actions>
        <Button disabled={busy || (!saved && own.length >= max)}>{t(saved ? 'files.saveChanges' : 'files.saveNew')}</Button>
        {saved && (
          <>
            <Button type="button" kind="secondary" disabled={busy || !name.trim() || name.trim() === saved.name || own.length >= max} onClick={() => void save()}>
              {t('files.saveCopy')}
            </Button>
            {place > 0 && (
              <Button type="button" kind="secondary" disabled={busy} onClick={() => void move(-1)}>
                {t('files.earlier')}
              </Button>
            )}
            {place < own.length - 1 && (
              <Button type="button" kind="secondary" disabled={busy} onClick={() => void move(1)}>
                {t('files.later')}
              </Button>
            )}
            <Button
              type="button"
              kind="danger"
              disabled={busy}
              onClick={() => {
                if (!asking) return setAsking(true)
                void run(async () => {
                  await api('DELETE', `/api/admin/files/filters/${saved.id}`)
                  await onSaved(null, t('files.deleted', { name: saved.name }))
                })
              }}
            >
              {t(asking ? 'files.deleteSure' : 'files.delete')}
            </Button>
          </>
        )}
      </Actions>
      {own.length >= max && <p>{t('files.tooMany', { count: max })}</p>}
      {alert}
    </form>
  )
}
