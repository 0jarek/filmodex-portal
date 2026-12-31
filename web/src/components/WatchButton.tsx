import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { useAction } from '../useAction'
import { Button } from './Button'

/** Dodaje film do listy „Chcę obejrzeć” albo go usuwa. Stan pokazuje od razu po odpowiedzi serwera. */
export function WatchButton(props: { mediaId: string; title: string; saved: boolean; main?: boolean; onChanged?: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const [saved, setSaved] = useState(props.saved)
  // Ten sam film bywa na stronie dwa razy, więc po odświeżeniu listy obowiązuje stan z serwera.
  useEffect(() => setSaved(props.saved), [props.saved])
  const toggle = () =>
    run(async () => {
      await api('PUT', '/api/watchlist', { mediaId: props.mediaId, saved: !saved })
      setSaved(!saved)
      await props.onChanged?.()
    })
  return (
    <>
      <Button kind={props.main && !saved ? 'primary' : 'secondary'} disabled={busy} aria-pressed={saved} aria-label={t('watchlist.toggle', { title: props.title })} onClick={() => void toggle()}>
        {t(saved ? 'watchlist.saved' : 'watchlist.add')}
      </Button>
      {alert}
    </>
  )
}
