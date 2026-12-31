import { useEffect, useId, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import type { Community } from '../mine'
import { useHush, useMyRating, useScale } from '../useMyRating'
import { Face } from './Face'
import styles from './MyRating.module.css'
import { Rating } from './Rating'

const ten = Array.from({ length: 10 }, (_, index) => index + 1)

interface Props {
  mediaId: string
  title: string
  /** Ocena przy wczytaniu. Potem pilnuje jej ten blok. */
  initial: number | null
  community?: Community | null
  /** Niższa postać na listę: bez nagłówka, oceny społeczności i uwagi. */
  low?: boolean
  /** Tytuł został przed chwilą oznaczony jako obejrzany, więc pytamy o wrażenia. */
  asking?: boolean
  onSkip?: () => void
  onSaved?: () => Promise<void>
}

/** Moja ocena 1-10 jako taśma filmowa: kadry zapalają się do wybranego miejsca, a nad nimi idzie dymek z miną. */
export function MyRating({ mediaId, title, initial, community, low, asking, onSkip, onSaved }: Props) {
  const { t, i18n } = useTranslation()
  const id = useId()
  const block = useRef<HTMLElement>(null)
  const scale = useRef<HTMLSpanElement>(null)
  const { value, said, save, undo, hush } = useMyRating(initial, (next) => api('PUT', '/api/ratings', { mediaId, value: next }), onSaved)
  const stay = useHush(said, hush)
  const word = (rating: number) => t(`rate.words.${rating}`)
  const { props, shown, by } = useScale(value, (next) => void save(next), (now) => (now ? t('rate.spoken', { value: now, word: word(now).toLocaleLowerCase(i18n.language) }) : t('rate.none')))
  const question = asking && value === null

  // Przycisk „Obejrzane” właśnie zniknął, więc fokus przechodzi do pytania.
  useEffect(() => {
    if (!question) return
    block.current?.scrollIntoView?.({ block: 'nearest' })
    scale.current?.focus({ preventScroll: true })
  }, [question])

  // Kliknięty przycisk znika, a fokus nie może zginąć razem z nim.
  const button = (text: string, action: () => void, keep = {}) => (
    <button
      type="button"
      aria-label={`${text}: ${title}`}
      onClick={() => {
        action()
        scale.current?.focus({ preventScroll: true })
      }}
      {...keep}
    >
      {text}
    </button>
  )
  const strip = (
    <span {...props} ref={scale} className={styles.scale} aria-label={question ? t('rate.question') : low ? `${t('rate.title')}: ${title}` : t('rate.title')}>
      <span className={styles.strip} aria-hidden="true">
        {ten.map((frame) => (
          <span key={frame} data-on={frame <= (shown ?? 0) || undefined} data-here={frame === shown || undefined}>
            {frame}
          </span>
        ))}
      </span>
    </span>
  )
  const message = said === 'failed' ? `⚠ ${t('rate.failed')}` : said ? t(`rate.${said}`) : by === 'keys' ? t('rate.keys') : ''
  const canUndo = said === 'saved' || said === 'removed'
  const buttons = (
    <>
      {canUndo && button(t('rate.undo'), () => void undo(), stay)}
      {value !== null && !(low && canUndo) && button(t('rate.remove'), () => void save(null))}
      {question && button(t('rate.skip'), () => onSkip?.())}
    </>
  )

  if (low)
    return (
      <div role="group" aria-label={`${t('rate.title')}: ${title}`} className={styles.low} data-said={said === 'failed' || by === 'keys' ? 'below' : undefined}>
        <span className={styles.line} aria-hidden="true">
          {shown ? (
            <>
              <Face value={shown} />
              <b>{shown}</b> {word(shown)}
            </>
          ) : (
            t('rate.invite')
          )}
        </span>
        <span role="status" className={said === 'failed' ? styles.failed : styles.note}>
          {message}
        </span>
        {buttons}
        {strip}
      </div>
    )

  return (
    <section ref={block} className={styles.block} aria-labelledby={id} data-asking={question || undefined}>
      <div className={styles.top}>
        <h3 id={id}>{t('rate.title')}</h3>
        <Rating rating={community && { ...community, source: 'community' }} brief />
      </div>
      <div className={styles.stage} aria-hidden="true" data-value={shown ?? undefined} data-touching={by === 'touch' || undefined}>
        {shown ? (
          <>
            <span className={styles.read}>
              <b key={`${value} ${said}`} className={said === 'saved' ? styles.pop : undefined}>
                {shown}
              </b>
              <span>{word(shown)}</span>
            </span>
            <span className={styles.walker}>
              <Face value={shown} />
            </span>
          </>
        ) : (
          <span className={styles.invite}>
            <b>{t(question ? 'rate.question' : 'rate.invite')}</b>
            <span>{t('rate.hint')}</span>
          </span>
        )}
      </div>
      {strip}
      <div className={styles.foot}>
        <span className={styles.said}>
          <span role="status" className={said === 'failed' ? styles.failed : styles.note}>
            {message}
          </span>
          {!message && <span className={styles.note}>{t('rate.private')}</span>}
        </span>
        {buttons}
      </div>
    </section>
  )
}
