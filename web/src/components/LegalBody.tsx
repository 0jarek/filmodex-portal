import styles from './LegalBody.module.css'

/** Treść strony prawnej. HTML przychodzi z API już oczyszczony według listy dozwolonych znaczników, bez stylów i skryptów. */
export function LegalBody({ html }: { html: string }) {
  return <div className={styles.body} dangerouslySetInnerHTML={{ __html: html }} />
}
