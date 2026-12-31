import type { ComponentType, ReactNode } from 'react'
import type { Kind } from '../components/Filters'
import type { Part } from '../components/CollectionPart'
import type { MovieTile } from '../components/MovieCard'
import type { MovieList } from '../components/MovieGrid'
import type { HomeView } from '../home'

/** Gatunek z nazwą w języku strony i liczbą tytułów. */
export interface Genre {
  key: string
  name: string
  count: number
}

/** Dane i gotowe części katalogu albo listy „Chcę obejrzeć”. Skórka tylko je układa. */
export interface CatalogView {
  kind: Kind
  title: string
  /** Pierwsza strona katalogu bez wyszukiwania i filtrów. */
  start: boolean
  filters: ReactNode
  /** Liczba tytułów, informacja o pustym katalogu albo błąd. */
  status: ReactNode
  list?: MovieList
  onPage: (page: number) => void
  onChanged: () => Promise<void>
  /** Puste na liście „Chcę obejrzeć”. */
  genres: Genre[]
  chosenGenres: string[]
  /** Zaznacza gatunek albo go odznacza. Pusty klucz odznacza wszystkie. */
  onGenre: (key: string) => void
}

/** Gotowe części strony filmu albo serialu. W serialu „where” to sezony. */
export interface MovieView {
  coverUrl: string | null
  heading: ReactNode
  line: ReactNode
  save: ReactNode
  /** Moja ocena. Pod opisem i przyciskami. */
  rate: ReactNode
  overview: ReactNode
  where: ReactNode
  facts: ReactNode
}

/** Reżyseria, aktorstwo albo ekipa. Tytuły z moich serwerów są pierwsze. */
export interface PersonSection {
  id: 'director' | 'actor' | 'crew'
  title: string
  items: { movie: MovieTile; role: string | null }[]
}

/** Gotowe części strony osoby. */
export interface PersonView {
  name: string
  /** Zdjęcie 2:3 albo monogram. */
  photo: ReactNode
  /** Okładki tytułów tej osoby, na tło. */
  covers: string[]
  facts: ReactNode
  story: ReactNode
  sections: PersonSection[]
}

/** Gotowe części strony kolekcji. */
export interface CollectionView {
  name: string
  covers: string[]
  progress: ReactNode
  back: ReactNode
  parts: Part[]
}

/** Karta tytułu, o który ktoś prosi. */
export interface RequestView {
  poster: ReactNode
  heading: ReactNode
  facts: ReactNode
  /** Stan prośby. Puste, dopóki prośby nie ma. */
  stamp?: ReactNode
  children: ReactNode
}

export interface Skin {
  id: string
  name: Record<string, string>
  font: { name: string; license: string }
  Home: ComponentType<HomeView>
  Catalog: ComponentType<CatalogView>
  Movie: ComponentType<MovieView>
  Person: ComponentType<PersonView>
  Collection: ComponentType<CollectionView>
  Request: ComponentType<RequestView>
  /** Tło ekranu logowania i strony błędu. */
  Scene: ComponentType<{ children: ReactNode }>
}

// Każdy katalog z plikiem index.ts jest skórką. Nowej nie trzeba nigdzie dopisywać.
const found = import.meta.glob<Omit<Skin, 'id'>>('./*/index.ts', { eager: true, import: 'default' })

export const skins: Skin[] = Object.entries(found).map(([path, skin]) => ({ ...skin, id: path.split('/')[1] }))

/** Pierwsza znana skórka z podanych. Zapisana nazwa mogła zniknąć z nowszej wersji portalu. */
export function findSkin(...ids: (string | null | undefined)[]): Skin {
  for (const id of [...ids, 'cinema']) {
    const skin = skins.find((item) => item.id === id)
    if (skin) return skin
  }
  return skins[0]
}

export const skinName = (skin: Skin, language: string) => skin.name[language] ?? skin.name.en
