import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { formatDate } from '../format'
import { useAction } from '../useAction'
import { Button } from './Button'

export interface FullSyncState {
  state: 'none' | 'waiting' | 'asked' | 'running' | 'partial' | 'failed' | 'done' | 'expired'
  requestedAt: string | null
  finishedAt: string | null
  received: number
  removed: number
  removalSkipped: boolean
  /** Dlaczego nie można teraz poprosić. Null: można. */
  blocked: 'inactive' | 'importing' | 'waiting' | 'recent' | null
  nextAt: string | null
}

/** Prośba do pluginu o całą listę plików od nowa i to, co z nią się dzieje. */
export function FullSync({ instanceId, request, reload }: { instanceId: string; request: FullSyncState; reload: () => Promise<unknown> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { state, blocked, received, removed } = request
  if (blocked === 'inactive') return null
  const date = (value: string | null) => (value ? formatDate(value, i18n.language) : '')

  const ask = () =>
    run(async () => {
      // Także po błędzie, bo ktoś mógł poprosić przed chwilą.
      try {
        await api('POST', `/api/admin/instances/${instanceId}/full-sync`, {})
      } finally {
        await reload()
      }
    })

  return (
    <div>
      <h4>{t('fullSync.title')}</h4>
      <p>{t('fullSync.what')}</p>
      <p>{t('fullSync.olderPlugin')}</p>
      {state !== 'none' && (
        <p role="status">
          {t(`fullSync.states.${state}`, { date: date(request.finishedAt ?? request.requestedAt) })}
          {state === 'done' && ` ${t('fullSync.received', { count: received })}`}
          {state === 'done' && ` ${request.removalSkipped ? t('lastSync.removalSkipped') : removed > 0 ? t('fullSync.removed', { count: removed }) : t('fullSync.nothingRemoved')}`}
        </p>
      )}
      {blocked === 'importing' && <p>{t('fullSync.importing')}</p>}
      {blocked === 'recent' && <p>{t('fullSync.recent', { date: date(request.nextAt) })}</p>}
      <Button kind="secondary" disabled={busy || blocked !== null} onClick={() => void ask()}>
        {t('fullSync.button')}
      </Button>
      {alert}
    </div>
  )
}
