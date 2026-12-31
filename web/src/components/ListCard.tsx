import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { listPath, type ListHead } from '../lists'
import { PersonAvatar } from './Avatar'
import { Badge } from './Badge'
import { Cover } from './Cover'
import styles from './ListCard.module.css'

/** Nazwa listy albo zdanie w jej miejsce, gdy ukrył ją moderator. */
export function useListName() {
  const { t } = useTranslation()
  return (list: ListHead) => list.name ?? t('lists.noName')
}

/** Lista na liście list: okładki, nazwa, ile ma tytułów i kto ją widzi albo kto ją ułożył. */
export function ListCard({ list, children }: { list: ListHead; children?: ReactNode }) {
  const { t } = useTranslation()
  const nameOf = useListName()
  return (
    <li className={styles.card}>
      <Link to={listPath(list.listId)} className={styles.link}>
        <span className={styles.covers}>
          {Array.from({ length: 4 }, (_, index) => (
            <Cover key={index} url={list.covers[index] ?? null} />
          ))}
        </span>
        <b>{nameOf(list)}</b>
      </Link>
      <p>
        {t('catalog.count', { count: list.titles })}
        {list.saves > 0 && ` · ${t('lists.saves', { count: list.saves })}`}
      </p>
      {list.isMine ? (
        <p>
          <Badge tone={list.visibility === 'me' ? 'neutral' : 'current'}>{t(`lists.seenBy.${list.visibility}`)}</Badge>
          {list.hidden && <Badge tone="danger">{t(`lists.hidden.${list.hidden.what}`)}</Badge>}
        </p>
      ) : (
        <p className={styles.author}>
          <PersonAvatar person={list.author.personId} name={list.author.name} /> {list.author.name || t('together.noName')}
        </p>
      )}
      {children}
    </li>
  )
}

export function ListCards({ lists, children }: { lists: ListHead[]; children?: (list: ListHead) => ReactNode }) {
  return (
    <ul className={styles.cards}>
      {lists.map((list) => (
        <ListCard key={list.listId} list={list}>
          {children?.(list)}
        </ListCard>
      ))}
    </ul>
  )
}
