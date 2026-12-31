import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import type { FileServer, Limits } from '../files'
import { useAction } from '../useAction'
import { Actions } from './Actions'
import { Button } from './Button'
import { Field } from './Field'
import { ServerIcon } from './ServerIcon'
import styles from './FileEditor.module.css'
import { TidyThreshold } from './TidyThreshold'

const names = { shortPercent: [10, 95], longPercent: [110, 1000], lowPercent: [1, 90], highPercent: [150, 10000], shortMovie: [1, 120] } as const

/** Progi słabej jakości i podejrzanych plików. Każdy serwer ma własne. */
export function FileLimits({ servers, defaults, onChanged }: { servers: FileServer[]; defaults: Limits; onChanged: (done: string) => Promise<void> }) {
  const { t } = useTranslation()
  return (
    <div className={styles.editor}>
      <TidyThreshold servers={servers} onChanged={() => onChanged(t('files.limits.saved'))} />
      <p>{t('files.limits.about')}</p>
      {servers.map((server) => (
        <ServerLimits key={`${server.instanceId} ${JSON.stringify(server.limits)}`} server={server} defaults={defaults} onChanged={onChanged} />
      ))}
    </div>
  )
}

function ServerLimits({ server, defaults, onChanged }: { server: FileServer; defaults: Limits; onChanged: (done: string) => Promise<void> }) {
  const { t } = useTranslation()
  const [limits, setLimits] = useState<Record<string, string>>(Object.fromEntries(Object.entries(server.limits).map(([name, value]) => [name, String(value)])))
  const { busy, run, alert } = useAction()
  const save = (next: Record<string, number>) =>
    run(async () => {
      await api('PUT', `/api/admin/files/limits/${server.instanceId}`, next)
      await onChanged(t('files.limits.saved'))
    })
  const usual = Object.entries(defaults).every(([name, value]) => server.limits[name as keyof Limits] === value)
  return (
    <form
      aria-label={t('files.limits.server', { server: server.name })}
      className={`${styles.editor} ${styles.group}`}
      onSubmit={(event) => {
        event.preventDefault()
        void save(Object.fromEntries(Object.keys(names).map((name) => [name, Number(limits[name])])))
      }}
    >
      <h4><ServerIcon server={server.instanceId} />{t('files.limits.server', { server: server.name })}</h4>
      <div className={styles.row}>
        {Object.entries(names).map(([name, [min, max]]) => (
          <Field key={name} label={t(`files.limits.${name}`)} type="number" required min={min} max={max} value={limits[name]} onChange={(event) => setLimits({ ...limits, [name]: event.target.value })} />
        ))}
      </div>
      <Actions>
        <Button disabled={busy}>{t('files.limits.save')}</Button>
        {!usual && (
          <Button type="button" kind="secondary" disabled={busy} onClick={() => void save({ ...defaults })}>
            {t('files.limits.reset')}
          </Button>
        )}
      </Actions>
      {alert}
    </form>
  )
}
