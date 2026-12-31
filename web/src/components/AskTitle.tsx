import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { AskLink } from './AskLink'
import { Badge } from './Badge'

export interface Asking {
  /** Tytułu nie ma na moich serwerach: can (nikt o niego nie prosi), others (ktoś z mojego serwera już prosi) albo mine. Null, gdy go mam. */
  ask?: 'can' | 'others' | 'mine' | null
  /** Ile osób prosi o tytuł na serwerach, którymi zarządzam. */
  wanted?: number | null
}

/** Prośba przy tytule, którego nie mam gdzie obejrzeć. Formularz powie też, dlaczego prosić nie można. */
export function AskTitle({ mediaId, title, state, main }: { mediaId: string; title: string; state?: Asking; main?: boolean }) {
  const { t } = useTranslation()
  if (!state) return null
  const text = t(state.ask === 'others' ? 'requests.join' : 'requests.send')
  return (
    <>
      {state.ask === 'mine' && <Badge tone="current">{t('requests.already')}</Badge>}
      {(state.ask === 'can' || state.ask === 'others') && <AskLink media={mediaId} text={text} label={`${text}: ${title}`} main={main} />}
      {!!state.wanted && (
        <Link to={`/requests/manage?media=${mediaId}`} aria-label={`${t('requests.people', { count: state.wanted })}: ${title}`}>
          {t('requests.people', { count: state.wanted })}
        </Link>
      )}
    </>
  )
}
