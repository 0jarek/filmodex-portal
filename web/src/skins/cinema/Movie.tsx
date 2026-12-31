import { Cover } from '../../components/Cover'
import type { MovieView } from '..'
import { Hero } from './Hero'

export function Movie({ coverUrl, heading, line, save, rate, overview, where, facts }: MovieView) {
  return (
    <Hero coverUrl={coverUrl} cover={<Cover url={coverUrl} />}>
      {heading}
      {line}
      {overview}
      {save}
      {rate}
      {where}
      {facts}
    </Hero>
  )
}
