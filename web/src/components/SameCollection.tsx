import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { useLoad } from '../useAction'
import { type Part, PartCover, PartLink, PartText } from './CollectionPart'
import { Heading } from './Heading'
import styles from './OtherAdaptations.module.css'
import { Row } from './Row'

/** Pozostałe filmy z tej samej serii, także zapowiedziane, w kolejności premier. Gdy portal ich jeszcze nie zna, nie ma tu nic. */
export function SameCollection({ mediaId, collection }: { mediaId: string; collection: { collectionId: number; name: string } }) {
  const { t, i18n } = useTranslation()
  const { data } = useLoad<{ parts: Part[] }>(`/api/collections/${collection.collectionId}?lang=${i18n.language}`)
  const others = data?.parts.map((part, index) => ({ part, number: index + 1 })).filter(({ part }) => part.movie?.mediaId !== mediaId) ?? []
  if (others.length === 0) return null
  return (
    <section className={styles.section} aria-label={`${t('movie.sameCollection')}. ${collection.name}`}>
      <Heading level={3} text={t('movie.sameCollection')} />
      <p>
        <Link to={`/collections/${collection.collectionId}`}>{collection.name}</Link>
      </p>
      <Row label={collection.name}>
        {others.map(({ part, number }) => (
          <li key={part.tmdbId ?? part.movie?.mediaId ?? number} className={styles.part}>
            <PartLink part={part} className={styles.link}>
              <PartCover part={part} number={number} />
              <PartText part={part} />
            </PartLink>
          </li>
        ))}
      </Row>
    </section>
  )
}
