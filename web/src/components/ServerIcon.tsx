import { findServer, serverIcons, useServer, useServers, type ServerPicture } from '../servers'
import styles from './ServerIcon.module.css'

type Picture = Pick<ServerPicture, 'icon' | 'color' | 'image'>

/** Sam obrazek. Czytnik ekranu go pomija, bo nazwa jest zawsze obok. */
export function ServerPictureView({ picture, large }: { picture: Picture; large?: boolean }) {
  return (
    <span aria-hidden="true" className={large ? `${styles.icon} ${styles.large}` : styles.icon} style={{ background: `var(--server-${picture.color}, var(--server-gray))` }}>
      {picture.image ? (
        <img src={picture.image} alt="" />
      ) : (
        <svg viewBox="0 0 32 32" fill="currentColor" fillRule="evenodd">
          {(serverIcons[picture.icon] ?? serverIcons.tower).map((shape) => (
            <path key={shape} d={shape} />
          ))}
        </svg>
      )}
    </span>
  )
}

/** Ikona serwera, którego nazwa jest obok. server to numer albo nazwa. Bez prawa do niej nie ma nic. */
export function ServerIcon({ server, large }: { server: string | null | undefined; large?: boolean }) {
  const picture = useServer(server)
  return (
    picture && (
      <>
        <ServerPictureView picture={picture} large={large} />
        {!large && '\u00a0'}
      </>
    )
  )
}

/** Ikona i nazwa. Bez id szuka po nazwie. */
export function ServerName({ id, name }: { id?: string | null; name: string }) {
  const picture = useServer(id ?? name)
  if (!picture) return name
  return (
    <span className={styles.named}>
      <ServerPictureView picture={picture} />
      <span>{name}</span>
    </span>
  )
}

/** Ikony przed zdaniem, które wymienia te serwery z nazwy. */
export function ServerIcons({ servers }: { servers: string[] }) {
  useServer(servers[0])
  const known = useServers().servers
  const pictures = new Set(servers.flatMap((server) => findServer(known, server) ?? []))
  if (pictures.size === 0) return null
  return (
    <>
      <span className={styles.icons}>
        {[...pictures].map((picture) => (
          <ServerPictureView key={picture.instanceId} picture={picture} />
        ))}
      </span>{' '}
    </>
  )
}

const most = 4

/** Pozostałe serwery na kafelku: ikony zamiast nazw. Nazwy ma czytnik ekranu, a widać je po najechaniu i po przejściu klawiaturą na kafelek. */
export function OtherServers({ ids }: { ids: string[] }) {
  const { servers } = useServers()
  const known = servers.filter((server) => ids.includes(server.instanceId))
  if (known.length === 0) return null
  return (
    <>
      <span className={styles.icons} aria-hidden="true">
        {known.slice(0, most).map((server) => (
          <ServerPictureView key={server.instanceId} picture={server} />
        ))}
      </span>
      <span className={styles.names}>{known.map((server) => server.name).join(', ')}</span>
    </>
  )
}
