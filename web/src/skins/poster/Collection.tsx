import { PartCover, PartLink, PartText } from '../../components/CollectionPart'
import type { CollectionView } from '..'
import styles from './Collection.module.css'
import person from './Person.module.css'

/** Cała seria na jednym słupie. Po brakujących częściach zostały puste ramki. */
export function Collection({ name, covers, progress, back, parts }: CollectionView) {
  return (
    <>
      <div className={`${person.lead} ${styles.lead}`}>
        <div className={person.torn} aria-hidden="true">
          {covers.slice(0, 6).map((url) => (
            <img key={url} src={url} alt="" />
          ))}
        </div>
        <p>{back}</p>
        <h2>{name}</h2>
        {progress}
      </div>
      <ol className={styles.wall}>
        {parts.map((part, index) => (
          <li key={index}>
            <PartLink part={part} className={styles.sheet}>
              <PartCover part={part} number={index + 1} />
              <PartText part={part} />
            </PartLink>
          </li>
        ))}
      </ol>
    </>
  )
}
