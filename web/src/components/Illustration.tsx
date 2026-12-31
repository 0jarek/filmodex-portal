import styles from './Illustration.module.css'

/** Własne ilustracje. Biorą kolory ze skórki: linia to kolor tekstu, a wypełnienia to akcent i tło okładki. */
const pictures = {
  // Pusta szuflada kartoteki.
  empty: (
    <>
      <path className={styles.soft} d="M30 40h140v88H30Z" />
      <path d="M30 40h140v88H30ZM30 40l14-18h112l14 18" />
      <path className={styles.accent} d="M62 40V18h34l8 8h34v14Z" />
      <path d="M62 40V18h34l8 8h34v14" />
      <path d="M50 58h100v52H50ZM84 78h32v14H84Z" />
      <path strokeDasharray="4 7" d="M12 128h176" />
    </>
  ),
  // Ekran z odłączoną wtyczką.
  noServer: (
    <>
      <path className={styles.soft} d="M24 24h96v66H24Z" />
      <path d="M24 24h96v66H24ZM58 90v16M86 90v16M44 106h56" />
      <path className={styles.accent} d="m62 44 24 13-24 13Z" />
      <path d="m62 44 24 13-24 13ZM120 60h14c12 0 12 52 0 52h-8" />
      <path className={styles.accent} d="M104 122h22v-20h-22Z" />
      <path d="M126 102h-22v20h22ZM104 107h-9M104 117h-9M176 98v28h-18c-16 0-16-28 0-28ZM176 112h12M138 90l6-8M150 88l1-10" />
    </>
  ),
  // Lupa nad pustą klatką filmu.
  nothing: (
    <>
      <path className={styles.soft} d="M20 38h160v74H20Z" />
      <path d="M20 38h160v74H20ZM20 54h160M20 96h160M36 38v16M56 38v16M76 38v16M96 38v16M116 38v16M136 38v16M156 38v16M36 96v16M56 96v16M76 96v16M96 96v16M116 96v16M136 96v16M156 96v16" />
      <circle className={styles.accent} cx="104" cy="72" r="25" />
      <path d="M129 72a25 25 0 1 1-50 0 25 25 0 0 1 50 0ZM122 90l24 28" />
    </>
  ),
  // Zerwana taśma filmowa.
  lost: (
    <>
      <path className={styles.soft} d="M12 46h66l10 14-14 12 12 14-10 14H12Z" />
      <path className={styles.soft} d="M188 38h-64l-8 14 12 12-14 14 10 14h64Z" />
      <path d="M78 46H12v54h64l10-14-12-14 14-12ZM12 58h72M12 88h72M26 46v12M44 46v12M62 46v12M26 88v12M44 88v12M62 88v12M124 38h64v54h-64l-10-14 14-14-12-12ZM120 50h68M118 80h70M138 38v12M156 38v12M174 38v12M138 80v12M156 80v12M174 80v12" />
      <path className={styles.accent} d="M94 24l6 14 6-14ZM92 122l7-14 7 14Z" />
      <path d="M94 24l6 14 6-14M92 122l7-14 7 14" />
    </>
  ),
}

export type Picture = keyof typeof pictures

export function Illustration({ name }: { name: Picture }) {
  return (
    <svg viewBox="0 0 200 140" fill="none" stroke="currentColor" strokeWidth="3" strokeLinejoin="round" strokeLinecap="round" aria-hidden="true" className={styles.picture}>
      {pictures[name]}
    </svg>
  )
}
