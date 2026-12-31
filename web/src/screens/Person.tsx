import { Trans, useTranslation } from 'react-i18next'
import { Link, useParams, useSearchParams } from 'react-router'
import type { MovieTile } from '../components/MovieCard'
import { Button } from '../components/Button'
import { Names } from '../components/Cast'
import type { FigureKind } from '../components/Figure'
import { personPath } from '../components/PersonLink'
import { Portrait } from '../components/Portrait'
import { jobsOf } from '../crew'
import { formatDay, languageName } from '../format'
import type { PersonSection } from '../skins'
import { api } from '../api'
import { useAction, useLoad } from '../useAction'
import { useRefill } from '../useRefill'
import { useSkin } from '../useSkin'
import styles from './Person.module.css'

interface PersonPage {
  personId: number | null
  name: string
  department?: string | null
  birthday?: string | null
  deathday?: string | null
  birthplace?: string | null
  biography?: { text: string; language: string } | null
  photoUrl?: string | null
  figure?: FigureKind
  /** Moderator oznaczył zdjęcie, a TMDB nie ma jeszcze innego. */
  photoIsWrong?: boolean
  waiting: boolean
  ready: boolean
  /** False, gdy biografia wygasła albo jeszcze nie przyszła. */
  biographyReady: boolean
  titles: { movie: MovieTile; roles: { role: 'actor' | 'director' | 'crew'; character: string | null }[] }[]
  /** Ile tytułów bez danych z TMDB ma kogoś o tym nazwisku. */
  sameName: number
  /** Osoby z TMDB o tym samym nazwisku, tylko na stronie według nazwiska. */
  people: { personId: number; name: string; department: string | null; faceUrl?: string | null; figure?: FigureKind }[]
}

const roles = ['director', 'actor', 'crew'] as const

/** Osoba z numerem TMDB (/people/123) albo znana tylko z nazwiska (/people?name=…). */
export function Person({ canModerate }: { canModerate: boolean }) {
  const { t, i18n } = useTranslation()
  const { Person: View } = useSkin()
  const { personId } = useParams()
  const name = useSearchParams()[0].get('name') ?? ''
  const { data: person, reload, alert } = useLoad<PersonPage>(`/api/people${personId ? `/${personId}` : ''}?${new URLSearchParams({ lang: i18n.language, ...(personId ? {} : { name }) })}`)
  const { busy, run, alert: saveAlert } = useAction()
  useRefill(!!person?.waiting, reload)
  if (!person) return alert || null

  const day = (value: string) => formatDay(value, i18n.language)
  const department = (value: string) => t(`people.departments.${value}`, { defaultValue: value })
  const facts = [person.department && department(person.department), person.birthday && t('people.born', { date: day(person.birthday) }), person.deathday && t('people.died', { date: day(person.deathday) }), person.birthplace].filter(Boolean)
  const sections: PersonSection[] = roles
    .map((role) => ({
      id: role,
      title: t(`people.roles.${role}`),
      // Sama nazwa pracy wystarcza. Przy roli dopisujemy, że chodzi o postać.
      items: person.titles.flatMap(({ movie, roles: played }) => {
        const found = played.find((item) => item.role === role)
        return found ? [{ movie: { ...movie, labelled: true }, role: found.character && (role === 'crew' ? jobsOf(found.character).map((job) => t(`jobs.${job}`, { defaultValue: job })).join(', ') : t('people.as', { character: found.character })) }] : []
      }),
    }))
    .filter((section) => section.items.length > 0)
  const { biography, waiting, ready, biographyReady } = person

  return (
    <View
      name={person.name}
      photo={<Portrait key={person.photoUrl} url={person.photoUrl ?? null} name={person.name} figure={person.figure} />}
      covers={[...new Set(person.titles.map(({ movie }) => movie.coverUrl))].filter((url) => url !== null)}
      facts={facts.length > 0 && <p>{facts.join(' · ')}</p>}
      story={
        <>
          {biography && (
            <details className={styles.story} open={biography.text.length < 500}>
              {/* Krótki opis widać od razu, a długi po kliknięciu. */}
              <summary>{t('people.biography')}</summary>
              <p lang={biography.language}>{biography.text}</p>
              {biography.language !== i18n.language && <small>{t('movie.otherLanguage', { language: languageName(biography.language, i18n.language) })}</small>}
            </details>
          )}
          <p role="status">{waiting && !ready ? t('people.waiting') : waiting && !biographyReady ? t('people.waitingBiography') : ''}</p>
          {!waiting && !biographyReady && <p>{t(ready ? 'people.laterBiography' : 'people.later')}</p>}
          {biographyReady && person.personId !== null && !biography && <p>{t('people.noBiography')}</p>}
          {person.personId === null && <p>{t('people.byName')}</p>}
          {person.people.length > 0 && (
            <>
              <p>{t('people.sameName')}</p>
              <Names people={person.people.map((other) => ({ ...other, character: other.department && department(other.department) }))} />
            </>
          )}
          {person.sameName > 0 && (
            <p>
              <Trans i18nKey="people.unsure" count={person.sameName} components={{ page: <Link to={personPath({ personId: null, name: person.name })} /> }} />
            </p>
          )}
          {canModerate && person.photoIsWrong && <p>{t('people.photoIsWrong')}</p>}
          {canModerate && (person.photoUrl || person.photoIsWrong) && (
            <div>
              <Button
                kind="secondary"
                disabled={busy}
                onClick={() =>
                  void run(async () => {
                    await api(person.photoIsWrong ? 'DELETE' : 'PUT', `/api/admin/people/${person.personId}/wrong-photo`, person.photoIsWrong ? undefined : {})
                    await reload()
                  })
                }
              >
                {t(person.photoIsWrong ? 'people.undoWrong' : 'people.wrongPhoto')}
              </Button>
            </div>
          )}
          {saveAlert}
        </>
      }
      sections={sections}
    />
  )
}
