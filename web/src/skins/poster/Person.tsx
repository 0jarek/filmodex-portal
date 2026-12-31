import { Heading } from '../../components/Heading'
import { MovieCard } from '../../components/MovieCard'
import { Row } from '../../components/Row'
import type { PersonView } from '..'
import home from './Home.module.css'
import styles from './Person.module.css'

/** Plakat z nazwiskiem na całą szerokość i krzywo przyklejonym portretem, a pod nim kolorowe pasy z filmami. */
export function Person({ name, photo, covers, facts, story, sections }: PersonView) {
  return (
    <>
      <div className={styles.lead}>
        <div className={styles.torn} aria-hidden="true">
          {covers.slice(0, 6).map((url) => (
            <img key={url} src={url} alt="" />
          ))}
        </div>
        <h2>{name}</h2>
      </div>
      <div className={styles.sheet}>
        <div className={styles.photo}>{photo}</div>
        <div className={styles.text}>
          {facts && <div className={styles.facts}>{facts}</div>}
          {story}
        </div>
      </div>
      {sections.map((section) => (
        <section key={section.id} className={home.band} aria-label={section.title}>
          <Heading level={3} text={section.title} />
          <Row label={section.title}>
            {section.items.map(({ movie, role }) => (
              <li key={movie.mediaId}>
                <MovieCard movie={movie} what={role} plain />
              </li>
            ))}
          </Row>
        </section>
      ))}
    </>
  )
}
