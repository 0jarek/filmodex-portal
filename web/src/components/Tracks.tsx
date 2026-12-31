import { useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { channelLayout, languageName, soundFormat } from '../format'
import { Button } from './Button'
import styles from './Tracks.module.css'

export interface AudioTrack {
  language: string | null
  codec: string | null
  channels: number | null
}

export interface SubtitleTrack {
  language: string | null
}

/** Pierwsze pozycje, a reszta po rozwinięciu. Jednej ukrytej nie opłaca się chować. */
function Shortened({ items, limit, className }: { items: ReactNode[]; limit: number; className: string }) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(false)
  const long = items.length > limit + 1
  return (
    <>
      <ul className={className}>{long && !open ? items.slice(0, limit) : items}</ul>
      {long && (
        <Button type="button" kind="link" aria-expanded={open} onClick={() => setOpen(!open)}>
          {open ? t('movie.showLess') : t('movie.showMore', { count: items.length - limit })}
        </Button>
      )}
    </>
  )
}

/** Dźwięk: jedna ścieżka w wierszu. Napisy: każdy język raz. Język strony jest pierwszy, reszta w kolejności z pliku. */
export function Tracks({ audio, subtitles }: { audio: AudioTrack[]; subtitles: SubtitleTrack[] }) {
  const { t, i18n } = useTranslation()
  const name = (track: SubtitleTrack) => (track.language && track.language !== 'und' ? languageName(track.language, i18n.language) : t('movie.unknownLanguage'))
  const own = languageName(i18n.language, i18n.language)
  const ownFirst = (names: string[]) => names.map((_, index) => index).sort((a, b) => Number(names[b] === own) - Number(names[a] === own))

  const audioNames = audio.map(name)
  const languages = [...new Set(subtitles.map(name))]
  return (
    <dl className={styles.tracks}>
      <dt>{t('movie.audio')}</dt>
      <dd>
        {audio.length === 0 ? (
          t('movie.noAudioData')
        ) : (
          <Shortened
            limit={6}
            className={styles.audio}
            items={ownFirst(audioNames).map((index) => (
              <li key={index}>
                <b>{audioNames[index]}</b>{' '}
                <span>{audio[index].channels ? <span className={styles.channels}>{channelLayout(audio[index].channels!) ?? t('movie.channels', { count: audio[index].channels! })}</span> : null}</span>{' '}
                <span>{soundFormat(audio[index].codec)}</span>
              </li>
            ))}
          />
        )}
      </dd>
      <dt>{t('movie.subtitles')}</dt>
      <dd>
        {languages.length === 0 ? (
          t('movie.noSubtitles')
        ) : (
          <Shortened
            limit={8}
            className={styles.labels}
            items={ownFirst(languages).map((index) => (
              <li key={index}>{languages[index]}</li>
            ))}
          />
        )}
      </dd>
    </dl>
  )
}
