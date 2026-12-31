import { useEffect } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { formatDate } from '../format'
import { choices, nameOf, type VoteChoice, type VoteData } from '../together'
import { useAction, useAsk } from '../useAction'
import { Actions } from './Actions'
import { PersonAvatar } from './Avatar'
import { Badge } from './Badge'
import { Button } from './Button'
import { Heading } from './Heading'
import { FilmCard, FilmGrid } from './SuggestionCard'
import { VodSource } from './VodSource'
import styles from './Vote.module.css'

/** Tak często pytamy o trwające głosowanie. Po końcu już wcale. */
const every = 3_000

/** Ta sama reguła co w API: punkty, potem mniej „nie”, potem więcej „tak”, a na końcu kolejność listy. */
const points = (result: Record<VoteChoice, number> | null) => (result ? 2 * result.yes + result.maybe - 2 * result.no : 0)

/** Trwające albo ostatnie głosowanie grupy. Do końca widać tylko własne głosy i to, ile osób skończyło. */
export function Vote({ voteId, onRunning, onEnded }: { voteId: string; onRunning: (running: boolean) => void; onEnded: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data: vote, reload, alert: loadAlert } = useAsk<VoteData>('/api/votes/read', { voteId, lang: i18n.language }, (data) => (data.endedAt ? null : every))
  const running = !!vote && !vote.endedAt
  useEffect(() => {
    if (vote) onRunning(running)
  }, [!!vote, running])
  if (!vote) return loadAlert || null

  // Głosowanie mogło się w tej chwili skończyć, więc stan zawsze czytamy na nowo.
  const send = (method: 'POST' | 'PUT', path: string, body: object) =>
    run(async () => {
      try {
        await api(method, `/api/votes/${path}`, { voteId, ...body })
      } finally {
        await reload()
      }
    })
  const winner = vote.titles.find(({ movie }) => movie.mediaId === vote.winner)
  const titles = running
    ? vote.titles
    : [...vote.titles].sort((a, b) => Number(b === winner) - Number(a === winner) || points(b.result) - points(a.result) || (a.result?.no ?? 0) - (b.result?.no ?? 0) || (b.result?.yes ?? 0) - (a.result?.yes ?? 0))

  return (
    <section aria-label={t('together.vote')} className={styles.vote}>
      <Heading level={3} text={t('together.vote')}>
        <Badge tone={running ? 'current' : 'neutral'}>{t(running ? 'together.voteRunning' : 'together.voteEnded')}</Badge>
      </Heading>
      <p>
        {vote.startedBy && <PersonAvatar person={vote.startedById} name={vote.startedBy} />} {t('together.startedBy', { name: nameOf(t, vote.startedBy) })} {t(running ? 'together.endsAt' : 'together.endedAt', { date: formatDate(vote.endedAt ?? vote.endsAt, i18n.language) })}
      </p>
      <div role="status">
        {running ? <p>{t('together.doneCount', { count: vote.done, people: vote.people })}</p> : <p><b>{winner ? t('together.winner', { title: winner.movie.title }) : t('together.noWinner')}</b></p>}
      </div>
      <p>{t(running ? (vote.isDone === null ? 'together.watching' : 'together.voteSecret') : 'together.tieRule')}</p>
      {alert || loadAlert}
      <FilmGrid items={titles}>
        {({ movie, choice, result }) => (
          <FilmCard movie={movie} reason={result ? t('together.result', { yes: result.yes, maybe: result.maybe, no: result.no }) : undefined}>
            {movie.mediaId === vote.winner && (
              <div>
                <Badge tone="good">{t('together.wins')}</Badge>
              </div>
            )}
            {running && vote.isDone !== null && (
              <div role="group" aria-label={t('together.yourVote', { title: movie.title })} className={styles.choices}>
                {choices.map((value) => (
                  <button key={value} type="button" aria-pressed={choice === value} onClick={() => void send('PUT', 'ballot', { mediaId: movie.mediaId, choice: choice === value ? null : value })}>
                    {t(`together.votes.${value}`)}
                  </button>
                ))}
              </div>
            )}
          </FilmCard>
        )}
      </FilmGrid>
      {titles.some(({ movie }) => movie.onVod) && <VodSource />}
      {running && (
        <Actions>
          {vote.isDone !== null && (
            <Button kind={vote.isDone ? 'secondary' : 'primary'} disabled={busy} onClick={() => void send('PUT', 'done', { done: !vote.isDone }).then(onEnded)}>
              {t(vote.isDone ? 'together.notDone' : 'together.done')}
            </Button>
          )}
          {vote.canEnd && (
            <Button kind="secondary" disabled={busy} onClick={() => window.confirm(t('together.endConfirm')) && void send('POST', 'end', {}).then(onEnded)}>
              {t('together.endVote')}
            </Button>
          )}
        </Actions>
      )}
      {running && vote.isDone !== null && <small>{t('together.doneHint')}</small>}
    </section>
  )
}
