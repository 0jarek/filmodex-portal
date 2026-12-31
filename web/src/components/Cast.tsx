import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useFaces } from '../useFaces'
import { Button } from './Button'
import styles from './Cast.module.css'
import { PersonFace } from './PersonFace'
import { PersonLink, type PersonRef } from './PersonLink'

export interface TitlePerson extends PersonRef {
  role: 'actor' | 'director' | 'crew'
  character: string | null
}

/** Tyle osób widać od razu. */
const shortCast = 12

/** Obsada: nazwisko prowadzi do strony osoby, a pod nim jest postać. */
export function Cast({ people }: { people: TitlePerson[] }) {
  const { t } = useTranslation()
  const [all, setAll] = useState(false)
  if (people.length === 0) return null
  return (
    <section className={styles.cast} aria-label={t('movie.actors')}>
      <h3>{t('movie.actors')}</h3>
      <Names people={people.slice(0, all ? undefined : shortCast)} />
      {people.length > shortCast && (
        <div>
          <Button kind="secondary" aria-expanded={all} onClick={() => setAll(!all)}>
            {all ? t('movie.showLess') : t('movie.allActors', { count: people.length })}
          </Button>
        </div>
      )}
    </section>
  )
}

/** Osoby ze zdjęciami. Cały kafelek prowadzi do strony osoby. */
export function Names({ people }: { people: (PersonRef & { character?: string | null })[] }) {
  const faceOf = useFaces(people)
  return (
    <ul className={styles.people}>
      {people.map((person, index) => (
        <li key={`${person.personId} ${person.name} ${index}`}>
          <PersonFace url={faceOf(person)} figure={person.figure} />
          <span>
            <PersonLink person={person} />
            {person.character && <small>{person.character}</small>}
          </span>
        </li>
      ))}
    </ul>
  )
}
