import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api, ApiError } from '../api'
import { AvatarCrop } from '../components/AvatarCrop'
import { Button } from '../components/Button'
import { FileField } from '../components/FileField'
import { Heading } from '../components/Heading'
import { ServerIcon, ServerPictureView } from '../components/ServerIcon'
import { refreshServers, serverColors, serverIcons, useServer, useServers } from '../servers'
import { useAction } from '../useAction'
import styles from './ServerIconChoice.module.css'

/** Ikona serwera: z listy, w wybranym kolorze, albo z pliku. Każdy wybór zapisuje się od razu. */
export function ServerIconChoice({ instanceId, name }: { instanceId: string; name: string }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { maxBytes } = useServers()
  const now = useServer(instanceId)
  const [picked, setPicked] = useState<{ file: File; bitmap: ImageBitmap }>()
  const [notice, setNotice] = useState<string>()
  // Zmiana klucza czyści pole, więc ten sam plik można wybrać drugi raz.
  const [round, setRound] = useState(0)
  if (!now) return null

  const path = `/api/admin/instances/${instanceId}/icon`
  const drop = () => {
    setPicked(undefined)
    setRound(round + 1)
  }
  const change = (action: () => Promise<unknown>, done: string) => {
    if (busy) return
    setNotice(undefined)
    void run(async () => {
      await action()
      drop()
      await refreshServers()
      setNotice(done)
    })
  }
  const choose = (icon: string, color: string) => change(() => api('PUT', path, { icon, color }), 'serverIcon.saved')
  const pick = (file: File | undefined) => {
    setNotice(undefined)
    setPicked(undefined)
    if (!file) return
    void run(async () => {
      if (file.size > maxBytes) throw new ApiError(413, 'avatar_too_large')
      const bitmap = await createImageBitmap(file).catch(() => {
        throw new ApiError(422, 'invalid_image')
      })
      setPicked({ file, bitmap })
    })
  }
  const option = (icon: string, color: string, label: string, pressed: boolean) => (
    <li key={label}>
      <button type="button" aria-label={label} title={label} aria-pressed={pressed} aria-disabled={busy} onClick={() => choose(icon, color)}>
        <ServerPictureView picture={{ icon, color, image: null }} />
      </button>
    </li>
  )

  return (
    <section className={styles.choice} aria-label={t('serverIcon.title', { name })}>
      <div className={styles.now}>
        <ServerIcon server={instanceId} large />
        <div>
          <p>{t(now.image ? 'serverIcon.fromFile' : now.own ? 'serverIcon.chosen' : 'serverIcon.default')}</p>
          {now.own && (
            <Button kind="secondary" disabled={busy} onClick={() => change(() => api('DELETE', path), 'serverIcon.removed')}>
              {t('serverIcon.remove')}
            </Button>
          )}
        </div>
      </div>
      <p>{t('serverIcon.hint')}</p>
      {notice && <p role="status">{t(notice)}</p>}
      {alert}
      <Heading level={4} text={t('serverIcon.icon')} />
      <ul className={styles.options}>{Object.keys(serverIcons).map((icon) => option(icon, now.color, t(`serverIcon.icons.${icon}`), !now.image && now.icon === icon))}</ul>
      <Heading level={4} text={t('serverIcon.color')} />
      <ul className={styles.options}>{serverColors.map((color) => option(now.icon, color, t(`serverIcon.colors.${color}`), !now.image && now.color === color))}</ul>
      <Heading level={4} text={t('serverIcon.file')} />
      <FileField
        key={round}
        label={t('avatar.pick')}
        hint={t('avatar.pickHint', { size: (maxBytes / 1024 / 1024).toLocaleString(i18n.language) })}
        accept="image/jpeg,image/png,image/webp"
        onPick={pick}
      />
      {picked && (
        <AvatarCrop
          picture={picked.bitmap}
          busy={busy}
          save={t('serverIcon.save')}
          onCancel={drop}
          onSave={({ x, y, size }) => change(() => api('POST', `${path}/file?x=${x.toFixed(4)}&y=${y.toFixed(4)}&size=${size.toFixed(4)}`, picked.file), 'serverIcon.saved')}
        />
      )}
    </section>
  )
}
