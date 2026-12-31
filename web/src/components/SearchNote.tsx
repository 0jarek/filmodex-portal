import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { phrasePath, resultsQuery, type Understood } from '../searches'
import { useLoad } from '../useAction'
import styles from './SearchNote.module.css'

/** Jak portal odczytał frazę: co pominął, co poprawił i jak szukać inaczej. Same filtry są obok jako etykiety. */
export function SearchNote({ phrase }: { phrase: string }) {
  const { t } = useTranslation()
  const { data } = useLoad<Understood>(phrasePath(phrase))
  const words = (list: string[]) => list.map((word) => t('search.quoted', { text: word })).join(', ')
  return (
    <section className={styles.note} aria-label={t('search.howRead')}>
      <p>
        {data?.title ? t('search.isTitle', { title: data.title }) : t('search.readAs', { phrase })}{' '}
        {data && data.corrected.length > 0 && t('search.corrected', { words: words(data.corrected) })}{' '}
        {data && data.ignored.length > 0 && t('search.ignored', { words: words(data.ignored) })}
      </p>
      <ul>
        <li>
          <Link to={`/search?${new URLSearchParams({ q: phrase })}`}>{t('search.exact')}</Link>
        </li>
        {data?.other && (
          <li>
            <Link to={`/search?${resultsQuery(phrase, data.other)}`}>{t('search.asFilters')}</Link>
          </li>
        )}
      </ul>
    </section>
  )
}
