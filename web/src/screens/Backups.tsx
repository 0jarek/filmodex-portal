import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { ListItem } from '../components/ListItem'
import { Checkbox, Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { Message } from '../components/Message'
import { Select } from '../components/Select'
import { formatBytes, formatDate } from '../format'
import { useAction, useLoad } from '../useAction'

interface Plan {
  enabled: boolean
  /** 1 to poniedziałek, a null oznacza codziennie. */
  weekday: number | null
  hour: number
  minute: number
  timeZone: string
  daily: number
  weekly: number
  monthly: number
}

interface Run {
  runId: string
  kind: 'schedule' | 'manual'
  status: 'queued' | 'running' | 'done' | 'failed'
  error: string | null
  bytes: number | null
  createdAt: string
  removedAt: string | null
  pictures: number | null
  picturesMissing: number | null
}

interface State {
  pictures: { kind: 'folder' | 's3'; problem: string | null; count: number; bytes: number; waiting: number }
  settings: Plan
  folder: { status: 'ok' | 'unconfirmed' | 'missing' | 'changed' | 'readonly' | 'stalled'; freeBytes: number | null; totalBytes: number | null; sameDisk: boolean; accepting: boolean }
  problem: string | null
  nextAt: string | null
  keysSaved: boolean
  runs: Run[]
}

const path = '/api/admin/backups'
const tones = { queued: 'neutral', running: 'neutral', done: 'good', failed: 'danger' } as const

/** Automatyczne kopie. Ścieżki folderu, pobierania i odtwarzania celowo tu nie ma. */
export function Backups() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<State>(path)
  const [saved, setSaved] = useState(false)
  const working = data?.runs.some(({ status }) => status === 'queued' || status === 'running') ?? false
  const waiting = working || (data?.folder.accepting ?? false)

  useEffect(() => {
    if (!waiting) return
    const timer = setInterval(() => void reload().catch(() => undefined), 3000)
    return () => clearInterval(timer)
  }, [waiting])

  const send = (action: string) =>
    run(async () => {
      try {
        await api('POST', `${path}/${action}`, {})
      } finally {
        await reload()
      }
    })

  const removed = data?.runs.filter((copy) => copy.removedAt) ?? []
  const entry = (copy: Run) => (
    <ListItem
      key={copy.runId}
      name={formatDate(copy.createdAt, i18n.language)}
      state={<Badge tone={copy.removedAt ? 'neutral' : tones[copy.status]}>{t(copy.removedAt ? 'backups.removed' : `backups.statuses.${copy.status}`)}</Badge>}
    >
      <small>{[t(`backups.kinds.${copy.kind}`), copy.bytes !== null && formatBytes(copy.bytes, i18n.language), copy.pictures !== null && t('backups.pictures.inCopy', { count: copy.pictures })].filter(Boolean).join(' · ')}</small>
      {copy.picturesMissing !== null && copy.picturesMissing > 0 && <p>{t('backups.pictures.missing', { count: copy.picturesMissing })}</p>}
      {copy.error && <p>{t([`backups.problems.${copy.error}`, 'backups.problems.dump_failed'])}</p>}
    </ListItem>
  )

  return (
    <>
      <Heading level={2} text={t('backups.title')}>
        {data && <Badge tone={!data.settings.enabled ? 'neutral' : data.problem ? 'danger' : 'good'}>{t(data.settings.enabled ? 'backups.on' : 'backups.off')}</Badge>}
      </Heading>
      <p>{t('backups.hint')}</p>
      {alert || loadAlert}
      {data && (
        <>
          {data.problem && <Message kind="warning">{t([`backups.problems.${data.problem}`, 'backups.problems.dump_failed'])}</Message>}
          {data.nextAt && <p>{t('backups.next', { date: formatDate(data.nextAt, i18n.language) })}</p>}
          <Folder folder={data.folder} busy={busy} accept={() => void send('folder')} />
          {!data.keysSaved && (
            <Card>
              <h3>{t('backups.keys')}</h3>
              <Message kind="warning">{t('backups.keysText')}</Message>
              <p>
                <code>secrets/api_encryption_keys</code>
                <br />
                <code>secrets/worker_encryption_key</code>
              </p>
              <Button kind="secondary" disabled={busy} onClick={() => void send('keys')}>
                {t('backups.keysSaved')}
              </Button>
            </Card>
          )}
          <Settings
            plan={data.settings}
            free={data.folder.freeBytes}
            saved={saved}
            onSave={async (plan) => {
              setSaved(false)
              await api('PUT', path, plan)
              setSaved(true)
              await reload()
            }}
          />
          <Card>
            <Heading level={3} text={t('backups.list')}>
              <Button kind="secondary" disabled={busy || working || data.folder.status !== 'ok'} onClick={() => void send('run')}>
                {t('backups.now')}
              </Button>
            </Heading>
            {data.runs.length === 0 && <p>{t('backups.none')}</p>}
            {data.runs.filter((copy) => !copy.removedAt).map(entry)}
            {removed.length > 0 && (
              <details>
                <summary>{t('backups.removedList', { count: removed.length })}</summary>
                {removed.map(entry)}
              </details>
            )}
          </Card>
          <Pictures pictures={data.pictures} />
          <p>{t('backups.restore')}</p>
        </>
      )}
    </>
  )
}

