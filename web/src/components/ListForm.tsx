import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { limits, visibilities, type ListHead, type Visibility } from '../lists'
import { Field, TextArea } from './Field'
import { Form } from './Form'
import { Select } from './Select'

export interface ListText {
  name: string
  description: string
  visibility: Visibility
}

/** Nazwa, opis i to, kto widzi listę. Zanim pierwszy raz zobaczą ją inni, portal mówi, że zobaczą też nazwę autora. */
export function ListForm({ list, author, submit, onSave }: { list?: ListHead; author: string; submit: string; onSave: (text: ListText) => Promise<void> }) {
  const { t } = useTranslation()
  const before = list?.visibility ?? 'me'
  const [visibility, setVisibility] = useState<Visibility>(before)
  return (
    <Form
      submit={submit}
      action={async (form) => {
        if (before === 'me' && visibility !== 'me' && !window.confirm(t(`lists.confirm.${visibility}`, { name: author }))) return
        await onSave({ name: form.get('name') as string, description: form.get('description') as string, visibility })
      }}
    >
      <Field label={t('lists.name')} name="name" defaultValue={list?.name ?? ''} maxLength={limits.name} autoComplete="off" required />
      <TextArea label={t('lists.description')} name="description" defaultValue={list?.description ?? ''} maxLength={limits.description} rows={3} />
      <Select
        label={t('lists.visibility')}
        value={visibility}
        options={visibilities.map((value) => ({ value, label: t(`lists.who.${value}`) }))}
        onChange={(event) => setVisibility(event.target.value as Visibility)}
      />
      <p>
        <small>{visibility === 'me' ? t('lists.meHint') : t('lists.othersHint', { name: author })}</small>
      </p>
    </Form>
  )
}
