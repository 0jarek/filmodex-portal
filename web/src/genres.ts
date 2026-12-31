import type { TFunction } from 'i18next'

/** Nazwa gatunku w języku strony. Nieznany gatunek zostaje taki, jak podał go serwer. */
export const genreName = (t: TFunction, key: string, name: string) => t(`genres.${key}`, { defaultValue: name })

/** Gatunki tytułu bez powtórzeń: „Sci-Fi” i „Science fiction” to ten sam gatunek. */
export const genreNames = (t: TFunction, title: { genres: string[]; genreKeys: string[] }) => [...new Set(title.genres.map((name, index) => genreName(t, title.genreKeys[index] ?? name, name)))]
