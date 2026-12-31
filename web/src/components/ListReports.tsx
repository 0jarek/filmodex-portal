import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { listPath, type ListHead } from '../lists'
import { useLoad } from '../useAction'
import { Actions } from './Actions'
import { ListAction } from './AddToList'
import { Badge } from './Badge'
import { Card } from './Card'
import { Field } from './Field'
import { Form } from './Form'
import { Heading } from './Heading'
import { Section } from './Section'
import { Select } from './Select'

interface Reported {
  list: ListHead
  /** Tylko powody i liczby. Kto zgłosił, nie wie nikt. */
  reports: { reason: string; count: number }[]
  /** Autor zmienił coś po ukryciu. */
  changed: boolean
}

/** Zgłoszone i ukryte listy publiczne. Prywatnych i dla znajomych moderator tu nie zobaczy. */
export function ListReports() {
  const { t } = useTranslation()
  const { data, reload, alert } = useLoad<{ lists: Reported[] }>('/api/admin/lists')
  return (
    <Section id="lists">
      <Heading level={3} text={t('lists.queue.title')} />
      <p>{t('lists.queue.hint')}</p>
      {alert}
      {data?.lists.length === 0 && <p>{t('lists.queue.empty')}</p>}
      {data?.lists.map((row) => (
        <Decision key={`${row.list.listId} ${row.list.hidden?.at}`} row={row} onDone={reload} />
      ))}
    </Section>
  )
}

function Decision({ row: { list, reports, changed }, onDone }: { row: Reported; onDone: () => Promise<void> }) {
  const { t } = useTranslation()
  const [hide, setHide] = useState<'list' | 'text'>('text')
  const decide = async (what: string | null, reason?: string) => {
    await api('PUT', '/api/admin/lists', { listId: list.listId, hide: what, reason })
    await onDone()
  }
  return (
    <Card>
      <Heading level={4} text={list.name ?? t('lists.noName')}>
        {list.hidden && <Badge tone="danger">{t(`lists.hidden.${list.hidden.what}`)}</Badge>}
        {changed && <Badge>{t('lists.queue.changed')}</Badge>}
      </Heading>
      <p>
        {t('lists.by', { name: list.author.name || t('together.noName') })} · <Link to={listPath(list.listId)}>{t('lists.open')}</Link>
      </p>
      {list.description && <p>{list.description}</p>}
      {reports.length > 0 && <p>{t('lists.queue.reports', { reasons: reports.map((report) => `${t(`lists.reasons.${report.reason}`)} (${report.count})`).join(', ') })}</p>}
      {list.hidden && <p>{t('lists.reason', { reason: list.hidden.reason })}</p>}
      <Form submit={t('lists.queue.hide')} action={async (form) => decide(hide, form.get('reason') as string)}>
        <Select
          label={t('lists.queue.what')}
          value={hide}
          options={(['text', 'list'] as const).map((value) => ({ value, label: t(`lists.queue.${value}`) }))}
          onChange={(event) => setHide(event.target.value as 'list' | 'text')}
        />
        <Field label={t('lists.queue.reason')} name="reason" maxLength={300} autoComplete="off" required hint={t('lists.queue.reasonHint')} />
      </Form>
      <Actions>
        {/* Bez zgłoszeń i ukrycia lista nie jest już sprawą moderatora. */}
        <ListAction text={t(list.hidden ? 'lists.queue.show' : 'lists.queue.keep')} action={() => decide(null)} />
      </Actions>
    </Card>
  )
}
