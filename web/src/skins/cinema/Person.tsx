import { Heading } from '../../components/Heading'
import { MovieCard } from '../../components/MovieCard'
import type { PersonView } from '..'
import { Backdrop } from './Backdrop'
import styles from './Person.module.css'

/** Gwiazda wieczoru: portret w świetle, a za nim ściana jej filmów. */
export function Person({ name, photo, covers, facts, story, sections }: PersonView) {
  return (
    <>
      <Backdrop covers={covers}>
        <div className={styles.star}>
          <div className={styles.photo}>{photo}</div>
          <div className={styles.text}>
            <h2>{name}</h2>
            {facts}
            {story}
          </div>
        </div>
      </Backdrop>
      {sections.map((section) => (
        <section key={section.id} className={styles.section} aria-label={section.title}>
          <Heading level={3} text={section.title} />
          <ul className={styles.films}>
            {section.items.map(({ movie, role }) => (
              <li key={movie.mediaId}>
                <MovieCard movie={movie} what={role} plain />
              </li>
            ))}
          </ul>
        </section>
      ))}
    </>
  )
}
