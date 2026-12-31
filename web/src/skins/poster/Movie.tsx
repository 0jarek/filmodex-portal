import { Cover } from '../../components/Cover'
import type { MovieView } from '..'
import styles from './Movie.module.css'

export function Movie({ coverUrl, heading, line, save, rate, overview, where, facts }: MovieView) {
  return (
    <div className={styles.screen}>
      <div className={styles.picture}>
        <Cover url={coverUrl} />
      </div>
      <div className={styles.text}>
        {heading}
        {line}
        {save}
        {overview}
        {rate}
        {where}
        {facts}
      </div>
    </div>
  )
}
