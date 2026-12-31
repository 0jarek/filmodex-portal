import type { ReactNode } from 'react'
import styles from './ListItem.module.css'
import { Heading } from './Heading'

/** Pozycja listy w karcie: nazwa, stan po prawej i opis pod spodem. */
export function ListItem({ name, person, icon, state, children }: { name: string; person?: string; icon?: ReactNode; state: ReactNode; children: ReactNode }) {
  return (
    <section className={styles.item}>
      <Heading level={4} text={name} person={person} icon={icon}>
        {state}
      </Heading>
      {children}
    </section>
  )
}