/** Gdzie portal trzyma okładki i zdjęcia. Miejsce wybiera się przy wdrożeniu, więc tu jest tylko jego stan. */
function Pictures({ pictures }: { pictures: State['pictures'] }) {
  const { t, i18n } = useTranslation()
  return (
    <Card>
      <Heading level={3} text={t('backups.pictures.title')}>
        <Badge tone={pictures.problem ? 'danger' : 'good'}>{t(pictures.problem ? 'backups.pictures.broken' : 'backups.pictures.works')}</Badge>
      </Heading>
      <p>
        {t(`backups.pictures.kinds.${pictures.kind}`)} {t('backups.pictures.size', { count: pictures.count, size: formatBytes(pictures.bytes, i18n.language) })}
      </p>
      {pictures.waiting > 0 && <p>{t('backups.pictures.moving', { count: pictures.waiting })}</p>}
      {pictures.problem && <Message kind="warning">{t([`backups.pictures.problems.${pictures.problem}`, 'backups.pictures.problems.unavailable'])}</Message>}
    </Card>
  )
}

function Folder({ folder, busy, accept }: { folder: State['folder']; busy: boolean; accept: () => void }) {
  const { t, i18n } = useTranslation()
  const { status, freeBytes, totalBytes } = folder
  const size = (bytes: number) => formatBytes(bytes, i18n.language)
  return (
    <Card>
      <Heading level={3} text={t('backups.folder')}>
        <Badge tone={status === 'ok' ? 'good' : status === 'unconfirmed' ? 'neutral' : 'danger'}>{t(`backups.folders.${status}.name`)}</Badge>
      </Heading>
      {freeBytes !== null && totalBytes !== null && <p>{t('backups.space', { free: size(freeBytes), total: size(totalBytes) })}</p>}
      {folder.sameDisk && <Message kind="warning">{t('backups.sameDisk')}</Message>}
      <p>{t(`backups.folders.${status}.text`)}</p>
      {status !== 'ok' && status !== 'readonly' && status !== 'stalled' && (
        <Button kind={status === 'unconfirmed' ? 'primary' : 'secondary'} disabled={busy || folder.accepting} onClick={accept}>
          {t(folder.accepting ? 'backups.accepting' : 'backups.accept')}
        </Button>
      )}
    </Card>
  )
}

/** Podgląd liczy serwer tym samym kodem, który potem usuwa kopie. */
function Settings({ plan, free, saved, onSave }: { plan: Plan; free: number | null; saved: boolean; onSave: (plan: Plan) => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const [draft, setDraft] = useState(plan)
  const [preview, setPreview] = useState<{ count: number; oldest: string; bytes: number | null; toRemove: number }>()
  const change = (values: Partial<Plan>) => setDraft({ ...draft, ...values })
  const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone || plan.timeZone

  useEffect(() => {
    let current = true
    const timer = setTimeout(
      () =>
        void api<typeof preview>('POST', `${path}/preview`, { ...draft, timeZone }).then(
          (data) => current && setPreview(data),
          // Niedokończona liczba w polu: czekamy na poprawną.
          () => current && setPreview(undefined),
        ),
      300,
    )
    return () => {
      current = false
      clearTimeout(timer)
    }
  }, [draft, timeZone])

  const day = (weekday: number) => new Date(2024, 0, weekday).toLocaleDateString(i18n.language, { weekday: 'long' })
  const number = (name: 'daily' | 'weekly' | 'monthly', min: number) => (
    <Field label={t(`backups.${name}`)} type="number" min={min} max={60} required value={Number.isNaN(draft[name]) ? '' : draft[name]} onChange={(event) => change({ [name]: event.target.valueAsNumber })} />
  )
  const pad = (value: number) => String(value).padStart(2, '0')

  return (
    <Card>
      <Form title={t('backups.settings')} submit={t('backups.save')} action={() => onSave({ ...draft, timeZone })}>
        <Checkbox label={t('backups.enabled')} checked={draft.enabled} onChange={(event) => change({ enabled: event.target.checked })} />
        <Select
          label={t('backups.frequency')}
          value={draft.weekday ?? ''}
          onChange={(event) => change({ weekday: event.target.value === '' ? null : Number(event.target.value) })}
          options={[{ value: '', label: t('backups.everyDay') }, ...[1, 2, 3, 4, 5, 6, 7].map((weekday) => ({ value: String(weekday), label: t('backups.everyWeek', { day: day(weekday) }) }))]}
        />
        <Field
          label={t('backups.time')}
          hint={timeZone.replaceAll('_', ' ')}
          type="time"
          required
          value={`${pad(draft.hour)}:${pad(draft.minute)}`}
          onChange={(event) => {
            const [hour, minute] = event.target.value.split(':').map(Number)
            if (minute !== undefined) change({ hour, minute })
          }}
        />
        <p>{t('backups.rotation')}</p>
        {number('daily', 1)}
        {number('weekly', 0)}
        {number('monthly', 0)}
        <div role="status">
          {preview && (
            <>
              <p>
                {t('backups.preview', { count: preview.count, date: formatDate(preview.oldest, i18n.language) })}{' '}
                {preview.bytes !== null ? t('backups.previewSize', { size: formatBytes(preview.bytes, i18n.language) }) : t('backups.previewUnknown')}
              </p>
              {preview.toRemove > 0 && <p>{t('backups.previewRemoved', { count: preview.toRemove })}</p>}
              {preview.bytes !== null && free !== null && preview.bytes > free && <p>{t('backups.previewTooBig')}</p>}
            </>
          )}
          {saved && <p>{t('backups.saved')}</p>}
        </div>
      </Form>
    </Card>
  )
}
