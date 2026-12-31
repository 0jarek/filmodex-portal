import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { nameOf, type PersonName } from '../together'
import { useAction } from '../useAction'
import { Button } from './Button'

/** Przycisk przy osobie. Z pytaniem działa dopiero po potwierdzeniu, a czytnik ekranu słyszy też, o kogo chodzi. */
export function PersonButton(props: { person: PersonName; text: string; ask?: string; kind?: 'primary' | 'secondary' | 'danger' | 'link'; action: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const name = nameOf(t, props.person.name)
  return (
    <>
      <Button kind={props.kind ?? 'secondary'} disabled={busy} aria-label={`${t(props.text)}: ${name}`} onClick={() => (!props.ask || window.confirm(t(props.ask, { name }))) && void run(props.action)}>
        {t(props.text)}
      </Button>
      {alert}
    </>
  )
}

export function BlockButton({ person, onDone }: { person: PersonName; onDone: () => Promise<void> }) {
  return (
    <PersonButton
      person={person}
      text="together.block"
      ask="together.blockConfirm"
      kind="link"
      action={async () => {
        await api('POST', '/api/friends/block', { personId: person.personId })
        await onDone()
      }}
    />
  )
}
