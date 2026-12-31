import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { kindsOf, type TrackChoice, type TrackTarget } from '../calendar'
import { useAction, useAsk } from '../useAction'
import { Actions } from './Actions'
import { Button } from './Button'
import buttons from './Button.module.css'
import { Checkbox } from './Field'
import { Form } from './Form'
import { Popup } from './Popup'
import styles from './TrackEditor.module.css'

/** Wybór: premiery publiczne i osobno pojawienie się na serwerze albo w moich subskrypcjach. */
export function TrackFields({ kinds, choice, whole }: { kinds: string[]; choice: TrackChoice; whole: boolean }) {
  const { t } = useTranslation()
  return (
    <>
      <fieldset className={styles.choice}>
        <legend>{t('tracking.public')}</legend>
        {kinds.map((kind) => (
          <Checkbox key={kind} name="kind" value={kind} label={t(`tracking.kinds.${kind}`)} defaultChecked={choice.kinds.includes(kind)} />
        ))}
      </fieldset>
      <fieldset className={styles.choice}>
        <legend>{t('tracking.mine')}</legend>
        <Checkbox name="server" label={t('tracking.server')} defaultChecked={choice.server} />
        <Checkbox name="subscribed" label={t('tracking.subscribed')} defaultChecked={choice.subscribed} />
      </fieldset>
      {whole && (
        <fieldset className={styles.choice}>
          <legend>{t('tracking.episodes')}</legend>
          <Checkbox name="whole" label={t('tracking.wholeOnly')} defaultChecked={choice.whole} />
        </fieldset>
      )}
    </>
  )
}

export const readChoice = (form: FormData): TrackChoice => ({ kinds: form.getAll('kind') as string[], server: form.has('server'), whole: form.has('whole'), subscribed: form.has('subscribed') })

/** Przycisk przy śledzonym tytule: zmiana wyboru albo koniec śledzenia. */
export function TrackEditor({ target, type, title, choice, text, onSaved }: { target: TrackTarget; type: 'movie' | 'series'; title: string; choice: TrackChoice; text: string; onSaved: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const [saves, setSaves] = useState(0)
  return (
    <Popup className={`${buttons.button} ${buttons.secondary}`} closeOn={saves} text={text}>
      <Form
        submit={t('tracking.save')}
        action={async (form) => {
          await api('PUT', '/api/tracking', { ...target, ...readChoice(form) })
          await onSaved()
          setSaves(saves + 1)
        }}
      >
        <TrackFields kinds={kindsOf(type)} choice={choice} whole={type === 'series'} />
      </Form>
      {alert}
      <Actions>
        <Button
          kind="link"
          disabled={busy}
          aria-label={`${t('tracking.stop')}: ${title}`}
          onClick={() =>
            void run(async () => {
              await api('POST', '/api/tracking/stop', target)
              await onSaved()
            })
          }
        >
          {t('tracking.stop')}
        </Button>
      </Actions>
      <small>{t('tracking.private')}</small>
    </Popup>
  )
}

interface Of {
  tracks: { season: number; choice: TrackChoice }[]
  byCollection: boolean
  worth: boolean
}

/** „Śledź” przy tytule, sezonie albo kolekcji. Jedno kliknięcie włącza domyślny wybór, a potem można go zmienić. */
export function TrackButton({ target, type, title }: { target: TrackTarget; type: 'movie' | 'series'; title: string }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const { mediaId = null, collectionId = null, season = 0 } = target
  const { data, reload } = useAsk<Of>('/api/tracking/of', { mediaId, collectionId })
  if (!data) return null
  const own = data.tracks.find((track) => track.season === season)
  const context = season > 0 ? 'season' : undefined
  if (own) return <TrackEditor target={target} type={type} title={title} choice={own.choice} text={t('tracking.on', { context })} onSaved={reload} />
  return (
    <>
      <Button
        kind="secondary"
        disabled={busy}
        aria-label={`${t('tracking.start', { context })}: ${title}`}
        onClick={() =>
          void run(async () => {
            await api('PUT', '/api/tracking', target)
            await reload()
          })
        }
      >
        {t('tracking.start', { context })}
      </Button>
      {season === 0 && data.byCollection && <small>{t('tracking.byCollection')}</small>}
      {season === 0 && data.worth && <small>{t('tracking.worthOne')}</small>}
      {alert}
    </>
  )
}
