import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api, ApiError, type User } from '../api'
import { readyAvatars, type AvatarState } from '../avatars'
import { Actions } from '../components/Actions'
import { AddressHint, isPublicAddress } from '../components/AddressHint'
import { Avatar } from '../components/Avatar'
import { AvatarCrop } from '../components/AvatarCrop'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { FileField } from '../components/FileField'
import { Heading } from '../components/Heading'
import { Message } from '../components/Message'
import { Section } from '../components/Section'
import { Select } from '../components/Select'
import { openGoogle } from '../google'
import { useAction, useLoad } from '../useAction'
import styles from './AvatarChoice.module.css'

const path = '/api/account/avatar'
const checkEvery = 2000

/** Avatar: gotowy, z pliku albo z Google, i od razu to, kto go widzi. */
export function AvatarChoice({ user, publicUrl, onChanged }: { user: User; publicUrl: string; onChanged: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<AvatarState>(path)
  const [picked, setPicked] = useState<ImageBitmap>()
  const [file, setFile] = useState<File>()
  const [notice, setNotice] = useState<string>()
  // Zmiana klucza czyści pole wyboru pliku, więc ten sam plik można wybrać drugi raz.
  const [round, setRound] = useState(0)

  const waiting = data?.download === 'waiting'
  useEffect(() => {
    if (!waiting) return
    const timer = setInterval(() => {
      if (!document.hidden) void Promise.all([reload(), onChanged()]).catch(() => undefined)
    }, checkEvery)
    return () => clearInterval(timer)
  }, [waiting])

  if (!data) return loadAlert || null

  const drop = () => {
    setPicked(undefined)
    setFile(undefined)
    setRound(round + 1)
  }
  const change = (action: () => Promise<unknown>, done: string) => {
    setNotice(undefined)
    return run(async () => {
      await action()
      drop()
      await Promise.all([reload(), onChanged()])
      setNotice(done)
    })
  }
  const pick = (chosen: File | undefined) => {
    setNotice(undefined)
    setPicked(undefined)
    if (!chosen) return
    void run(async () => {
      if (chosen.size > data.maxBytes) throw new ApiError(413, 'avatar_too_large')
      const bitmap = await createImageBitmap(chosen).catch(() => {
        throw new ApiError(422, 'invalid_image')
      })
      setFile(chosen)
      setPicked(bitmap)
    })
  }

  return (
    <Section id="avatar">
      <Card>
        <Heading level={2} text={t('avatar.title')} />
        <div className={styles.now}>
          <Avatar name={user.displayName} picture={user.avatar} size="large" />
          <div>
            <p>{t(`avatar.kinds.${data.kind ?? 'none'}`)}</p>
            {data.kind && (
              <Button kind="secondary" disabled={busy} onClick={() => void change(() => api('DELETE', path), 'avatar.removed')}>
                {t('avatar.remove')}
              </Button>
            )}
          </div>
        </div>
        {notice && <p role="status">{t(notice)}</p>}
        {alert}

        <Section id="avatar-visibility">
          <Select
            label={t('avatar.visibility')}
            value={data.visibility}
            disabled={busy}
            options={['me', 'friends', 'everyone'].map((value) => ({ value, label: t(`mine.visible.${value}`) }))}
            onChange={(event) => {
              const { value } = event.target
              setNotice(undefined)
              void run(async () => {
                await api('PUT', `${path}/visibility`, { visibility: value })
                await reload()
                setNotice('avatar.visibilitySaved')
              })
            }}
          />
          <p>{t('avatar.visibilityHint')}</p>
        </Section>

        <Heading level={3} text={t('avatar.ready')} />
        <ul className={styles.ready}>
          {Object.keys(readyAvatars).map((ready) => (
            <li key={ready}>
              <button
                type="button"
                aria-label={t(`avatar.pictures.${ready}`)}
                title={t(`avatar.pictures.${ready}`)}
                aria-pressed={user.avatar?.ready === ready}
                aria-disabled={busy}
                onClick={() => busy || void change(() => api('PUT', path, { ready }), 'avatar.saved')}
              >
                <Avatar name="" picture={{ ready, image: null }} size="medium" />
              </button>
            </li>
          ))}
        </ul>

        <Heading level={3} text={t('avatar.file')} />
        <FileField
          key={round}
          label={t('avatar.pick')}
          hint={t('avatar.pickHint', { size: (data.maxBytes / 1024 / 1024).toLocaleString(i18n.language) })}
          accept="image/jpeg,image/png,image/webp"
          onPick={pick}
        />
        {picked && file && (
          <AvatarCrop
            picture={picked}
            busy={busy}
            onCancel={drop}
            onSave={({ x, y, size }) => void change(() => api('POST', `${path}/file?x=${x.toFixed(4)}&y=${y.toFixed(4)}&size=${size.toFixed(4)}`, file), 'avatar.saved')}
          />
        )}

        {data.google !== 'off' && (
          <>
            <Heading level={3} text={t('avatar.google')} />
            <p>{t(data.google === 'linked' ? 'avatar.googleHint' : 'avatar.googleUnlinked')}</p>
            {data.google === 'linked' && !isPublicAddress(publicUrl) && <AddressHint publicUrl={publicUrl} />}
            {data.google === 'linked' && isPublicAddress(publicUrl) && (
              <Actions>
                <Button kind="secondary" disabled={busy || waiting} onClick={() => void run(() => openGoogle('avatar'))}>
                  {t(data.kind === 'google' ? 'avatar.googleAgain' : 'avatar.googleUse')}
                </Button>
              </Actions>
            )}
            {waiting && <p role="status">{t('avatar.googleWaiting')}</p>}
            {data.download === 'failed' && <Message kind="error">{t('avatar.googleFailed')}</Message>}
          </>
        )}
      </Card>
    </Section>
  )
}
