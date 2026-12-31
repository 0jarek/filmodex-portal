import { useRef, useState, type DragEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useLocation, useNavigate } from 'react-router'
import { api, type User } from '../api'
import { Actions } from '../components/Actions'
import { ListAction } from '../components/AddToList'
import { PersonAvatar } from '../components/Avatar'
import { AskTitle } from '../components/AskTitle'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import buttons from '../components/Button.module.css'
import { Card } from '../components/Card'
import { Cover } from '../components/Cover'
import { Empty } from '../components/Empty'
import { Field } from '../components/Field'
import { ActiveFilters, Filters, filterNames, type FilterOptions, type FilterValues } from '../components/Filters'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { PersonServices } from '../components/PersonServices'
import { useListName } from '../components/ListCard'
import { ListForm } from '../components/ListForm'
import { Message } from '../components/Message'
import { MovieLink, MovieNote } from '../components/MovieCard'
import { Pages } from '../components/Pages'
import { Popup } from '../components/Popup'
import { QualityStrip } from '../components/Quality'
import { VodSource } from '../components/VodSource'
import { genreName } from '../genres'
import { limits, listPath, reasons, type ListData, type ListRow } from '../lists'
import { groupPath, maxVoteTitles, remember, useMemory, type TogetherData } from '../together'
import { useAsk, useLoad } from '../useAction'
import { useFilters } from '../useFilters'
import styles from './List.module.css'

/** Lista z adresu /list#NUMER. Ta sama odpowiedź przychodzi, gdy listy nie ma i gdy nie wolno jej zobaczyć. */
export function List({ user }: { user: User }) {
  const { hash } = useLocation()
  return <OneList key={hash} listId={hash.slice(1)} user={user} />
}

function OneList({ listId, user }: { listId: string; user: User }) {
  const { t, i18n } = useTranslation()
  const navigate = useNavigate()
  const nameOf = useListName()
  const { values, page, change, toPage, active, query } = useFilters(filterNames, true)
  const body = { listId, moderating: user.canModerate }
  const { data, reload, alert } = useAsk<ListData>(`/api/lists/read?${query(i18n.language)}`, body)
  const options = useAsk<FilterOptions>(`/api/lists/filters?${query(i18n.language)}`, body)
  const [editing, setEditing] = useState(false)
  const [said, setSaid] = useState('')
  const [target, setTarget] = useState<number>()

  if (!data)
    return (
      <>
        {alert || <p role="status">{t('lists.loading')}</p>}
        {alert && <Link to="/lists">{t('lists.back')}</Link>}
      </>
    )
  const { list } = data
  const genres = (options.data?.genres ?? []).map((genre) => ({ ...genre, name: genreName(t, genre.key, genre.name) })).sort((a, b) => a.name.localeCompare(b.name, i18n.language))
  const filter = ({ sort: _sort, by: _by, byFrom: _from, ...next }: Partial<FilterValues>) => change(next)
  const refresh = () => Promise.all([reload(), options.reload()]).then(() => undefined)
  const canOrder = list.isMine && !active
  const move = async ({ movie }: ListRow, place: number) => {
    await api('PUT', '/api/lists/order', { listId, mediaId: movie.mediaId, place })
    await reload()
    setSaid(t('lists.moved', { title: movie.title, place: Math.min(place, list.titles) }))
  }

  return (
    <>
      <Heading level={2} text={nameOf(list)}>
        <Link to="/lists">{t('lists.back')}</Link>
      </Heading>
      {alert}
      {list.hidden && (
        <Message kind="warning">
          {t(`lists.hiddenWhy.${list.hidden.what}`)} {t('lists.reason', { reason: list.hidden.reason })}
        </Message>
      )}
      <div className={styles.about}>
        {list.isMine ? (
          <Badge tone={list.visibility === 'me' ? 'neutral' : 'current'}>{t(`lists.seenBy.${list.visibility}`)}</Badge>
        ) : (
          <span className={styles.author}>
            <PersonAvatar person={list.author.personId} name={list.author.name} />
            {t('lists.by', { name: list.author.name || t('together.noName') })}
            <PersonServices person={list.author.personId} />
          </span>
        )}
        <span>{t('catalog.count', { count: list.titles })}</span>
        {list.saves > 0 && <span>{t('lists.saves', { count: list.saves })}</span>}
      </div>
      {list.description && <p className={styles.description}>{list.description}</p>}
      <Actions>
        {list.isMine ? (
          <Button type="button" kind="secondary" aria-expanded={editing} onClick={() => setEditing(!editing)}>
            {t('lists.edit')}
          </Button>
        ) : (
          <>
            <ListAction
              text={t(list.saved ? 'lists.unsave' : 'lists.save')}
              kind={list.saved ? 'secondary' : 'primary'}
              action={async () => {
                await api('PUT', '/api/lists/saved', { listId, saved: !list.saved })
                await reload()
                setSaid(t(list.saved ? 'lists.unsavedNow' : 'lists.savedNow'))
              }}
            />
            <ListAction
              text={t('lists.copy')}
              action={async () => {
                const copy = await api<{ listId: string }>('POST', `/api/lists/copy?lang=${i18n.language}`, { listId })
                await navigate(listPath(copy.listId))
              }}
            />
          </>
        )}
        {list.titles > 0 && (
          <>
            <ListAction
              text={t('lists.track')}
              action={async () => {
                const { added, isFull } = await api<{ added: number; isFull: boolean }>('POST', '/api/lists/track', { listId })
                setSaid([t('lists.tracked', { count: added }), isFull && t('lists.trackFull')].filter(Boolean).join(' '))
              }}
            />
            <VoteFrom rows={data.titles} />
          </>
        )}
        {!list.isMine && list.visibility === 'everyone' && <Report listId={listId} onDone={() => setSaid(t('lists.reported'))} />}
      </Actions>
      <p role="status" className={styles.said}>
        {said}
      </p>
      {editing && list.isMine && (
        <Card>
          <ListForm
            key={list.changedAt}
            list={list}
            author={user.displayName}
            submit={t('lists.saveChanges')}
            onSave={async (text) => {
              await api('PUT', '/api/lists', { listId, ...text })
              await reload()
              setEditing(false)
              setSaid(t('lists.saved'))
            }}
          />
          <ListAction
            kind="danger"
            text={t('lists.delete')}
            action={async () => {
              if (!window.confirm(t('lists.deleteConfirm', { name: nameOf(list) }))) return
              await api('POST', '/api/lists/delete', { listId })
              await navigate('/lists')
            }}
          />
        </Card>
      )}
      {list.titles === 0 ? (
        <Empty picture="empty" text={t(list.isMine ? 'lists.emptyMine' : 'lists.empty')} />
      ) : (
        <>
          <Filters ranked announced kind="all" values={{ ...values, sort: [], by: [], byFrom: [] }} options={options.data} genres={genres} total={data.total} onChange={filter} />
          <ActiveFilters values={{ ...values, sort: [], by: [], byFrom: [] }} options={options.data} genres={genres} sorted={false} onChange={filter} />
          <p>
            {t('lists.onlyYours')} {list.isMine && t(active ? 'lists.orderFiltered' : 'lists.orderHint')}
          </p>
          {data.total === 0 && <Empty picture="nothing" text={t('catalog.nothingFound')} />}
          <ol className={styles.list}>
            {data.titles.map((row) => (
              <Row
                key={row.movie.mediaId}
                row={row}
                listId={listId}
                last={list.titles}
                isMine={list.isMine}
                canOrder={canOrder}
                isTarget={target === row.place}
                onTarget={setTarget}
                onMove={move}
                onDrop={(from) => {
                  const dragged = data.titles.find(({ movie }) => movie.mediaId === from)
                  if (dragged && dragged.place !== row.place) void move(dragged, row.place).catch(() => setSaid(t('errors.unknown')))
                }}
                onChanged={refresh}
              />
            ))}
          </ol>
          {data.titles.some(({ movie }) => movie.onVod) && <VodSource />}
          <Pages list={data} onPage={toPage} />
        </>
      )}
      {page > 1 && data.titles.length === 0 && data.total > 0 && (
        <Button kind="secondary" onClick={() => toPage(1)}>
          {t('lists.firstPage')}
        </Button>
      )}
    </>
  )
}

