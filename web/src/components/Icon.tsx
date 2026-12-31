import styles from './Icon.module.css'

/** Jeden zestaw ikon dla całego portalu: siatka 24, linia tej samej grubości, bez wypełnień. */
const paths = {
  home: 'M4 11 12 4l8 7M6 9.500V20h12V9.500M10 20v-6h4v6',
  movie: 'M4 5h16v14H4ZM8 5v14M16 5v14M4 9.700h4M4 14.300h4M16 9.700h4M16 14.300h4',
  series: 'M4 8h16v11H4ZM8.500 3.500 12 8l3.500-4.500M16.500 11.500v.1M16.500 15v.1',
  collection: 'M3.500 7.500h11V20h-11ZM7 7V4h13.500v12.500H15',
  suggestion: 'M12 3.500 14.200 9.800 20.500 12 14.200 14.200 12 20.500 9.800 14.200 3.500 12 9.800 9.800Z',
  ranking: 'M3 20h18M4.500 20v-6h5M9.500 20V5h5v15M14.500 10.500h5V20',
  bookmark: 'M6.500 4h11v16L12 15.800 6.500 20Z',
  book: 'M12 6.500C9.500 4.700 6.500 4.300 3.500 4.500V18c3-.2 6 .2 8.500 2 2.500-1.800 5.500-2.200 8.500-2V4.500c-3-.2-6 .2-8.500 2ZM12 6.500V20',
  announcement: 'M4 6h16v14H4ZM4 10.500h16M8.500 3.500V8M15.500 3.500V8',
  elsewhere: 'M12 3.500a8.500 8.500 0 1 0 0 17 8.500 8.500 0 0 0 0-17ZM3.500 12h17M12 3.500c5 5 5 12 0 17M12 3.500c-5 5-5 12 0 17',
  heart: 'M12 20C6 15.500 3.500 12.300 3.500 9A4.400 4.400 0 0 1 12 7.200 4.400 4.400 0 0 1 20.500 9c0 3.300-2.500 6.500-8.500 11Z',
  eye: 'M2.500 12c4.500-8 14.500-8 19 0-4.500 8-14.500 8-19 0ZM12 9.500a2.500 2.500 0 1 0 0 5 2.500 2.500 0 0 0 0-5Z',
  previous: 'm14.500 5-7 7 7 7',
  next: 'm9.500 5 7 7-7 7',
  good: 'm5 12.500 4.500 4.500L19 7.500',
  bad: 'M12 4 21 19.500H3ZM12 10v4.500M12 17v.1',
  gate: 'M8 4h12v16H8M3.500 12H14M10.500 8.500 14 12l-3.500 3.500',
  gear: 'M4 7h9M17 7h3M4 17h3M11 17h9M15 4.500v5M9 14.500v5',
  people: 'M9 11.500a3.500 3.500 0 1 0 0-7 3.500 3.500 0 0 0 0 7ZM3 20c0-7 12-7 12 0M16 5a3.300 3.300 0 0 1 0 6.200M17.500 14.500c2.300.6 3.500 2.600 3.500 5.500',
  server: 'M4 4.500h16v6H4ZM4 13.500h16v6H4ZM7.500 7.500v.1M7.500 16.500v.1',
  history: 'M4.500 5v5h5M4.800 10a8 8 0 1 1-.6 4M12 8v4.500l3 2',
  bell: 'M6 16.500V11a6 6 0 0 1 12 0v5.500l1.500 1.500h-15ZM10 20.500c1 .8 3 .8 4 0M12 5V3.500',
  request: 'M4 5h16v11h-8l-4.500 4v-4H4ZM12 7.800v5.400M9.300 10.500h5.400',
  letter: 'M3.500 5.500h17v13h-17ZM3.500 7l8.500 6 8.500-6',
  tidy: 'M4 6.500l1.500 1.500L8.500 5M12 6.500h8M4 13.500l1.500 1.500 3-3M12 13.500h8M4 19.500h4M12 19.500h5',
  moderation: 'M4 5h16v14H4ZM8 12.300l2.700 2.700L16 9.500',
} as const

export type IconName = keyof typeof paths

export function Icon({ name }: { name: IconName }) {
  return (
    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true" className={styles.icon}>
      <path d={paths[name]} />
    </svg>
  )
}
