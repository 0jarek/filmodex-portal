import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { useAction } from '../useAction'
import { Button } from './Button'
import styles from './LinkActions.module.css'

/** Dwa różne sposoby zakończenia powiązania. Każdy ma obok opis, co stanie się z historią. */
export function LinkActions({ linkId, onDone }: { linkId: string; onDone: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  return (
    <div className={styles.choices}>
      <div>
        <Button
          kind="secondary"
          disabled={busy}
          onClick={() =>
            void run(async () => {
              await api('DELETE', `/api/account/links/${linkId}`)
              await onDone()
            })
          }
        >
          {t('links.end')}
        </Button>
        <p>{t('links.endHint')}</p>
      </div>
      <div className={styles.erase}>
        <Disown linkId={linkId} text="links.disown" onDone={onDone} />
        <p>{t('links.disownHint')}</p>
      </div>
      {alert}
    </div>
  )
}

/** Usuwa wszystko, co przyszło z jednego powiązania. Najpierw mówi, ile tytułów zniknie. */
export function Disown({ linkId, text, onDone }: { linkId: string; text: 'links.disown' | 'links.erasePast'; onDone: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const disown = () =>
    run(async () => {
      const { titles } = await api<{ titles: number }>('GET', `/api/account/links/${linkId}/titles`)
      if (!window.confirm(t('links.disownConfirm', { count: titles }))) return
      await api('DELETE', `/api/account/links/${linkId}/history`)
      await onDone()
    })
  return (
    <>
      <Button kind="danger" disabled={busy} onClick={() => void disown()}>
        {t(text)}
      </Button>
      {alert}
    </>
  )
}
