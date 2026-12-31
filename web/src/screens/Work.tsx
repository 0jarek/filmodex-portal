import { useTranslation } from 'react-i18next'
import { Link, useParams } from 'react-router'
import { Progress } from '../components/Progress'
import { WorkIcon } from '../components/WorkCard'
import { WorkEditor } from '../components/WorkEditor'
import { useLoad } from '../useAction'
import { useSkin } from '../useSkin'
import { workLine, type WorkPage } from '../works'

/** Wszystkie filmy i seriale na podstawie jednego dzieła, od najnowszego. */
export function Work({ canModerate }: { canModerate: boolean }) {
  const { t, i18n } = useTranslation()
  const { Collection: View } = useSkin()
  const { workId } = useParams()
  const { data, reload, alert } = useLoad<WorkPage>(`/api/works/${workId}?lang=${i18n.language}`)
  const editor = canModerate && <WorkEditor key={workId} workId={Number(workId)} onChanged={() => reload().catch(() => undefined)} />
  // Kolekcję ukrytą albo z jednym tytułem moderator nadal może poprawić.
  if (!data) return alert ? <>{alert}{editor}</> : null
  return (
    <>
      <View
        name={data.title}
        covers={[...new Set(data.parts.map((part) => part.movie?.coverUrl ?? null))].filter((url) => url !== null)}
        progress={
          <>
            <p>
              <WorkIcon kind={data.kind} /> {workLine(t, data)}
            </p>
            <Progress label={t('collections.owned')} done={data.owned} total={data.total} />
          </>
        }
        back={<Link to="/works">{t('works.allWorks')}</Link>}
        parts={data.parts}
      />
      {editor}
    </>
  )
}
