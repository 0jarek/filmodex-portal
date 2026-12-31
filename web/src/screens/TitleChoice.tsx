import { useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Form } from '../components/Form'
import modes from '../components/ScanFields.module.css'
import { Section } from '../components/Section'
import { useLoad } from '../useAction'
import styles from './TitleChoice.module.css'

const versions = ['pl', 'en', 'original'] as const
type Version = (typeof versions)[number]

/** W jakiej kolejności portal wybiera wersję tytułu: na stronie, w mailach i w kalendarzu, na każdym urządzeniu. */
export function TitleChoice() {
  const { data, reload, alert } = useLoad<{ order: Version[] | null }>('/api/account/titles')
  if (!data) return alert || null
  return <Choice saved={data.order} reload={reload} />
}

function Choice({ saved, reload }: { saved: Version[] | null; reload: () => Promise<unknown> }) {
  const { t, i18n } = useTranslation()
  const [own, setOwn] = useState(saved !== null)
  const [order, setOrder] = useState<Version[]>(saved ?? [...versions])
  const [said, setSaid] = useState('')
  const list = useRef<HTMLOListElement>(null)
  const name = (version: Version) => t(`titleChoice.versions.${version}`)

  const move = (version: Version, step: 1 | -1) => {
    const from = order.indexOf(version)
    const to = from + step
    if (to < 0 || to >= order.length) return
    const next = order.filter((item) => item !== version)
    next.splice(to, 0, version)
    setOrder(next)
    setSaid(t('titleChoice.moved', { version: name(version), place: to + 1 }))
    // Przestawiony wiersz gubi fokus, a kolejne naciśnięcie ma trafić w ten sam przycisk.
    requestAnimationFrame(() => list.current?.querySelector<HTMLElement>(`[data-move="${version}${step}"]`)?.focus())
  }

  return (
    <Section id="titles">
      <Card>
        <Form
          title={t('titleChoice.title')}
          submit={t('titleChoice.save')}
          action={async () => {
            setSaid('')
            await api('PUT', '/api/account/titles', { order: own ? order : null, language: i18n.language })
            await reload()
            setSaid(t('titleChoice.saved'))
          }}
        >
          <fieldset className={modes.modes}>
            <legend>{t('titleChoice.label')}</legend>
            {[false, true].map((mode) => (
              <label key={String(mode)}>
                <input type="radio" name="titles" checked={own === mode} onChange={() => setOwn(mode)} />
                <span>
                  <b>{t(mode ? 'titleChoice.own' : 'titleChoice.portal')}</b>
                  <small>{t(mode ? 'titleChoice.ownHint' : 'titleChoice.portalHint')}</small>
                </span>
              </label>
            ))}
          </fieldset>
          {own && (
            <ol ref={list} className={styles.order} aria-label={t('titleChoice.order')}>
              {order.map((version, index) => (
                <li key={version}>
                  <b>{index + 1}</b>
                  <span>{name(version)}</span>
                  {([-1, 1] as const).map((step) => (
                    <Button
                      key={step}
                      type="button"
                      kind="secondary"
                      data-move={`${version}${step}`}
                      aria-disabled={(step < 0 ? index === 0 : index === order.length - 1) || undefined}
                      aria-label={t(step < 0 ? 'titleChoice.up' : 'titleChoice.down', { version: name(version) })}
                      onClick={() => move(version, step)}
                    >
                      {step < 0 ? '▴' : '▾'}
                    </Button>
                  ))}
                </li>
              ))}
            </ol>
          )}
          <p role="status">{said}</p>
        </Form>
      </Card>
    </Section>
  )
}
