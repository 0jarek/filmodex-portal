import type { ReactNode } from 'react'
import { PersonAvatar } from './Avatar'
import { Badge } from './Badge'
import styles from './Heading.module.css'

/** person dodaje przed nazwą obrazek tej osoby, a icon inny obrazek, np. serwera. label to krótkie oznaczenie zaraz za nazwą, np. „beta”. Nagłówek z elementami po prawej, np. przyciskami albo stanem. Na wąskim ekranie się zawija. */
export function Heading({ level, text, person, icon, label, children }: { level: 2 | 3 | 4; text: string; person?: string; icon?: ReactNode; label?: string; children?: ReactNode }) {
  const Tag = `h${level}` as const
  return (
    <div className={styles.heading}>
      {person ? (
        <span className={styles.person}>
          <PersonAvatar person={person} name={text} />
          <Tag>{text}</Tag>
        </span>
      ) : label ? (
        <span className={styles.labelled}>
          <Tag>{text}</Tag>
          <Badge>{label}</Badge>
        </span>
      ) : (
        <Tag>
          {icon}
          {text}
        </Tag>
      )}
      {children}
    </div>
  )
}
