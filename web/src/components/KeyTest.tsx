import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { useAction } from '../useAction'
import { Button } from './Button'
import { serviceName } from '../ratings'

const attempts = 20

/** Test klucza. Sprawdza go worker, więc na wynik czekamy kilka sekund. */
export function KeyTest({ service, label, value }: { service: string; label: string; value?: () => string }) {
  const { t } = useTranslation()
  const path = `/api/admin/integrations/${service}/tests`
  const { busy, run, alert } = useAction()
  const [result, setResult] = useState<string>()
  const test = () =>
    run(async () => {
      setResult(undefined)
      const { testId } = await api<{ testId: string }>('POST', path, { value: value?.() })
      for (let attempt = 0; attempt < attempts; attempt++) {
        await new Promise((resolve) => setTimeout(resolve, 1000))
        const answer = await api<{ result: string | null }>('GET', `${path}/${testId}`)
        if (answer.result) return setResult(answer.result)
      }
      setResult('no_answer')
    })
  return (
    <>
      <Button type="button" kind="secondary" disabled={busy} onClick={() => void test()}>
        {label}
      </Button>
      {alert}
      <span role="status">{busy ? t('keyTest.running') : result && t(`keyTest.${result}`, { service: serviceName(service) })}</span>
    </>
  )
}
