import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api, type Group, type MovieRow } from '../api'
import { useAction, useLoad } from '../useAction'
import { Button } from './Button'
import styles from './DecisionForm.module.css'
import { Field } from './Field'
import { Form } from './Form'

/** Decyzja o grupie kopii z jednego serwera: dopasuj, podaj ID lub utwórz film albo serial, ignoruj. */
export function DecisionForm({ group, candidates = [], onDone }: { group: Group; candidates?: MovieRow[]; onDone: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const [query, setQuery] = useState('')
  const found = useLoad<MovieRow[]>(`/api/admin/movies?type=${group.type}&query=${encodeURIComponent(query)}`)
  const movies = query ? (found.data ?? []) : candidates

  // Teksty o serialu mają w słowniku dopisek _series.
  const text = (key: string) => t(`decision.${key}`, { context: group.type })

  const decide = async (body: object) => {
    await api('POST', '/api/admin/moderation/decisions', { instanceId: group.instanceId, key: group.key, ...body })
    await onDone()
  }

  return (
    <div className={styles.decision}>
      {alert}
      <section>
        <h4>{text('match')}</h4>
        <Field label={t('decision.search')} type="search" value={query} onChange={(event) => setQuery(event.target.value)} />
        <ul className={styles.movies}>
          {movies.map((movie) => (
            <li key={movie.mediaId}>
              <span>
                {movie.title} {movie.year && `(${movie.year})`}
              </span>
              <Button kind="secondary" disabled={busy} onClick={() => void run(() => decide({ action: 'match', mediaId: movie.mediaId }))}>
                {text('choose')}
              </Button>
            </li>
          ))}
        </ul>
        {query && found.data?.length === 0 && <p>{t('decision.nothing')}</p>}
        {found.alert}
      </section>
      <Form
        title={text('create')}
        submit={t('decision.save')}
        action={(data) =>
          decide({
            action: 'create',
            title: data.get('title'),
            language: data.get('language'),
            year: Number(data.get('year')) || null,
            ids: { imdb: data.get('imdb'), tmdb: data.get('tmdb'), tvdb: data.get('tvdb') },
          })
        }
      >
        <p>{text('createHint')}</p>
        <MovieFields title={group.title} language={group.language} year={group.year} ids={group.reason === 'conflict' ? {} : group.ids} />
      </Form>
      {group.reason !== 'ignored' && (
        <section>
          <h4>{t('decision.ignore')}</h4>
          <p>{t('decision.ignoreHint')}</p>
          <Button kind="danger" disabled={busy} onClick={() => void run(() => decide({ action: 'ignore' }))}>
            {t('decision.ignoreButton')}
          </Button>
        </section>
      )}
    </div>
  )
}

/** Podstawowe pola nowego filmu. */
export function MovieFields(props: { title?: string; language?: string | null; year?: number | null; ids?: Partial<Group['ids']> }) {
  const { t, i18n } = useTranslation()
  return (
    <>
      <Field label={t('edit.title')} name="title" defaultValue={props.title} maxLength={500} required />
      <Field
        label={t('edit.language')}
        hint={t('edit.languageHint')}
        name="language"
        defaultValue={props.language ?? i18n.language}
        pattern="[a-z]{2,3}"
        required
      />
      <Field label={t('edit.year')} name="year" type="number" min={1870} max={2200} defaultValue={props.year ?? ''} />
      <Field label="IMDb" name="imdb" placeholder="tt1160419" defaultValue={props.ids?.imdb ?? ''} />
      <Field label="TMDB" name="tmdb" inputMode="numeric" defaultValue={props.ids?.tmdb ?? ''} />
      <Field label="TVDB" name="tvdb" inputMode="numeric" defaultValue={props.ids?.tvdb ?? ''} />
    </>
  )
}
