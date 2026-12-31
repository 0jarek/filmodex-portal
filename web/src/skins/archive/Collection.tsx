import { PartCover, PartLink, PartText } from '../../components/CollectionPart'
import type { CollectionView } from '..'
import styles from './Collection.module.css'
import home from './Home.module.css'

/** Segregator z numerowanymi przekładkami. Brakująca część to pusta przekładka. */
export function Collection({ name, covers, progress, back, parts }: CollectionView) {
  return (
    <div className={home.desk}>
      <div className={styles.cover}>
        <div className={styles.label}>
          <p>{back}</p>
          <h2>{name}</h2>
          {progress}
        </div>
        <div className={styles.stills} aria-hidden="true">
          {covers.slice(0, 4).map((url) => (
            <img key={url} src={url} alt="" />
          ))}
        </div>
      </div>
      <ol className={styles.dividers}>
        {parts.map((part, index) => (
          <li key={index} data-empty={!part.movie || undefined}>
            <PartLink part={part} className={styles.divider}>
              <PartCover part={part} number={index + 1} />
              <PartText part={part} />
            </PartLink>
          </li>
        ))}
      </ol>
    </div>
  )
}
