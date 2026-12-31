import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { useLoad } from '../useAction'
import { otherLine, type WorkPage } from '../works'
import { Heading } from './Heading'
import { PartCover, PartLink, PartText } from './CollectionPart'
import styles from './OtherAdaptations.module.css'
import { Row } from './Row'
import { WorkIcon } from './WorkCard'

/** Inne wersje tej samej historii. Gdy portal żadnej nie zna, nie ma tu nic. */
export function OtherAdaptations({ mediaId }: { mediaId: string }) {
  const { t, i18n } = useTranslation()
  const { data } = useLoad<{ works: WorkPage[] }>(`/api/movies/${mediaId}/adaptations?lang=${i18n.language}`)
  return data?.works.map((work) => {
    const line = otherLine(t, work)
    return (
      <section key={work.workId} className={styles.section} aria-label={`${t('works.others')}. ${line}`}>
        <Heading level={3} text={t('works.others')} label={t('works.beta')} />
        <p className={styles.line}>
          <WorkIcon kind={work.kind} />
          <span>
            {line}. <Link to={`/works/${work.workId}`}>{t('works.all', { count: work.total })}</Link>
          </span>
        </p>
        <Row label={line}>
          {work.parts.map((part) => (
            <li key={part.itemId} className={styles.part}>
              <PartLink part={part} className={styles.link}>
                <PartCover part={part} number={0} />
                <PartText part={part} />
              </PartLink>
            </li>
          ))}
        </Row>
      </section>
    )
  })
}
