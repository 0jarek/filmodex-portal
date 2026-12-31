import { readyAvatars, useAvatar, type AvatarPicture } from '../avatars'
import styles from './Avatar.module.css'

interface Props {
  name: string
  picture?: AvatarPicture | null
  size?: 'normal' | 'medium' | 'large'
}

/** Okrągły obrazek osoby. Czytnik ekranu go pomija, bo nazwa jest zawsze obok. */
export function Avatar({ name, picture, size = 'normal' }: Props) {
  const shapes = picture?.ready ? readyAvatars[picture.ready] : undefined
  return (
    <span aria-hidden="true" className={`${styles.avatar} ${styles[size]} ${shapes ? styles.ready : ''}`}>
      {picture?.image ? (
        <img src={picture.image} alt="" />
      ) : shapes ? (
        <svg viewBox="0 0 32 32" fill="currentColor" fillRule="evenodd">
          {shapes.map((shape) => (
            <path key={shape} d={shape} />
          ))}
        </svg>
      ) : (
        <span data-letter={(Array.from(name.trim())[0] ?? '?').toUpperCase()} />
      )}
    </span>
  )
}

/** Obrazek innej osoby. Czy wolno go zobaczyć, decyduje serwer. */
export function PersonAvatar({ person, name }: { person: string | null | undefined; name: string }) {
  return <Avatar name={name} picture={useAvatar(person)} />
}

/** Kilka obrazków przed zdaniem, które wymienia te osoby z nazwy. */
export function Faces({ people }: { people: { id: string; name: string }[] }) {
  const most = 6
  return (
    <span className={styles.faces}>
      {people.slice(0, most).map(({ id, name }) => (
        <PersonAvatar key={id} person={id} name={name} />
      ))}
    </span>
  )
}
