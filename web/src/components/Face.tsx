import { useTranslation } from 'react-i18next'
import styles from './Face.module.css'

/** Dymek ocen społeczności z miną. Usta przechodzą płynnie od podkówki do szerokiego uśmiechu. */
export function Face({ value }: { value: number }) {
  const bend = (value - 5.4) * 0.72
  const corner = 13.2 - bend * 0.32
  const open = value === 10 ? 5.4 : 4.3
  return (
    <svg viewBox="0 0 24 24" aria-hidden="true" className={styles.face}>
      <path d="M12 2a9 8.5 0 0 1 0 17c-1 0-2-.1-2.900-.4L4 22l1.200-5A8.500 8.500 0 0 1 12 2Z" />
      {value >= 9 ? (
        <>
          <path className={styles.line} d="M7.3 9.300q1.200-1.900 2.400 0M14.300 9.300q1.200-1.900 2.400 0" />
          <path className={styles.ink} d={`M7.600 11.6h8.800q-.4 ${open} -4.400 ${open}t-4.400-${open}Z`} />
        </>
      ) : (
        <>
          <circle className={styles.ink} cx="8.900" cy="8.800" r="1.150" />
          <circle className={styles.ink} cx="15.100" cy="8.800" r="1.150" />
          {value <= 3 && <path className={styles.line} d={value === 1 ? 'M7 6.200l3.200 1.300M17 6.200l-3.200 1.300' : 'M7.200 6.700l2.700.7M16.800 6.700l-2.700.7'} />}
          <path className={styles.line} d={`M8 ${corner.toFixed(2)}Q12 ${(corner + bend * 1.5).toFixed(2)} 16 ${corner.toFixed(2)}`} />
        </>
      )}
    </svg>
  )
}

/** Własna ocena na kafelku, bez możliwości zmiany. Od oceny społeczności różni się miną i podpisem. */
export function OwnRating({ value }: { value: number | null | undefined }) {
  const { t } = useTranslation()
  if (!value) return null
  return (
    <span className={styles.own}>
      <Face value={value} />
      <b>{value}</b> <small>{t('rate.own')}</small>
    </span>
  )
}
