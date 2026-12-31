import { useState } from 'react'
import styles from './ServiceLogo.module.css'

export interface Service {
  name: string
  logoUrl: string | null
}

/** Kilka logotypów w jednym wierszu. */
export function ServiceLogos({ label, services }: { label: string; services: Service[] }) {
  return (
    <ul aria-label={label} className={styles.logos}>
      {services.map((service) => (
        <li key={service.name}>
          <ServiceLogo {...service} />
        </li>
      ))}
    </ul>
  )
}

/** Samo logo, a nazwa w podpowiedzi i dla czytnika ekranu. Bez logo albo po błędzie zostaje nazwa tekstem. */
export function ServiceLogo({ name, logoUrl }: Service) {
  const [failed, setFailed] = useState<string>()
  if (!logoUrl || failed === logoUrl) return name
  return <img className={styles.logo} src={logoUrl} alt={name} title={name} onError={() => setFailed(logoUrl)} />
}
