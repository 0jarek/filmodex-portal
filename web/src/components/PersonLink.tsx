import type { ReactNode } from 'react'
import { Link } from 'react-router'
import type { FigureKind } from './Figure'

export interface PersonRef {
  /** Null, gdy portal zna tylko nazwisko. Wtedy strona może łączyć różne osoby. */
  personId: number | null
  name: string
  faceUrl?: string | null
  /** Rysunek zamiast zdjęcia. */
  figure?: FigureKind
  /** Czy portal może pobrać zdjęcie, którego jeszcze nie ma. */
  mayAsk?: boolean
}

export const personPath = ({ personId, name }: Pick<PersonRef, 'personId' | 'name'>) => (personId === null ? `/people?${new URLSearchParams({ name })}` : `/people/${personId}`)

export function PersonLink({ person, children }: { person: PersonRef; children?: ReactNode }) {
  return <Link to={personPath(person)}>{children ?? person.name}</Link>
}
