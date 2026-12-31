import { useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { genreName } from '../genres'
import { maxVoteTitles, nameOf, noFilters, openDraft, pickText, remember, toggleDraft, useMemory, type ChoiceFilters, type Found, type PersonName } from '../together'
import { useAsk, useLoad } from '../useAction'
import { PersonAvatar } from './Avatar'
import { Button } from './Button'
import { Card } from './Card'
import { ChoiceFilter } from './ChoiceFilter'
import { Empty } from './Empty'
import { Checkbox } from './Field'
import { FilterRow, type FilterOptions } from './Filters'
import { Form } from './Form'
import { Heading } from './Heading'
import styles from './JointChoice.module.css'
import { KindTabs } from './KindTabs'
import { Select } from './Select'
import { FilmCard, FilmGrid } from './SuggestionCard'
import { VodSource } from './VodSource'

const runtimes = ['60', '90', '120', '150', '180']
const hours = ['1', '3', '24', '72']

interface Props {
  /** Null: znajomi bez grupy, więc bez głosowania. */
  groupId: string | null
  groupName?: string
  people: PersonName[]
  /** Trwa już głosowanie, więc nowego nie da się zacząć. */
  voting?: boolean
  onStarted?: () => Promise<void>
}

/** „Co obejrzymy razem”: kto dziś ogląda, szybkie filtry i wynik, a w grupie także zbieranie tytułów do głosowania. */
export function JointChoice({ groupId, groupName = '', people, voting = false, onStarted }: Props) {
  const { t, i18n } = useTranslation()
  const memory = useMemory()
  const box = useRef<HTMLDivElement>(null)
  const place = groupId ?? 'friends'
  const filters = memory.filters[place] ?? noFilters
  const change = (next: Partial<ChoiceFilters>) => remember({ filters: { ...memory.filters, [place]: { ...filters, ...next } } })
  const { kind, genres, qualities, from, to, runtime } = filters
  // W grupie na początku oglądają wszyscy, a ze znajomych trzeba wybrać. Kto wyszedł z grupy, znika też stąd.
  const all = people.map(({ personId }) => personId)
  const today = all.filter((person) => (filters.people ? filters.people.includes(person) : groupId !== null))
  const number = (value: string) => (value ? Number(value) : null)
  const { data, waiting, alert } = useAsk<Found>('/api/together/titles', today.length === 0 ? null : {
    groupId, people: today, lang: i18n.language, type: kind, genres, from: number(from), to: number(to), runtime: number(runtime), qualities,
  })
  const options = useLoad<FilterOptions>(`/api/movies/filters?lang=${i18n.language}${kind === 'all' ? '' : `&type=${kind}`}`, true).data

  const draft = groupId && memory.draft?.groupId === groupId ? memory.draft.titles : []
  const years = (options?.years ?? []).map(String)
  const select = (name: 'from' | 'to' | 'runtime', items: string[], label = (value: string) => value) => (
    <Select label={t(`filters.${name}`)} value={filters[name]} options={[{ value: '', label: t('filters.any') }, ...items.map((value) => ({ value, label: label(value) }))]} onChange={(event) => change({ [name]: event.target.value })} />
  )
  const choice = (name: 'genres' | 'qualities', label: string, items: { value: string; label: string }[]) => (
    <ChoiceFilter label={label} options={items} chosen={{ values: filters[name], all: false, without: [] }} onChange={(next) => change({ [name]: next.values })} />
  )
  const narrowed = [genres, qualities, from, to, runtime].some((value) => value.length > 0)

  const panel = groupId && !voting && (
      <div ref={box} tabIndex={-1} className={styles.panel}>
        <Card>
          <Heading level={3} text={t('together.newVote')} />
          <p>{t('together.voteRules')}</p>
          <p role="status">{t('together.draftCount', { count: draft.length, max: maxVoteTitles })}</p>
          {draft.length > 0 && (
            <ul className={styles.draft}>
              {draft.map((movie) => (
                <li key={movie.mediaId}>
                  {movie.title}
                  <Button kind="link" aria-label={`${t('together.takeOut')}: ${movie.title}`} onClick={() => toggleDraft(movie)}>
                    {t('together.takeOut')}
                  </Button>
                </li>
              ))}
            </ul>
          )}
          <Link to="/movies" onClick={() => openDraft(groupId, groupName)}>
            {t('together.addFromCatalog')}
          </Link>
          {draft.length >= 2 && today.length > 0 && (
            <Form
              submit={t('together.startVote')}
              action={async (form) => {
                await api('POST', '/api/votes', { groupId, people: today, titles: draft.map(({ mediaId }) => mediaId), hours: Number(form.get('hours')) })
                remember({ draft: null })
                await onStarted?.()
              }}
            >
              <p>{t('together.voters', { names: new Intl.ListFormat(i18n.language).format([t('together.meToo'), ...people.filter(({ personId }) => today.includes(personId)).map(({ name }) => nameOf(t, name))]) })}</p>
              <Select label={t('together.voteTime')} name="hours" defaultValue="24" options={hours.map((value) => ({ value, label: t('together.hours', { count: Number(value) }) }))} />
            </Form>
          )}
        </Card>
      </div>
  )

  return (
    <>
      <Heading level={3} text={t('together.choose')} />
      <fieldset className={styles.people}>
        <legend>{t('together.today')}</legend>
        <Checkbox label={t('together.meToo')} checked disabled readOnly />
        {people.map(({ personId, name }) => (
          <Checkbox key={personId} picture={<PersonAvatar person={personId} name={name} />} label={nameOf(t, name)} checked={today.includes(personId)} onChange={(event) => change({ people: event.target.checked ? [...today, personId] : today.filter((person) => person !== personId) })} />
        ))}
      </fieldset>
      {today.length === 0 ? (
        <>
          <p role="status">{t('together.pickPeople')}</p>
          {panel}
        </>
      ) : (
        <>
          <KindTabs kind={kind} kinds={['movie', 'series', 'all']} onKind={(next) => change({ kind: next })} />
          <FilterRow>
            {choice('genres', t('filters.genre'), (options?.genres ?? []).map(({ key, name }) => ({ value: key, label: genreName(t, key, name) })).sort((a, b) => a.label.localeCompare(b.label, i18n.language)))}
            {select('runtime', runtimes, (value) => t('filters.atMost', { value }))}
            {select('from', years)}
            {select('to', years)}
            {choice('qualities', t('filters.resolution'), (options?.resolutions ?? []).map(({ value }) => ({ value, label: value })))}
          </FilterRow>
          {panel}
          {alert}
          {data && (
            <>
              {data.unknown.length > 0 && <p>{t('together.unknown', { names: new Intl.ListFormat(i18n.language).format(data.unknown.map((name) => nameOf(t, name))) })}</p>}
              {data.state === 'no_server' ? (
                <Empty picture="noServer" text={t('together.noServer')} />
              ) : data.titles.length === 0 ? (
                <Empty picture="nothing" text={t(narrowed ? 'together.nothingFiltered' : 'together.nothing')}>
                  {narrowed && (
                    <Button kind="secondary" onClick={() => change({ genres: [], qualities: [], from: '', to: '', runtime: '' })}>
                      {t('filters.clear')}
                    </Button>
                  )}
                </Empty>
              ) : (
                <section aria-label={t('together.results')} aria-busy={waiting} className={waiting ? `${styles.results} ${styles.waiting}` : styles.results}>
                  <p>{t('together.resultsHint')}</p>
                  <FilmGrid items={data.titles}>
                    {(pick) => (
                      <FilmCard movie={{ ...pick.movie, labelled: kind === 'all' }} reason={pickText(t, i18n.language, pick)}>
                        {groupId && !voting && <DraftButton movie={pick.movie} full={draft.length >= maxVoteTitles} chosen={draft.some(({ mediaId }) => mediaId === pick.movie.mediaId)} onToggle={() => { openDraft(groupId, groupName); toggleDraft(pick.movie) }} />}
                        {groupId && !voting && draft.some(({ mediaId }) => mediaId === pick.movie.mediaId) && (
                          <div>
                            <Button kind="link" onClick={() => box.current?.focus()}>
                              {t('together.goToVote', { count: draft.length, max: maxVoteTitles })}
                            </Button>
                          </div>
                        )}
                      </FilmCard>
                    )}
                  </FilmGrid>
                  {data.titles.some(({ movie }) => movie.onVod) && <VodSource />}
                </section>
              )}
            </>
          )}
        </>
      )}
    </>
  )
}

function DraftButton({ movie, chosen, full, onToggle }: { movie: { title: string }; chosen: boolean; full: boolean; onToggle: () => void }) {
  const { t } = useTranslation()
  return (
    <div>
      <Button kind="secondary" aria-pressed={chosen} disabled={full && !chosen} aria-label={`${t('together.toVote')}: ${movie.title}`} onClick={onToggle}>
        {t(chosen ? 'together.inVote' : 'together.toVote')}
      </Button>
    </div>
  )
}

/** Na stronie tytułu, tylko gdy ktoś właśnie zbiera tytuły do głosowania. */
export function DraftTitle({ movie }: { movie: { mediaId: string; title: string } }) {
  const { t } = useTranslation()
  const { draft } = useMemory()
  if (!draft) return null
  return (
    <>
      <DraftButton movie={movie} full={draft.titles.length >= maxVoteTitles} chosen={draft.titles.some(({ mediaId }) => mediaId === movie.mediaId)} onToggle={() => toggleDraft(movie)} />
      <Link to={`/together/group#${draft.groupId}`}>{t('together.backToVote', { name: draft.groupName, count: draft.titles.length })}</Link>
    </>
  )
}
