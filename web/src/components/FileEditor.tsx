import { useId, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { complete, conditions, fields, fixed, groups, isComplete, isGroup, ops, valueName, type Condition, type FileServer, type Filter, type Group, type Values } from '../files'
import { useLoad } from '../useAction'
import { Actions } from './Actions'
import { Button } from './Button'
import { ChoiceFilter } from './ChoiceFilter'
import { Field } from './Field'
import styles from './FileEditor.module.css'
import { Select } from './Select'

interface Props {
  filter: Filter
  servers: FileServer[]
  max: number
  onChange: (filter: Filter) => void
}

const fresh = (): Condition => ({ field: 'audio', op: 'lacks', values: [] })

/** Filtr z warunków. Każda zmiana działa od razu, a niedokończony warunek czeka i niczego nie zawęża. */
export function FileEditor({ filter, servers, max, onChange }: Props) {
  const { t } = useTranslation()
  // Niedokończone warunki są tylko tutaj, bo adres i lista ich nie potrzebują.
  const [draft, setDraft] = useState(filter)
  const { data: values, alert } = useLoad<Values>('/api/admin/files/values')
  const set = (next: Filter) => {
    setDraft(next)
    onChange(complete(next))
  }
  const swap = (index: number, item: Condition | Group) => set({ ...draft, items: draft.items.map((old, place) => (place === index ? item : old)) })
  const without = <T,>(items: T[], index: number) => items.filter((_, place) => place !== index)
  const full = conditions(draft).length >= max
  const row = (item: Condition, change: (item: Condition) => void, remove: () => void) => <Row item={item} servers={servers} values={values} onChange={change} onRemove={remove} />

  return (
    <div role="group" aria-label={t('files.editor')} className={styles.editor}>
      {alert}
      <Match value={draft.match} label={t('files.match')} onChange={(match) => set({ ...draft, match })} />
      {draft.items.length === 0 && <p>{t('files.noConditions')}</p>}
      <ul className={styles.items}>
        {draft.items.map((item, index) => (
          <li key={index} className={isGroup(item) ? styles.group : undefined}>
            {isGroup(item) ? (
              <div role="group" aria-label={t('files.group')} className={styles.editor}>
                <Match value={item.match} label={t('files.matchGroup')} onChange={(match) => swap(index, { ...item, match })} />
                <ul className={styles.items}>
                  {item.items.map((inner, place) => (
                    <li key={place}>
                      {row(
                        inner,
                        (next) => swap(index, { ...item, items: item.items.map((old, at) => (at === place ? next : old)) }),
                        () => (item.items.length === 1 ? set({ ...draft, items: without(draft.items, index) }) : swap(index, { ...item, items: without(item.items, place) })),
                      )}
                    </li>
                  ))}
                </ul>
                <Actions>
                  <Button type="button" kind="secondary" disabled={full} onClick={() => swap(index, { ...item, items: [...item.items, fresh()] })}>
                    {t('files.addToGroup')}
                  </Button>
                  <Button type="button" kind="link" onClick={() => set({ ...draft, items: without(draft.items, index) })}>
                    {t('files.removeGroup')}
                  </Button>
                </Actions>
              </div>
            ) : (
              row(item, (next) => swap(index, next), () => set({ ...draft, items: without(draft.items, index) }))
            )}
          </li>
        ))}
      </ul>
      <Actions>
        <Button type="button" kind="secondary" disabled={full} onClick={() => set({ ...draft, items: [...draft.items, fresh()] })}>
          {t('files.add')}
        </Button>
        <Button type="button" kind="secondary" disabled={full} onClick={() => set({ ...draft, items: [...draft.items, { match: draft.match === 'all' ? 'any' : 'all', items: [fresh()] }] })}>
          {t('files.addGroup')}
        </Button>
      </Actions>
      {full && <p>{t('files.full', { count: max })}</p>}
      <p>
        <small>{t('files.unknownHint')}</small>
      </p>
    </div>
  )
}

function Match({ value, label, onChange }: { value: 'all' | 'any'; label: string; onChange: (value: 'all' | 'any') => void }) {
  const { t } = useTranslation()
  const name = useId()
  return (
    <div role="radiogroup" aria-label={label} className={styles.match}>
      <span>{label}</span>
      {(['all', 'any'] as const).map((match) => (
        <label key={match}>
          <input type="radio" name={name} checked={value === match} onChange={() => onChange(match)} />
          {t(`files.matches.${match}`)}
        </label>
      ))}
    </div>
  )
}

interface RowProps {
  item: Condition
  servers: FileServer[]
  values?: Values
  onChange: (item: Condition) => void
  onRemove: () => void
}

function Row({ item, servers, values, onChange, onRemove }: RowProps) {
  const { t, i18n } = useTranslation()
  const kind = fields[item.field]
  const name = t(`files.fields.${item.field}`)
  const input = (index: number, label: string, type: 'number' | 'date') => (
    <Field
      label={label}
      type={type}
      {...(type === 'number' && { min: item.op === 'lastDays' ? 1 : 0, step: item.op === 'lastDays' ? 1 : 'any', inputMode: 'decimal' as const })}
      value={item.values[index] ?? ''}
      onChange={(event) => onChange({ ...item, values: item.op === 'between' ? [0, 1].map((place) => (place === index ? event.target.value : (item.values[place] ?? ''))) : [event.target.value] })}
    />
  )
  const unit = t(`files.unit.${item.field}`, { defaultValue: '' })
  const value = (text: string) => (unit ? `${text} (${unit})` : text)
  const counts = new Map(values?.[item.field]?.map((option) => [option.value, option.count]))
  const options = () => {
    const known = item.field === 'server' ? servers.map((server) => server.instanceId) : item.field === 'library' ? servers.flatMap((server) => server.libraries.map((library) => `${server.instanceId}.${library.libraryId}`)) : (fixed[item.field] ?? [...counts.keys()])
    // Wybrana wartość zostaje na liście, nawet gdy żaden plik już jej nie ma.
    return [...new Set([...known, ...item.values])].map((option) => ({ value: option, label: valueName(t, i18n.language, item.field, option, servers, values), count: values && item.field !== 'reason' && item.field !== 'doubt' ? (counts.get(option) ?? 0) : counts.get(option) }))
  }
  return (
    <div role="group" aria-label={t('files.condition', { name })} className={styles.row}>
      <Select
        label={t('files.field')}
        value={item.field}
        options={Object.entries(groups).flatMap(([group, names]) => Object.keys(names).map((field) => ({ value: field, label: t(`files.fields.${field}`), group: t(`files.groups.${group}`) })))}
        onChange={(event) => onChange({ field: event.target.value, op: ops[fields[event.target.value]][0], values: [] })}
      />
      <Select
        label={t('files.op')}
        value={item.op}
        options={ops[kind].map((op) => ({ value: op, label: t([`files.ops.${kind}.${op}`, `files.ops.${op}`]) }))}
        onChange={(event) => {
          const op = event.target.value
          // Wybrane języki, gatunki i liczby zostają, o ile nowe porównanie ich używa.
          const same = isComplete({ ...item, op, values: item.values })
          onChange({ ...item, op, values: ['unknown', 'yes', 'no', 'belowLimit'].includes(op) || !same ? [] : kind === 'quality' && ['below', 'atLeast'].includes(op) ? item.values.slice(0, 1) : ['languages', 'choice', 'quality'].includes(kind) || op === 'between' ? item.values : item.values.slice(0, 1) })
        }}
      />
      {['unknown', 'yes', 'no', 'belowLimit'].includes(item.op) ? null : kind === 'number' ? (
        item.op === 'between' ? <>{input(0, value(t('files.from')), 'number')}{input(1, value(t('files.to')), 'number')}</> : input(0, value(t('files.value')), 'number')
      ) : kind === 'date' ? (
        input(0, t(item.op === 'lastDays' ? 'files.days' : 'files.day'), item.op === 'lastDays' ? 'number' : 'date')
      ) : kind === 'quality' && ['below', 'atLeast'].includes(item.op) ? (
        <Select label={t('files.value')} value={item.values[0] ?? ''} options={[{ value: '', label: t('files.choose') }, ...fixed.quality.map((quality) => ({ value: quality, label: quality }))]} onChange={(event) => onChange({ ...item, values: event.target.value ? [event.target.value] : [] })} />
      ) : (
        <ChoiceFilter
          label={t(item.op === 'only' || item.values.length < 2 ? 'files.value' : 'files.valueAny')}
          empty={t('files.choose')}
          options={options()}
          chosen={{ values: item.values, all: false, without: [] }}
          onChange={({ values: chosen }) => onChange({ ...item, values: chosen.slice(0, 20) })}
        />
      )}
      <Button type="button" kind="link" aria-label={t('files.removeCondition', { name })} onClick={onRemove}>
        {t('files.remove')}
      </Button>
      {!isComplete(item) && <small className={styles.wide}>{t('files.incomplete')}</small>}
      {['anyAudio', 'anySubtitles', 'best', 'language', 'reason'].includes(item.field) && <small className={styles.wide}>{t(`files.hints.${item.field}`)}</small>}
    </div>
  )
}
