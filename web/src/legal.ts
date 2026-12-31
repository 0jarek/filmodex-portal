/** Publiczne strony. Nazwa jest też adresem strony i API. */
export const legalPages = ['privacy', 'cookies', 'terms'] as const
export type LegalPageName = (typeof legalPages)[number]

export interface LegalText {
  html: string
  /** Null: tekst domyślny. */
  updatedAt: string | null
  termsVersion: number
  termsChangedAt: string
}
