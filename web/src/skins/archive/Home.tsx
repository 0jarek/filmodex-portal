import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { AskTitle } from '../../components/AskTitle'
import { Cover } from '../../components/Cover'
import { Heading } from '../../components/Heading'
import { Icon } from '../../components/Icon'
import { MoreLink } from '../../components/MoreLink'
import { KindAndYear, TileRatings } from '../../components/MovieCard'
import { MovieLine } from '../../components/MovieLine'
import { QualityStrip } from '../../components/Quality'
import { WatchButton } from '../../components/WatchButton'
import { withoutFeatured, type HomeItem, type HomeSection, type HomeView } from '../../home'
import styles from './Home.module.css'

const drawerSize = 8

/** Kartoteka: wyróżniona karta z pieczątką, a pod nią szuflady z zakładkami i wpisami w kolejności przybycia. */
export function Home({ featured, featuredWhen, sections, notice, source, onChanged }: HomeView) {
  const { t } = useTranslation()
  return (
    <div className={styles.desk}>
      {featured && (
        <div className={styles.card}>
          <Link to={`/movies/${featured.mediaId}`} aria-label={featured.title} className={styles.photo}>
            <Cover url={featured.coverUrl} />
          </Link>
          <div className={styles.record}>
            <h2>
              <Link to={`/movies/${featured.mediaId}`}>{featured.title}</Link>
            </h2>
            <MovieLine movie={featured} />
            <p className={styles.overview} lang={featured.detailsLanguage ?? undefined}>
              {featured.overview}
            </p>
            <div>
              <WatchButton main mediaId={featured.mediaId} title={featured.title} saved={featured.saved} onChanged={onChanged} />
            </div>
          </div>
          {featuredWhen && (
            <p className={styles.stamp}>
              <b>{t('home.fresh')}</b>
              {featuredWhen}
            </p>
          )}
        </div>
      )}
      {notice}
      <div className={styles.drawers}>
        {withoutFeatured({ featured, sections }).map((section) => (
          <Drawer key={section.id} section={section} />
        ))}
      </div>
      {source}
    </div>
  )
}

function Drawer({ section }: { section: HomeSection }) {
  return (
    <section className={styles.drawer} aria-label={section.title}>
      <div className={styles.tab}>
        <Icon name={section.icon} />
        <Heading level={3} text={section.title} />
      </div>
      <div className={styles.inside}>
        {section.hint && <p className={styles.hint}>{section.hint}</p>}
        <ul>
          {section.items.slice(0, section.more ? drawerSize : undefined).map((item) => (
            <Entry key={item.movie.mediaId} {...item} />
          ))}
        </ul>
        <MoreLink section={section} />
      </div>
    </section>
  )
}

function Entry({ movie, when, what }: HomeItem) {
  return (
    <li>
      <Link to={`/movies/${movie.mediaId}`} className={styles.entry}>
        <Cover url={movie.coverUrl} />
        <span className={styles.titles}>
          {when && <small>{when}</small>}
          <b>{movie.title}</b>
          <span>{what ?? <KindAndYear movie={movie} />}</span>
          <span className={styles.ratings}>
            <TileRatings movie={movie} />
          </span>
        </span>
        <QualityStrip movie={movie} />
      </Link>
      <AskTitle mediaId={movie.mediaId} title={movie.title} state={movie} />
    </li>
  )
}
