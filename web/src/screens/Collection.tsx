import { useTranslation } from 'react-i18next'
import { Link, useParams } from 'react-router'
import type { Part } from '../components/CollectionPart'
import { Actions } from '../components/Actions'
import { Progress } from '../components/Progress'
import { TrackButton } from '../components/TrackEditor'
import { useLoad } from '../useAction'
import { useRefill } from '../useRefill'
import { useSkin } from '../useSkin'

interface CollectionPage {
  name: string
  owned: number
  total: number
  watched: number
  ready: boolean
  waiting: boolean
  parts: Part[]
}

/** Wszystkie części kolekcji w kolejności premier. */
export function Collection() {
  const { t, i18n } = useTranslation()
  const { Collection: View } = useSkin()
  const { collectionId } = useParams()
  const { data, reload, alert } = useLoad<CollectionPage>(`/api/collections/${collectionId}?lang=${i18n.language}`)
  useRefill(!!data?.waiting, reload)
  if (!data) return alert || null
  const announced = data.parts.filter((part) => part.state === 'announced').length
  return (
    <View
      name={data.name}
      covers={[...new Set(data.parts.map((part) => part.movie?.coverUrl ?? null))].filter((url) => url !== null)}
      progress={
        <>
          {data.ready && <Progress label={t('collections.owned')} done={data.owned} total={data.total} />}
          {data.ready && <Progress label={t('collections.seen')} done={data.watched} total={Math.max(data.total, data.watched)} />}
          {announced > 0 && <p>{t('collections.announced', { count: announced })}</p>}
          <p role="status">{data.waiting ? t('collections.waiting') : ''}</p>
          {!data.ready && !data.waiting && <p>{t('collections.later')}</p>}
          <Actions>
            <TrackButton key={collectionId} target={{ collectionId: Number(collectionId) }} type="movie" title={data.name} />
          </Actions>
        </>
      }
      back={<Link to="/collections">{t('collections.all')}</Link>}
      parts={data.parts}
    />
  )
}
