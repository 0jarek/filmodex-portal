import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useNavigate, useSearchParams } from 'react-router'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Checkbox, Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { RequestCard, useTitleName, type RequestTitle, type TitleRequest } from '../components/RequestCard'
import { Select } from '../components/Select'
import { ServerIcon, ServerIcons } from '../components/ServerIcon'
import { useAction } from '../useAction'
import { useRefill } from '../useRefill'
import styles from './Requests.module.css'
import { seasonsText } from './Requests'

interface Server {
  instanceId: string
  name: string
  /** Jest tu film albo choć jeden odcinek. */
  here: boolean
  /** Sezony, w których niczego nie brakuje. */
  complete: number[]
}

interface OpenRequest {
  requestId: string
  instanceId: string
  seasons: number[]
  state: TitleRequest['state']
  people: number
  mine: boolean
}

interface Checked {
  title: RequestTitle & {
    askedId: string
    status: 'found' | 'waiting' | 'unverified'
    waiting: boolean
    type: TitleRequest['type'] | null
    seasons: { number: number; episodes: number; aired: number | null }[]
    servers: Server[]
  }
  season: number | null
  open: OpenRequest[]
  left: number
}

/** Prośba o tytuł: link, karta do sprawdzenia i wybór serwera. */
export function RequestNew() {
  const { t, i18n } = useTranslation()
  const [params, setParams] = useSearchParams()
  const { run, busy, alert } = useAction()
  const [checked, setChecked] = useState<Checked>()
  const [media, movie, link] = [params.get('media'), Number(params.get('movie')) || null, params.get('link')]
  const known = media ? { mediaId: media } : movie ? { movie } : link ? { link } : undefined
  const language = i18n.language

  const check = async (body: object) => setChecked(await api<Checked>('POST', `/api/requests/check?lang=${language}`, body))
  const askedId = checked?.title.askedId
  const refresh = async () => {
    const next = await api<Checked>('GET', `/api/requests/titles/${askedId}?lang=${language}`)
    setChecked((current) => ({ ...next, season: current?.season ?? null }))
  }

  // Z przycisku „Poproś” tytuł jest już znany.
  useEffect(() => {
    if (known) void run(() => check(known))
  }, [media, movie, link])
  // Po zmianie języka tytuł też ma być w nowym.
  useEffect(() => {
    if (askedId) void refresh().catch(() => undefined)
  }, [language])
  useRefill(!!checked?.title.waiting, () => refresh().catch((error) => run(() => Promise.reject(error))))

  const again = () => {
    setChecked(undefined)
    setParams({}, { replace: true })
  }

  return (
    <>
      <Heading level={2} text={t('requests.newTitle')}>
        <Link to="/requests">{t('requests.title')}</Link>
      </Heading>
      {alert}
      {busy && known && <p role="status">{t('requests.checking')}</p>}
      {!checked && !(busy && known) && (
        <Card>
          <Form submit={t('requests.check')} action={(data) => check({ link: data.get('link') })}>
            <Field label={t('requests.link')} hint={t('requests.linkHint')} name="link" inputMode="url" autoComplete="off" placeholder="https://www.themoviedb.org/movie/603" maxLength={500} required />
          </Form>
        </Card>
      )}
      {checked && (
        <div className={styles.small}>
          <RequestCard title={checked.title} type={checked.title.type}>
            <p role="status">{checked.title.status === 'waiting' ? t('requests.waiting') : checked.title.status === 'unverified' ? t('requests.unverified') : ''}</p>
            {checked.title.status !== 'waiting' && <Ask key={`${checked.title.askedId} ${checked.title.seasons.length} ${checked.title.type}`} checked={checked} season={Number(params.get('season')) || checked.season} reload={refresh} />}
            <Button type="button" kind="link" onClick={again}>
              {t('requests.other')}
            </Button>
          </RequestCard>
        </div>
      )}
    </>
  )
}

