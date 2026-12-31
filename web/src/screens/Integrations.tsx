import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { ImdbCard } from '../components/ImdbCard'
import { MdblistCard } from '../components/MdblistCard'
import { DataAgeCard } from '../components/DataAgeCard'
import { WikidataCard } from '../components/WikidataCard'
import { VodCard } from '../components/VodCard'
import { formatDate } from '../format'
import { KeyTest } from '../components/KeyTest'
import { PremiereCard } from '../components/PremiereCard'
import { RatingSignsCard } from '../components/RatingSignsCard'
import { SourceCard } from '../components/SourceCard'
import { Traffic } from '../components/Traffic'
import { serviceName } from '../ratings'
import { useAction, useLoad } from '../useAction'

interface State {
  mail: boolean
  google: boolean
  traffic: Record<string, boolean>
  keys: { service: string; hint: string | null; updatedAt: string | null }[]
}

const path = '/api/admin/integrations'

/** Co jest ustawione, a co nie. Zapisanych sekretów nie da się tu zobaczyć. */
export function Integrations() {
  const { t, i18n } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<State>(path)
  const [saves, setSaves] = useState(0)
  const savedAt = (key: string) => data?.keys.find(({ service }) => service === key)?.updatedAt
  const [tmdbKey, tvdbKey, pin, mdblistKey] = ['tmdb', 'tvdb', 'tvdb-pin', 'mdblist'].map(savedAt)
  const remove = (key: string) =>
    run(async () => {
      await api('DELETE', `${path}/${key}`)
      await reload()
    })
  const badge = (ready: boolean) => <Badge tone={ready ? 'good' : 'neutral'}>{t(ready ? 'integrations.set' : 'integrations.notSet')}</Badge>

  return (
    <>
      <Heading level={2} text={t('integrations.title')} />
      <p>{t('integrations.hint')}</p>
      {alert || loadAlert}
      {data && (
        <>
          <Card>
            <Heading level={3} text={t('mail.title')}>
              {badge(data.mail)}
            </Heading>
            <Link to="/mail">{t('integrations.change')}</Link>
          </Card>
          <Card>
            <Heading level={3} text={t('google.settings')}>
              {badge(data.google)}
            </Heading>
            <Link to="/settings/google">{t('integrations.change')}</Link>
          </Card>
          <VodCard key={`vod ${tmdbKey}`} onSaved={async () => setSaves(saves + 1)} />
          <PremiereCard key={`premieres ${tmdbKey} ${saves}`} />
          <SourceCard key={`tmdb ${tmdbKey} ${saves}`} service="tmdb" />
          <SourceCard key={`tvdb ${tvdbKey} ${pin}`} service="tvdb" />
          <DataAgeCard key={`age ${tmdbKey} ${tvdbKey} ${saves}`} />
          <ImdbCard onSaved={reload} />
          <WikidataCard onSaved={reload} />
          <MdblistCard key={`mdblist ${mdblistKey}`} />
          <RatingSignsCard />
          <p>{t('integrations.keysHint')}</p>
          {data.keys.map(({ service, hint, updatedAt }) => {
            if (service === 'tvdb-pin') return null
            const name = serviceName(service)
            return (
              <Card key={service + updatedAt}>
                <Heading level={3} text={name}>
                  {badge(updatedAt !== null)}
                </Heading>
                {updatedAt && <p>{t('integrations.saved', { hint, date: formatDate(updatedAt, i18n.language) })}</p>}
                {service === 'tvdb' && <p>{t('integrations.tvdbHint')}</p>}
                {service === 'mdblist' && <p>{t('integrations.mdblistHint')}</p>}
                <Form
                  submit={t('integrations.save')}
                  before={<KeyTest service={service} label={t('keyTest.typed')} value={() => (document.getElementById(`key-${service}`) as HTMLInputElement).value || ' '} />}
                  action={async (form) => {
                    await api('PUT', `${path}/${service}`, { value: form.get('value') })
                    await reload()
                  }}
                >
                  <Field label={t('integrations.newKey', { name })} id={`key-${service}`} name="value" type="password" autoComplete="off" required />
                </Form>
                {updatedAt && (
                  <Actions>
                    <KeyTest service={service} label={t('keyTest.saved')} />
                    <Button kind="danger" disabled={busy} onClick={() => void remove(service)}>
                      {t('integrations.remove', { name })}
                    </Button>
                  </Actions>
                )}
                {service === 'tvdb' && (
                  <details key={pin}>
                    <summary>{t('integrations.pin')}</summary>
                    {pin && <p>{t('integrations.pinSaved')}</p>}
                    <Form
                      submit={t('integrations.savePin')}
                      action={async (form) => {
                        await api('PUT', `${path}/tvdb-pin`, { value: form.get('value') })
                        await reload()
                      }}
                    >
                      <Field label="PIN" hint={t('integrations.pinHint')} name="value" type="password" autoComplete="off" required />
                    </Form>
                    {pin && (
                      <Button kind="danger" disabled={busy} onClick={() => void remove('tvdb-pin')}>
                        {t('integrations.removePin')}
                      </Button>
                    )}
                  </details>
                )}
              </Card>
            )
          })}
          <Traffic traffic={data.traffic} />
        </>
      )}
    </>
  )
}
