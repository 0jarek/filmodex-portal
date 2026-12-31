import { Link } from 'react-router'
import { AskTitle } from '../../components/AskTitle'
import { Cover } from '../../components/Cover'
import { Icon } from '../../components/Icon'
import { KindAndYear } from '../../components/MovieCard'
import { QualityStrip } from '../../components/Quality'
import type { PersonView } from '..'
import home from './Home.module.css'
import styles from './Person.module.css'

/** Teczka osobowa: zdjęcie na spinaczu, dane i szuflady z tytułami. */
export function Person({ name, photo, covers, facts, story, sections }: PersonView) {
  return (
    <div className={home.desk}>
      <div className={styles.file}>
        <div className={styles.stills} aria-hidden="true">
          {covers.slice(0, 5).map((url) => (
            <img key={url} src={url} alt="" />
          ))}
        </div>
        <div className={styles.photo}>{photo}</div>
        <div className={styles.record}>
          <h2>{name}</h2>
          {facts}
          {story}
        </div>
      </div>
      <div className={home.drawers}>
        {sections.map((section) => (
          <section key={section.id} className={home.drawer} aria-label={section.title}>
            <div className={home.tab}>
              <Icon name={section.id === 'actor' ? 'people' : 'movie'} />
              <h3>{section.title}</h3>
            </div>
            <div className={home.inside}>
              <ul>
                {section.items.map(({ movie, role }) => (
                  <li key={movie.mediaId}>
                    <Link to={`/movies/${movie.mediaId}`} className={home.entry}>
                      <Cover url={movie.coverUrl} />
                      <span className={home.titles}>
                        <b>{movie.title}</b>
                        {role && <span>{role}</span>}
                        <KindAndYear movie={movie} />
                      </span>
                      <QualityStrip movie={movie} />
                    </Link>
                    <AskTitle mediaId={movie.mediaId} title={movie.title} state={movie} />
                  </li>
                ))}
              </ul>
            </div>
          </section>
        ))}
      </div>
    </div>
  )
}
