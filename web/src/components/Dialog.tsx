import { useEffect, useId, useRef, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Button } from './Button'
import styles from './Dialog.module.css'

/** Okno na środku ekranu, gdy obok przycisku nie ma miejsca. Zamyka je Escape, kliknięcie obok i przycisk. Fokus wraca tam, skąd przyszedł. */
export function Dialog({ title, onClose, children }: { title: string; onClose: () => void; children: ReactNode }) {
  const { t } = useTranslation()
  const id = useId()
  const box = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const dialog = box.current!
    // Bez obsługi okien modalnych zostaje zwykły panel.
    if (dialog.showModal) dialog.showModal()
    else dialog.setAttribute('open', '')
  }, [])
  return (
    <dialog ref={box} className={styles.dialog} aria-labelledby={id} onClose={onClose} onClick={(event) => event.target === box.current && box.current.close?.()}>
      <div className={styles.content}>
        <h3 id={id}>{title}</h3>
        {children}
        <Button kind="secondary" type="button" onClick={() => (box.current?.close ? box.current.close() : onClose())}>
          {t('lists.close')}
        </Button>
      </div>
    </dialog>
  )
}
