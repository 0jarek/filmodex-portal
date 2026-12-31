import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import styles from './RefreshSources.module.css'
import { ServerIcon } from './ServerIcon'

export interface SourceRow {
  name: string
  /** Nazwa serwera Jellyfin, do ikony. */
  server?: string
  /** Co stamtąd przyjdzie i kiedy albo krótko, dlaczego nic. */
  gives: string
  state?: ReactNode
}

/** Co Jellyfin przysyła przy obecnym zakresie importu. Okładka i cechy plików są zawsze. */
export function useJellyfinGives() {
  const { t, i18n } = useTranslation()
  return (fields: string[]) => {
    const parts = [...['descriptions', 'genres', 'countries', 'people', 'runtime', 'ageRating', 'ratings'].filter((field) => fields.includes(field)), 'cover', 'quality', 'audio', 'subtitles']
    return t('refresh.gives.jellyfin', { list: new Intl.ListFormat(i18n.language).format(parts.map((part) => t(`refresh.parts.${part}`))) })
  }
}

/** Skąd przyjdą dane: jeden wiersz na źródło. */
export function RefreshSources({ rows }: { rows: SourceRow[] }) {
  const { t } = useTranslation()
  return (
    <div className={styles.sources}>
      <p>{t('refresh.what')}</p>
      <ul>
        {rows.map(({ name, server, gives, state }) => (
          <li key={name}>
            <b><ServerIcon server={server} />{name}:</b> {gives}
            {state && <div role="status">{state}</div>}
          </li>
        ))}
      </ul>
      <p>{t('refresh.keeps')}</p>
    </div>
  )
}
