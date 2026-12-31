import styles from './Scene.module.css'

/** Widownia: rząd foteli widziany od tyłu, powtarzany na całą szerokość. */
export function Seats() {
  return (
    <svg className={styles.seats} aria-hidden="true">
      <defs>
        <pattern id="seats" width="84" height="64" patternUnits="userSpaceOnUse">
          <path d="M0 64V44c0-8 8-10 10-4V18C10 6 20 2 42 2s32 4 32 16v22c2-6 10-4 10 4v20Z" />
        </pattern>
      </defs>
      <rect width="100%" height="64" fill="url(#seats)" />
    </svg>
  )
}