/** Wybór typu, serwera i sezonów pod kartą tytułu. */
function Ask({ checked: { title, open, left }, season, reload }: { checked: Checked; season: number | null; reload: () => Promise<void> }) {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const { busy, run, alert } = useAction()
  const name = useTitleName()(title)
  const has = title.servers.filter((server) => server.here)
  const [type, setType] = useState(title.type ?? 'movie')
  const isSeries = type === 'series'
  // Film, który gdzieś już mam, nie wymaga prośby. W serialu mogą brakować sezony.
  const targets = isSeries ? title.servers : has.length > 0 ? [] : title.servers
  const [chosen, setChosen] = useState(targets[0]?.instanceId ?? '')
  const target = targets.find((server) => server.instanceId === chosen)
  const complete = (number: number) => title.servers.some((server) => server.complete.includes(number))
  const [seasons, setSeasons] = useState<number[]>(season && !complete(season) && (title.seasons.length === 0 || title.seasons.some((item) => item.number === season)) ? [season] : [])
  const [unsure, setUnsure] = useState(seasons.join(', '))

  if (title.servers.length === 0) return <p>{t('requests.noServers')}</p>
  if (has.length > 0 && (!isSeries || (title.seasons.length > 0 && title.seasons.every((item) => complete(item.number)))))
    return (
      <p>
        <ServerIcons servers={has.map((server) => server.instanceId)} /><b>{t('requests.have', { servers: has.map((server) => server.name).join(', ') })}</b> {title.mediaId && <Link to={`/movies/${title.mediaId}`}>{t('requests.openTitle')}</Link>}
      </p>
    )

  const wanted = !isSeries ? [] : title.seasons.length > 0 ? seasons : [...new Set(unsure.split(/[^0-9]+/).filter(Boolean).map(Number))]
  const mustChoose = isSeries && has.length > 0 && wanted.length === 0
  const same = open.filter((request) => request.instanceId === chosen)
  const join = (request: OpenRequest) =>
    run(async () => {
      await api('POST', `/api/requests/${request.requestId}/people`, {})
      await reload()
    })
  const send = () =>
    run(async () => {
      await api('POST', '/api/requests', { askedId: title.askedId, instanceId: chosen, type, seasons: wanted })
      await navigate('/requests', { state: { sent: name } })
    })

  return (
    <>
      {title.type === null && (
        <Select label={t('requests.type')} value={type} options={(['movie', 'series'] as const).map((value) => ({ value, label: t(`kinds.one.${value}`) }))} onChange={(event) => setType(event.target.value as TitleRequest['type'])} />
      )}
      {targets.length > 1 ? (
        <Select label={t('requests.server')} picture={<ServerIcon server={chosen} />} value={chosen} options={targets.map((server) => ({ value: server.instanceId, label: server.name }))} onChange={(event) => setChosen(event.target.value)} />
      ) : (
        <p><ServerIcon server={target?.instanceId} />{t('requests.oneServer', { server: target?.name })}</p>
      )}
      {same.length > 0 && (
        <ul className={styles.open}>
          {same.map((request) => (
            <li key={request.requestId}>
              <p>
                <b>{t(request.mine ? 'requests.already' : 'requests.others', { count: request.people })}</b>
                {isSeries && ` (${seasonsText(t, request.seasons)})`}
              </p>
              {!request.mine && (
                <Button type="button" disabled={busy || left === 0} onClick={() => void join(request)}>
                  {t('requests.join')}
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
      {isSeries && title.seasons.length > 0 && (
        <fieldset className={styles.seasons}>
          <legend>{t('requests.which')}</legend>
          {title.seasons.map(({ number, episodes, aired }) => (
            <Checkbox
              key={number}
              label={`${t('series.season', { number })}: ${complete(number) ? t('requests.haveSeason') : aired === 0 ? t('requests.notAired') : t('series.episodes', { count: aired ?? episodes })}`}
              checked={seasons.includes(number)}
              disabled={complete(number)}
              onChange={() => setSeasons(seasons.includes(number) ? seasons.filter((item) => item !== number) : [...seasons, number].sort((a, b) => a - b))}
            />
          ))}
        </fieldset>
      )}
      {isSeries && title.seasons.length === 0 && <Field label={t('requests.numbers')} value={unsure} inputMode="numeric" onChange={(event) => setUnsure(event.target.value)} />}
      {isSeries && <small>{t(has.length > 0 ? 'requests.chooseSeasons' : 'requests.noneIsAll')}</small>}
      {left === 0 && <p>{t('errors.too_many_requests_open')}</p>}
      {alert}
      {!(same.some((request) => request.mine) && !isSeries) && (
        <Actions>
          <Button type="button" disabled={busy || left === 0 || mustChoose} onClick={() => void send()}>
            {t('requests.send')}
          </Button>
        </Actions>
      )}
    </>
  )
}
