import { PartCover, PartLink, PartText } from '../../components/CollectionPart'
import type { CollectionView } from '..'
import { Backdrop } from './Backdrop'
import styles from './Collection.module.css'

/** Maraton: części jak klatki na taśmie filmowej. */
export function Collection({ name, covers, progress, back, parts }: CollectionView) {
  return (
    <>
      <Backdrop covers={covers}>
        <div className={styles.title}>
          <p>{back}</p>
          <h2>{name}</h2>
          {progress}
        </div>
      </Backdrop>
      <ol className={styles.film}>
        {parts.map((part, index) => (
          <li key={index}>
            <PartLink part={part} className={styles.frame}>
              <PartCover part={part} number={index + 1} />
              <PartText part={part} />
            </PartLink>
          </li>
        ))}
      </ol>
    </>
  )
}
