import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { nameOf } from '../together'
import { useAction } from '../useAction'
import { Card } from './Card'
import { Checkbox } from './Field'
import { Heading } from './Heading'

/** „Inni mogą mnie znaleźć”. Na stronie konta i na „Razem”. */
export function Findable({ name, findable, onSaved, children }: { name: string; findable: boolean; onSaved: () => Promise<void>; children?: ReactNode }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  return (
    <Card>
      <Heading level={3} text={t('together.findableTitle')} />
      <Checkbox
        label={t('together.findable')}
        checked={findable}
        aria-disabled={busy}
        onChange={(event) => {
          const { checked } = event.target
          if (busy) return
          void run(async () => {
            await api('PUT', '/api/together/findable', { enabled: checked })
            await onSaved()
          })
        }}
      />
      <p role="status">{t(findable ? 'together.findableOn' : 'together.findableOff')}</p>
      <p>
        {t('together.shownAs', { name: nameOf(t, name) })} {children ?? <Link to="/account">{t('together.changeName')}</Link>}
      </p>
      {alert}
    </Card>
  )
}