const dragType = 'application/x-filmodex-title'

interface RowProps {
  row: ListRow
  listId: string
  last: number
  isMine: boolean
  canOrder: boolean
  isTarget: boolean
  onTarget: (place?: number) => void
  onMove: (row: ListRow, place: number) => Promise<void>
  onDrop: (mediaId: string) => void
  onChanged: () => Promise<void>
}

/** Jeden tytuł. Kolejność zmienia przeciąganie, strzałki albo wpisany numer, więc działa też sama klawiatura. */
function Row({ row, listId, last, isMine, canOrder, isTarget, onTarget, onMove, onDrop, onChanged }: RowProps) {
  const { t, i18n } = useTranslation()
  const { movie, place, note } = row
  const [saves, setSaves] = useState(0)
  const item = useRef<HTMLLIElement>(null)
  const over = (event: DragEvent) => {
    if (!canOrder || !event.dataTransfer.types.includes(dragType)) return
    event.preventDefault()
    onTarget(place)
  }
  return (
    <li
      ref={item}
      data-target={isTarget || undefined}
      onDragOver={over}
      onDrop={(event) => {
        const from = event.dataTransfer.getData(dragType)
        onTarget(undefined)
        if (!canOrder || !from) return
        event.preventDefault()
        onDrop(from)
      }}
    >
      <div className={styles.place}>
        <b>{place.toLocaleString(i18n.language)}</b>
        {canOrder && (
          <span
            className={styles.handle}
            draggable
            title={t('lists.drag')}
            aria-hidden="true"
            onDragStart={(event) => {
              event.dataTransfer.setData(dragType, movie.mediaId)
              event.dataTransfer.effectAllowed = 'move'
              const item = event.currentTarget.closest('li')
              if (item) event.dataTransfer.setDragImage(item, 20, 20)
            }}
            onDragEnd={() => onTarget(undefined)}
          >
            ⠿
          </span>
        )}
      </div>
      <MovieLink movie={movie} className={styles.title}>
        <Cover url={movie.coverUrl} />
        <span>
          <b>{movie.title}</b>
          <span>{[t(`kinds.one.${movie.type}`), movie.year].filter(Boolean).join(' · ')}</span>
        </span>
      </MovieLink>
      <div className={styles.state}>
        {note && <p className={styles.note}>{note}</p>}
        <div className={styles.actions}>
          <QualityStrip movie={movie} />
          <MovieNote movie={movie} />
          <AskTitle mediaId={movie.mediaId} title={movie.title} state={movie} />
        </div>
      </div>
      {isMine && (
        <div className={styles.actions}>
          {canOrder && (
            <>
              <ListAction text="▴" label={t('lists.up', { title: movie.title })} action={async () => { if (place > 1) await onMove(row, place - 1) }} />
              <ListAction text="▾" label={t('lists.down', { title: movie.title })} action={async () => { if (place < last) await onMove(row, place + 1) }} />
            </>
          )}
          <Popup inward className={`${buttons.button} ${buttons.secondary}`} closeOn={saves} text={t('lists.change')} label={t('lists.changeTitle', { title: movie.title })}>
            <Form
              submit={t('lists.saveChanges')}
              action={async (form) => {
                const next = Number(form.get('place') ?? place)
                const text = (form.get('note') as string).trim()
                if (text !== (note ?? '')) await api('PUT', '/api/lists/note', { listId, mediaId: movie.mediaId, note: text })
                if (next !== place) await onMove(row, next)
                else await onChanged()
                // Okienko znika razem z fokusem, więc wraca on na przycisk, który je otworzył.
                item.current?.querySelector<HTMLElement>('button[aria-expanded]')?.focus()
                setSaves(saves + 1)
              }}
            >
              {canOrder && <Field label={t('lists.place', { count: last })} name="place" type="number" min={1} max={last} step={1} defaultValue={place} required />}
              <Field label={t('lists.note')} name="note" defaultValue={note ?? ''} maxLength={limits.note} autoComplete="off" />
            </Form>
            <ListAction
              kind="link"
              text={t('lists.remove')}
              label={t('lists.removeTitle', { title: movie.title })}
              action={async () => {
                await api('PUT', '/api/lists/titles', { listId, mediaId: movie.mediaId, listed: false })
                await onChanged()
              }}
            />
          </Popup>
        </div>
      )}
    </li>
  )
}

