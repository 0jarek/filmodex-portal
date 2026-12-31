import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api, ApiError } from '../api'
import { sourceName } from '../ratings'
import { refreshSigns, signs, useSigns } from '../signs'
import { useAction } from '../useAction'
import { Button } from './Button'
import { Card } from './Card'
import { FileField } from './FileField'
import { Heading } from './Heading'
import styles from './RatingSignsCard.module.css'
import { Select } from './Select'
import { SourceSign } from './SourceSign'

const sources = ['imdb', 'tmdb', 'jellyfin', ...Object.keys(signs).filter((source) => source !== 'imdb')]

/** Znaki przy ocenach: podgląd wszystkich, własny obrazek i powrót do znaku portalu. Wybrany plik zapisuje się od razu. */
export function RatingSignsCard() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { maxBytes, signs: own } = useSigns()
  const [source, setSource] = useState(sources[0])
  const [notice, setNotice] = useState<string>()
  // Zmiana klucza czyści pole, więc ten sam plik można wybrać drugi raz.
  const [round, setRound] = useState(0)
  const isOwn = own.some((sign) => sign.source === source)
  const path = `/api/admin/ratings/signs/${source}`
  const change = (action: () => Promise<unknown>, done: string) => {
    if (busy) return
    setNotice(undefined)
    void run(async () => {
      await action()
      await refreshSigns()
      setRound((now) => now + 1)
      setNotice(done)
    })
  }

  return (
    <Card>
      <Heading level={3} text={t('ratingSigns.title')} />
      <p>{t('ratingSigns.about')}</p>
      <ul className={styles.all}>
        {sources.map((name) => (
          <li key={name}>
            <SourceSign source={name} slot />
            <span>{sourceName(t, name)}</span>
          </li>
        ))}
      </ul>
      <Select
        label={t('ratingSigns.source')}
        value={source}
        options={sources.map((name) => ({ value: name, label: sourceName(t, name) }))}
        onChange={(event) => {
          setSource(event.target.value)
          setNotice(undefined)
          setRound(round + 1)
        }}
      />
      <p>{t(isOwn ? 'ratingSigns.own' : 'ratingSigns.ours')}</p>
      <FileField
        key={round}
        label={t('ratingSigns.pick')}
        hint={t('ratingSigns.pickHint', { size: ((maxBytes || 10_485_760) / 1024 / 1024).toLocaleString(i18n.language) })}
        accept="image/jpeg,image/png,image/webp"
        disabled={busy}
        onPick={(file) =>
          file &&
          change(async () => {
            if (maxBytes > 0 && file.size > maxBytes) throw new ApiError(413, 'avatar_too_large')
            await api('POST', `${path}/file`, file)
          }, 'ratingSigns.saved')
        }
      />
      <p>
        <b>{t('ratingSigns.rights')}</b>
      </p>
      {isOwn && (
        <Button kind="secondary" disabled={busy} onClick={() => change(() => api('DELETE', path), 'ratingSigns.removed')}>
          {t('ratingSigns.remove')}
        </Button>
      )}
      {notice && <p role="status">{t(notice)}</p>}
      {alert}
    </Card>
  )
}
