import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { Cover } from '../../components/Cover'
import { Heading } from '../../components/Heading'
import { Icon } from '../../components/Icon'
import { MoreLink } from '../../components/MoreLink'
import { Arrival, MovieCard, TileRatings } from '../../components/MovieCard'
import { QualityStrip } from '../../components/Quality'
import { Row } from '../../components/Row'
import type { HomeSection, HomeView } from '../../home'
import styles from './Home.module.css'

/** Duży plakat i sześć małych wypełnia ścianę bez dziur: w pięciu kolumnach i w dwóch na telefonie. */
const wallSize = 7

/** Słup ogłoszeniowy: najnowsze tytuły to ściana krzywo naklejonych plakatów, a dalsze części to kolorowe pasy. */
export function Home({ sections, notice, source }: HomeView) {
  const { t } = useTranslation()
  const [first, ...rest] = sections
  const onWall = first && ['newMovies', 'newSeries'].includes(first.id)
  return (
    <>
      <div className={styles.lead}>
        <Icon name={onWall ? first.icon : 'home'} />
        <h2>{onWall ? first.title : t('nav.home')}</h2>
        {onWall && <MoreLink section={first} />}
      </div>
      {onWall && (
        <ul className={styles.wall} aria-label={first.title}>
          {first.items.slice(0, wallSize).map(({ movie, when, what }) => (
            <li key={movie.mediaId}>
              <Link to={`/movies/${movie.mediaId}`} className={styles.poster}>
                <Cover url={movie.coverUrl} />
                <span className={styles.caption}>
                  <b>{movie.title}</b>
                  <span className={styles.year}>
                    {movie.year} <TileRatings movie={movie} />
                  </span>
                  <Arrival when={when} what={what} />
                  <QualityStrip movie={movie} />
                </span>
              </Link>
            </li>
          ))}
        </ul>
      )}
      {notice}
      {(onWall ? rest : sections).map((section) => (
        <Band key={section.id} section={section} />
      ))}
      {source}
    </>
  )
}

function Band({ section }: { section: HomeSection }) {
  return (
    <section className={styles.band} aria-label={section.title}>
      <Icon name={section.icon} />
      <Heading level={3} text={section.title}>
        <MoreLink section={section} />
      </Heading>
      {section.hint && <p>{section.hint}</p>}
      <Row label={section.title}>
        {section.items.map(({ movie, when, what }) => (
          <li key={movie.mediaId}>
            <MovieCard movie={movie} when={when} what={what} plain />
          </li>
        ))}
      </Row>
    </section>
  )
}
