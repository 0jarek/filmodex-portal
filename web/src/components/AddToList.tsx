import { useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { limits, listPath, type Visibility } from '../lists'
import { useAction, useAsk } from '../useAction'
import styles from './AddToList.module.css'
import { Button } from './Button'
import buttons from './Button.module.css'
import { Dialog } from './Dialog'
import { Checkbox, Field } from './Field'
import { Form } from './Form'

interface Props {
  mediaId: string
  title: string
  /** Na kafelku sam znak, żeby nie zabierać miejsca. */
  small?: boolean
}

/** Otwiera wybór własnych list, do których ma trafić tytuł. */
export function AddToList({ mediaId, title, small }: Props) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(false)
  return (
    <>
      <button type="button" className={`${buttons.button} ${buttons.secondary} ${small ? styles.small : ''}`} aria-haspopup="dialog" aria-label={t('lists.addTitle', { title })} title={small ? t('lists.add') : undefined} onClick={() => setOpen(true)}>
        {small ? <span aria-hidden="true">＋</span> : t('lists.add')}
      </button>
      {open && (
        <Dialog title={t('lists.addTitle', { title })} onClose={() => setOpen(false)}>
          <Choice mediaId={mediaId} />
        </Dialog>
      )}
    </>
  )
}

function Choice({ mediaId }: { mediaId: string }) {
  const { t } = useTranslation()
  const { data, reload, alert } = useAsk<{ lists: { listId: string; name: string; visibility: Visibility; has: boolean }[] }>('/api/lists/of', { mediaId })
  const { busy, run, alert: actionAlert } = useAction()
  if (!data) return alert || <p role="status">{t('lists.loading')}</p>
  return (
    <>
      {data.lists.length === 0 && <p>{t('lists.noneYet')}</p>}
      {data.lists.length > 0 && (
        <ul className={styles.lists}>
          {data.lists.map((list) => (
            <li key={list.listId}>
              <Checkbox
                label={list.name}
                checked={list.has}
                disabled={busy}
                onChange={() =>
                  void run(async () => {
                    await api('PUT', '/api/lists/titles', { listId: list.listId, mediaId, listed: !list.has })
                    await reload()
                  })
                }
              />
              <small>
                {t(`lists.seenBy.${list.visibility}`)} · <Link to={listPath(list.listId)} aria-label={t('lists.openNamed', { name: list.name })}>{t('lists.open')}</Link>
              </small>
            </li>
          ))}
        </ul>
      )}
      {actionAlert}
      {data.lists.length < limits.lists && (
        <Form
          key={data.lists.length}
          submit={t('lists.createWith')}
          action={async (form) => {
            await api('POST', '/api/lists', { name: form.get('name'), mediaId })
            await reload()
          }}
        >
          <Field label={t('lists.newName')} name="name" maxLength={limits.name} autoComplete="off" required hint={t('lists.newPrivate')} />
        </Form>
      )}
    </>
  )
}

/** Tekst przycisku, który robi jedną rzecz z całą listą. */
export function ListAction({ text, label, kind = 'secondary', action }: { text: string; label?: string; kind?: 'primary' | 'secondary' | 'danger' | 'link'; action: () => Promise<void> }) {
  const { busy, run, alert } = useAction()
  const button = useRef<HTMLButtonElement>(null)
  // Wyłączony albo przestawiony razem z wierszem przycisk gubi fokus, a kolejne naciśnięcie ma trafić w to samo miejsce.
  const act = async () => {
    await run(action)
    await new Promise((resolve) => requestAnimationFrame(resolve))
    if (document.activeElement === document.body) button.current?.focus()
  }
  return (
    <>
      <Button ref={button} type="button" kind={kind} aria-disabled={busy || undefined} aria-label={label} onClick={() => !busy && void act()}>
        {text}
      </Button>
      {alert}
    </>
  )
}
