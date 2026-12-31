import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { sortCrew } from '../crew'
import { Button } from './Button'
import { Names, type TitlePerson } from './Cast'
import { Facts } from './Facts'

/** Tyle nazwisk przy jednej pracy widać od razu. */
const shortList = 4

/** Najważniejsza ekipa, a reszta po kliknięciu. */
export function Crew({ people }: { people: TitlePerson[] }) {
  const { t } = useTranslation()
  const [all, setAll] = useState(false)
  const { groups, others, size } = sortCrew(people)
  if (size === 0) return null
  const more = others.length > 0 || groups.some((group) => group.people.length > shortList)
  // Nieznana praca zostaje po angielsku, ale tylko na pełnej liście.
  const jobs = (person: { jobs: string[] }) => person.jobs.map((job) => t(`jobs.${job}`, { defaultValue: job })).join(', ')
  return (
    <>
      <Facts
        facts={[
          ...groups.map((group): [string, React.ReactNode] => [t(`movie.key.${group.id}`), <Names people={(all ? group.people : group.people.slice(0, shortList)).map((person) => ({ ...person, character: null }))} />]),
          [t('movie.crew'), all && others.length > 0 && <Names people={others.map((person) => ({ ...person, character: jobs(person) }))} />],
        ]}
      />
      {more && (
        <div>
          <Button kind="secondary" aria-expanded={all} onClick={() => setAll(!all)}>
            {all ? t('movie.showLess') : t('movie.allCrew', { count: size })}
          </Button>
        </div>
      )}
    </>
  )
}
