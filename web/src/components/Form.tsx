import type { FormEvent, ReactNode } from 'react'
import { useAction } from '../useAction'
import { Actions } from './Actions'
import { Button } from './Button'
import styles from './Form.module.css'

/** Formularz z przyciskiem zapisu. `before` to przyciski, których używa się przed zapisem. */
export function Form(props: { title?: string; submit: string; before?: ReactNode; action: (data: FormData) => Promise<void>; children: ReactNode }) {
  const { busy, run, alert } = useAction()

  function onSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    void run(() => props.action(data))
  }

  return (
    <form onSubmit={onSubmit} className={styles.form}>
      {props.title && <h2>{props.title}</h2>}
      {props.children}
      {alert}
      <Actions>
        {props.before}
        <Button disabled={busy}>{props.submit}</Button>
      </Actions>
    </form>
  )
}
