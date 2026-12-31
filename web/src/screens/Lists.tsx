import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router'
import { api, type User } from '../api'
import { ListAction } from '../components/AddToList'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Empty } from '../components/Empty'
import { Field } from '../components/Field'
import { FilterRow } from '../components/Filters'
import { Heading } from '../components/Heading'
import { ListCards, useListName } from '../components/ListCard'
import { ListForm } from '../components/ListForm'
import { Pages } from '../components/Pages'
import { Select } from '../components/Select'
import { Tabs } from '../components/Tabs'
import { listPath, type ListHead, type ListMenu } from '../lists'
import { useLoad } from '../useAction'
import { useFilters } from '../useFilters'

/** Własne listy, zapisane cudze i te, które inni pokazali. */
export function Lists({ user }: { user: User }) {
  const { t } = useTranslation()
  const { values, change, page, toPage } = useFilters(['tab', 'q', 'sort'] as const)
  const tab = values.tab.at(-1) === 'browse' ? 'browse' : 'mine'
  return (
    <>
      <Heading level={2} text={t('lists.title')} />
      <Tabs
        label={t('lists.title')}
        value={tab}
        options={[
          { value: 'mine', label: t('lists.tabs.mine') },
          { value: 'browse', label: t('lists.tabs.browse') },
        ]}
        onChange={(next) => change({ tab: next === 'browse' ? ['browse'] : [], q: [], sort: [] })}
      />
      {tab === 'mine' ? <Mine user={user} /> : <Browse q={values.q.at(-1) ?? ''} sort={values.sort.at(-1) === 'saved' ? 'saved' : 'newest'} page={page} onChange={change} onPage={toPage} />}
    </>
  )
}

function Mine({ user }: { user: User }) {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const nameOf = useListName()
  const { data, reload, alert } = useLoad<ListMenu>('/api/lists')
  const [adding, setAdding] = useState(false)
  if (!data) return alert || <p role="status">{t('lists.loading')}</p>
  const full = data.own.length >= data.limits.lists
  return (
    <>
      <p>{t('lists.intro')}</p>
      {full ? (
        <p>{t('lists.full', { count: data.limits.lists })}</p>
      ) : (
        <div>
          <Button type="button" aria-expanded={adding} onClick={() => setAdding(!adding)}>
            {t('lists.new')}
          </Button>
        </div>
      )}
      {adding && !full && (
        <Card>
          <ListForm
            author={user.displayName}
            submit={t('lists.create')}
            onSave={async (text) => {
              const { listId } = await api<{ listId: string }>('POST', '/api/lists', text)
              await navigate(listPath(listId))
            }}
          />
        </Card>
      )}
      <h3>{t('lists.own')}</h3>
      {data.own.length === 0 ? <Empty picture="empty" text={t('lists.noOwn')} /> : <ListCards lists={data.own} />}
      <h3>{t('lists.savedOnes')}</h3>
      {data.saved.length === 0 ? (
        <p>{t('lists.noSaved')}</p>
      ) : (
        <ListCards lists={data.saved}>
          {(list) => (
            <ListAction
              text={t('lists.unsave')}
              label={`${t('lists.unsave')}: ${nameOf(list)}`}
              action={async () => {
                await api('PUT', '/api/lists/saved', { listId: list.listId, saved: false })
                await reload()
              }}
            />
          )}
        </ListCards>
      )}
    </>
  )
}

interface BrowseProps {
  q: string
  sort: 'newest' | 'saved'
  page: number
  onChange: (next: { q?: string[]; sort?: string[] }, replace?: boolean) => void
  onPage: (page: number) => void
}

function Browse({ q, sort, page, onChange, onPage }: BrowseProps) {
  const { t } = useTranslation()
  const [typed, setTyped] = useState(q)
  useEffect(() => setTyped(q), [q])
  // Pytamy dopiero, gdy ktoś przestanie pisać.
  useEffect(() => {
    if (typed.trim() === q) return
    const timer = setTimeout(() => onChange({ q: typed.trim() ? [typed.trim()] : [] }, true), 300)
    return () => clearTimeout(timer)
  }, [typed])
  const { data, alert } = useLoad<{ total: number; page: number; pageSize: number; lists: ListHead[] }>(`/api/lists/browse?${new URLSearchParams({ q, sort, page: String(page) })}`, true)
  return (
    <>
      <p>{t('lists.browseHint')}</p>
      <FilterRow>
        <Field label={t('lists.search')} type="search" value={typed} maxLength={100} autoComplete="off" onChange={(event) => setTyped(event.target.value)} />
        <Select
          label={t('filters.sort')}
          value={sort}
          options={(['newest', 'saved'] as const).map((value) => ({ value, label: t(`lists.sorts.${value}`) }))}
          onChange={(event) => onChange({ sort: event.target.value === 'saved' ? ['saved'] : [] })}
        />
      </FilterRow>
      {alert}
      {data && <p role="status">{t('lists.count', { count: data.total })}</p>}
      {data?.total === 0 && <Empty picture="nothing" text={t(q ? 'lists.nothingFound' : 'lists.noShared')} />}
      {data && data.total > 0 && (
        <>
          <ListCards lists={data.lists} />
          <Pages list={data} onPage={onPage} />
        </>
      )}
    </>
  )
}
