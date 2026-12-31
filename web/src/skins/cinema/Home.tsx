import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { AskTitle } from '../../components/AskTitle'
import { Cover } from '../../components/Cover'
import { Heading } from '../../components/Heading'
import { Icon } from '../../components/Icon'
import { MoreLink } from '../../components/MoreLink'
import { Arrival, MovieCard, TileRatings, type BestCopy } from '../../components/MovieCard'
import { MovieLine, type MovieDetails } from '../../components/MovieLine'
import { QualityStrip } from '../../components/Quality'
import { Row } from '../../components/Row'
import { WatchButton } from '../../components/WatchButton'
import { withoutFeatured, type HomeItem, type HomeView } from '../../home'
import { Hero } from './Hero'
import styles from './Home.module.css'
import { Seats } from './Seats'

/** Seans: wielki ekran z wyróżnionym tytułem nad widownią, pod nim wiersze okładek, a własna lista jako bilety. */
export function Home({ featured, featuredBest, featuredWhen, sections, notice, source, onChanged }: HomeView) {
  return (
    <>
      {featured && <Screen movie={featured} best={featuredBest} when={featuredWhen} onChanged={onChanged} />}
      {notice}
      {withoutFeatured({ featured, sections }).map((section) => (
        <section key={section.id} className={styles.section} aria-label={section.title}>
          <Heading level={3} text={section.title}>
            <MoreLink section={section} />
          </Heading>
          {section.hint && <p className={styles.hint}>{section.hint}</p>}
          {section.id === 'watchlist' ? (
            <ul className={styles.tickets}>
              {section.items.map((item) => (
                <Ticket key={item.movie.mediaId} {...item} />
              ))}
            </ul>
          ) : (
            <Row label={section.title}>
              {section.items.map(({ movie, when, what }) => (
                <li key={movie.mediaId}>
                  <MovieCard movie={movie} when={when} what={what} plain />
                </li>
              ))}
            </Row>
          )}
        </section>
      ))}
      {source}
    </>
  )
}

function Screen({ movie, best, when, onChanged }: { movie: MovieDetails; best: BestCopy | null; when: string | null; onChanged: () => Promise<void> }) {
  const { t } = useTranslation()
  const link = `/movies/${movie.mediaId}`
  return (
    <div className={styles.screen}>
      <Hero
        coverUrl={movie.coverUrl}
        cover={
          <Link to={link} aria-label={movie.title}>
            <Cover url={movie.coverUrl} />
          </Link>
        }
      >
        {when && (
          <p className={styles.fresh}>
            <Icon name={movie.type} /> {t('home.fresh')} · {t('home.added', { when })}
          </p>
        )}
        <h2>
          <Link to={link} className={styles.title}>
            {movie.title}
          </Link>
        </h2>
        <MovieLine movie={movie} />
        <p className={styles.overview} lang={movie.detailsLanguage ?? undefined}>
          {movie.overview}
        </p>
        <div>
          <WatchButton main mediaId={movie.mediaId} title={movie.title} saved={movie.saved} onChanged={onChanged} />
        </div>
        <QualityStrip
          movie={{
            best,
            serverCount: movie.servers.length,
            onVod: movie.vod.status === 'available',
            isAnnouncement: movie.isAnnouncement,
            isHidden: false,
          }}
        />
      </Hero>
      <Seats />
    </div>
  )
}

function Ticket({ movie, when }: HomeItem) {
  return (
    <li>
      <Link to={`/movies/${movie.mediaId}`} className={styles.ticket}>
        <Cover url={movie.coverUrl} />
        <span className={styles.stub}>
          <b>{movie.title}</b>
          <span>{movie.year}</span>
          <span>
            <TileRatings movie={movie} />
          </span>
          <Arrival when={when} />
          <QualityStrip movie={movie} />
        </span>
      </Link>
      <AskTitle mediaId={movie.mediaId} title={movie.title} state={movie} />
    </li>
  )
}
