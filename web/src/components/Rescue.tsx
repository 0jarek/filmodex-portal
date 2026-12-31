import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { useLoad } from '../useAction'
import { AskLink } from './AskLink'
import { Button } from './Button'
import { Cover } from './Cover'
import type { FilterValues } from './Filters'
import styles from './Rescue.module.css'

interface Help {
  /** Filtr do zdjęcia i liczba tytułów, które wtedy zostaną. */
  remove: { names: string[]; count: number }[]
  similar: { mediaId: string; type: 'movie' | 'series'; title: string; year: number | null; coverUrl: string | null }[]
}

/** Pomoc przy pustym wyniku: który filtr zdjąć i podobne tytuły. */
export function Rescue({ query, onChange }: { query: string; onChange: (values: Partial<FilterValues>) => void }) {
  const { t } = useTranslation()
  const { data } = useLoad<Help>(`/api/movies/rescue?${query}`)
  // Zapowiedzi są zwykle ukryte, więc tego filtra się nie zdejmuje, tylko się je pokazuje.
  const hidden = new URLSearchParams(query).get('announcements') === 'hide'
  // Na ekranie samych filmów i samych seriali rodzaj nie jest filtrem do zdjęcia.
  const remove = data?.remove.filter((item) => item.names[0] !== 'type') ?? []
  return (
    <>
      {remove.length > 0 && (
        <ul className={styles.remove}>
          {remove.map(({ names, count }) => (
            <li key={names[0]}>
              <Button type="button" kind="secondary" onClick={() => onChange(Object.fromEntries(names.map((name) => [name, name === 'announcements' && hidden ? ['show'] : []])))}>
                {names[0] === 'announcements' && hidden ? t('search.withAnnouncements', { titles: t('catalog.count', { count }) }) : t('search.without', { name: t(names[0] === 'from' ? 'search.years' : `filters.${names[0]}`), titles: t('catalog.count', { count }) })}
              </Button>
            </li>
          ))}
        </ul>
      )}
      {data && data.similar.length > 0 && (
        <section className={styles.similar} aria-label={t('search.similar')}>
          <h3>{t('search.similar')}</h3>
          <ul>
            {data.similar.map((movie) => (
              <li key={movie.mediaId}>
                <Link to={`/movies/${movie.mediaId}`}>
                  <Cover url={movie.coverUrl} />
                  <span>
                    <b>{movie.title}</b> {[t(`kinds.one.${movie.type}`), movie.year].filter(Boolean).join(' · ')}
                  </span>
                </Link>
              </li>
            ))}
          </ul>
        </section>
      )}
      <div className={styles.ask}>
        <p>{t('requests.notFound')}</p>
        <AskLink text={t('requests.new')} />
      </div>
    </>
  )
}
