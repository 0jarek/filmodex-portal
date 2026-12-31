import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { choiceText, nextText, someday, type TrackedData } from '../calendar'
import { Actions } from '../components/Actions'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Empty } from '../components/Empty'
import { Heading } from '../components/Heading'
import { ListItem } from '../components/ListItem'
import { TrackEditor } from '../components/TrackEditor'
import { TvdbSource } from '../components/TvdbSource'
import { VodSource } from '../components/VodSource'
import { formatDate } from '../format'
import { useAction, useLoad } from '../useAction'
import styles from './Tracked.module.css'

/** Tyle propozycji widać od razu, żeby nie spychały listy śledzonych. */
const fewWorth = 3

/** Moje śledzone tytuły z najbliższą datą, propozycje i prywatny adres kalendarza. Widzi je tylko ta osoba. */
export function Tracked() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [allWorth, setAllWorth] = useState(false)
  const { data, reload, alert: loadAlert } = useLoad<TrackedData>(`/api/tracking?lang=${i18n.language}`)
  if (!data) return loadAlert || null
  const sources = data.tracks.flatMap(({ next }) => next?.source ?? [])
  return (
    <>
      <Heading level={2} text={t('tracking.title')}>
        <Link to="/calendar?tracked=true">{t('calendar.title')}</Link>
        <Link to="/account#tracking">{t('tracking.defaults')}</Link>
      </Heading>
      <p>{t('tracking.private')}</p>
      {alert}
      {data.worth.length > 0 && (
        <Card>
          <Heading level={3} text={t('tracking.worth')} />
          <p>{t('tracking.worthHint')}</p>
          {(allWorth ? data.worth : data.worth.slice(0, fewWorth)).map((title) => (
            <ListItem
              key={title.mediaId}
              name={title.title}
              state={
                <Button
                  kind="secondary"
                  disabled={busy}
                  aria-label={`${t('tracking.start')}: ${title.title}`}
                  onClick={() =>
                    void run(async () => {
                      await api('PUT', '/api/tracking', { mediaId: title.mediaId })
                      await reload()
                    })
                  }
                >
                  {t('tracking.start')}
                </Button>
              }
            >
              {null}
            </ListItem>
          ))}
          {!allWorth && data.worth.length > fewWorth && (
            <Actions>
              <Button kind="link" onClick={() => setAllWorth(true)}>
                {t('tracking.worthAll', { number: data.worth.length })}
              </Button>
            </Actions>
          )}
        </Card>
      )}
      {data.tracks.length === 0 ? (
        <Empty picture="empty" text={t('tracking.empty')}>
          <Link to="/calendar">{t('calendar.title')}</Link>
        </Empty>
      ) : (
        <Card>
          {data.tracks.map(({ mediaId, collectionId, season, choice, title, name, next, someday: later }) => {
            const type = title?.type ?? (season > 0 ? 'series' : 'movie')
            const label = title?.title ?? name ?? t('collections.untitled')
            const full = season > 0 ? `${label}, ${t('series.season', { number: season })}` : label
            return (
              <section key={`${mediaId} ${collectionId} ${season}`} className={styles.item}>
                <h3>
                  {title ? <Link to={`/movies/${mediaId}`}>{full}</Link> : collectionId !== null ? <Link to={`/collections/${collectionId}`}>{full}</Link> : full}
                </h3>
                {mediaId !== null && !title ? (
                  <p>{t('tracking.hidden')}</p>
                ) : (
                  <p>
                    <b>{t('tracking.next')}</b> {next ? [next.title, nextText(t, i18n.language, next)].filter(Boolean).join(': ') : later ? someday(later, i18n.language) : t('tracking.noDate')}
                  </p>
                )}
                <small>
                  {collectionId !== null && `${t('tracking.collection')} · `}
                  {choiceText(t, i18n.language, choice, type)}
                </small>
                <Actions>
                  <TrackEditor target={{ mediaId, collectionId, season }} type={type} title={full} choice={choice} text={t('tracking.change')} onSaved={reload} />
                </Actions>
              </section>
            )
          })}
        </Card>
      )}
      {sources.includes('tmdb') && <VodSource />}
      {sources.includes('tvdb') && <TvdbSource />}
      <CalendarLink since={data.link?.since ?? null} isLocal={data.isLocal} onChanged={reload} />
    </>
  )
}

/** Prywatny adres kalendarza. Pokazuje się raz, bo portal przechowuje tylko jego skrót. */
function CalendarLink({ since, isLocal, onChanged }: { since: string | null; isLocal: boolean; onChanged: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const [made, setMade] = useState<string>()
  return (
    <Card>
      <Heading level={3} text={t('calendar.link.title')} />
      <p>{t('calendar.link.hint')}</p>
      {isLocal && <p>{t('calendar.link.local')}</p>}
      {alert}
      {since && !made && <p>{t('calendar.link.since', { date: formatDate(since, i18n.language) })}</p>}
      <div role="status" className={styles.link}>
        {made && (
          <>
            <p>{t('calendar.link.once')}</p>
            <code>{made}</code>
          </>
        )}
      </div>
      <Actions>
        <Button
          kind="secondary"
          disabled={busy}
          onClick={() =>
            void run(async () => {
              if (since && !window.confirm(t('calendar.link.confirm'))) return
              setMade((await api<{ url: string }>('POST', '/api/tracking/link')).url)
              await onChanged()
            })
          }
        >
          {t(since ? 'calendar.link.again' : 'calendar.link.make')}
        </Button>
        {since && (
          <Button
            kind="danger"
            disabled={busy}
            onClick={() =>
              void run(async () => {
                await api('DELETE', '/api/tracking/link')
                setMade(undefined)
                await onChanged()
              })
            }
          >
            {t('calendar.link.revoke')}
          </Button>
        )}
      </Actions>
    </Card>
  )
}
