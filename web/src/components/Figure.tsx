import styles from './Figure.module.css'

/** Null albo brak: TMDB nie podaje płci albo jest inna, więc rysunek jest neutralny. */
export type FigureKind = 'female' | 'male' | null

const drawings = {
  female: {
    hair: 'M20 6.5c-7.600 0-11 5.400-11 12.500 0 6.500-.8 10.500-3 13.500 4 2.500 9 3 14 3s10-.5 14-3c-2.200-3-3-7-3-13.500 0-7.100-3.400-12.500-11-12.500Z',
    body: 'M16.500 26h7v6c0 1.500 1 2.300 2.500 2.800C32.500 36.800 36 41 36 50H4c0-9 3.500-13.200 10-15.200 1.500-.5 2.500-1.300 2.500-2.800Z',
    face: 'M20 11c4.400 0 6.500 3.400 6.500 8 0 5-2.900 9.500-6.500 9.500S13.500 24 13.500 19c0-4.600 2.100-8 6.500-8Z',
  },
  male: {
    hair: 'M20 6c-6.500 0-9.500 4.300-9 10.500l1 4.500h16l1-4.500C29.500 10.300 26.500 6 20 6Z',
    body: 'M15.500 26h9v5.500c0 1.400.8 2.200 2.300 2.600C34.500 36 39 40.500 39 50H1c0-9.500 4.500-14 12.200-15.900 1.500-.4 2.300-1.200 2.300-2.600Z',
    face: 'M12.500 16c3 .3 9-.7 11-3 .8 1.700 2.500 2.700 4 3v3.500c0 5.500-3.200 10-7.500 10s-7.500-4.500-7.500-10Z',
  },
  neutral: { hair: '', body: 'M20 32c10.500 0 16.500 6.500 17 18H3c.5-11.500 6.500-18 17-18Z', face: 'M20 9c5.200 0 8.500 4 8.500 9.500S25.200 28.500 20 28.500 11.500 24 11.500 18.500 14.800 9 20 9Z' },
}

/** Własny rysunek zamiast zdjęcia. Kolory bierze ze skórki. */
export function Figure({ kind }: { kind?: FigureKind }) {
  const { hair, body, face } = drawings[kind ?? 'neutral']
  return (
    <svg viewBox="0 0 40 50" preserveAspectRatio="xMidYMax slice" aria-hidden="true" className={styles.figure}>
      {hair && <path d={hair} className={styles.hair} />}
      <path d={body} />
      <path d={face} className={styles.skin} />
    </svg>
  )
}