/** Tytuły, które teraz widać, trafiają do zbieranych na głosowanie w wybranej grupie. Zaczyna je dopiero człowiek na ekranie grupy. */
function VoteFrom({ rows }: { rows: ListRow[] }) {
  const { t } = useTranslation()
  return (
    <Popup className={`${buttons.button} ${buttons.secondary}`} text={t('lists.vote')}>
      <VoteGroups rows={rows} />
    </Popup>
  )
}

function VoteGroups({ rows }: { rows: ListRow[] }) {
  const { t } = useTranslation()
  const { data, alert } = useLoad<TogetherData>('/api/together')
  const { draft } = useMemory()
  if (!data) return alert || <p role="status">{t('lists.loading')}</p>
  const groups = data.groups.filter((group) => !group.voting)
  const titles = rows.filter(({ movie }) => !movie.isHidden).map(({ movie }) => ({ mediaId: movie.mediaId, title: movie.title }))
  const collect = (groupId: string, groupName: string) => {
    const kept = draft?.groupId === groupId ? draft.titles : []
    remember({ draft: { groupId, groupName, titles: [...kept, ...titles.filter(({ mediaId }) => !kept.some((one) => one.mediaId === mediaId))].slice(0, maxVoteTitles) } })
  }
  return (
    <>
      <p>{t(titles.length > maxVoteTitles ? 'lists.voteFirst' : 'lists.voteHint', { count: maxVoteTitles })}</p>
      {groups.length === 0 && (
        <p>
          {t('lists.noGroups')} <Link to="/together">{t('together.title')}</Link>
        </p>
      )}
      <ul className={styles.groups}>
        {groups.map((group) => (
          <li key={group.groupId}>
            <Link to={groupPath(group.groupId)} onClick={() => collect(group.groupId, group.name)}>
              {group.name}
            </Link>
          </li>
        ))}
      </ul>
    </>
  )
}

/** Zgłoszenie to dwa kliknięcia: przycisk i powód. */
function Report({ listId, onDone }: { listId: string; onDone: () => void }) {
  const { t } = useTranslation()
  const [sent, setSent] = useState(0)
  return (
    <Popup className={`${buttons.button} ${buttons.link}`} closeOn={sent} text={t('lists.report')}>
      <p>{t('lists.reportHint')}</p>
      {reasons.map((reason) => (
        <ListAction
          key={reason}
          text={t(`lists.reasons.${reason}`)}
          action={async () => {
            await api('POST', '/api/lists/report', { listId, reason })
            setSent(sent + 1)
            onDone()
          }}
        />
      ))}
    </Popup>
  )
}
