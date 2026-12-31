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
import { Disown, LinkActions } from '../components/LinkActions'
import { ListItem } from '../components/ListItem'
import { Section } from '../components/Section'
import { Select } from '../components/Select'
import { ServerIcon } from '../components/ServerIcon'
import { formatDate } from '../format'
import type { LinkedServer } from '../mine'
import { useAction, useLoad } from '../useAction'

/** Konta na serwerach Jellyfin i to, kto widzi moją historię. */
export function AccountLinks() {
  const { t, i18n } = useTranslation()
  const { data, reload, alert } = useLoad<{ servers: LinkedServer[] }>('/api/account/links')
  const own = data?.servers.filter((server) => server.name !== null) ?? []
  const past = data?.servers.flatMap((server) => server.past.map((link) => ({ ...link, name: server.name }))) ?? []
  const date = (value: string) => formatDate(value, i18n.language)
  // Tutaj, bo po połączeniu ostatniego serwera formularz znika.
  const [done, setDone] = useState(false)
  return (
    <>
      <Section id="links">
        <Heading level={2} text={t('links.title')} />
        {alert}
        {data && (
          <Card>
            <p>{t('links.hint')}</p>
            {own.length === 0 && <p>{t('links.noServers')}</p>}
            {own.map(({ instanceId, name, link }) => (
              <ListItem key={instanceId} name={name!} icon={<ServerIcon server={instanceId} />} state={<Badge tone={link ? 'good' : 'neutral'}>{t(link ? 'links.linked' : 'links.notLinked')}</Badge>}>
                {link && (
                  <>
                    <p>{t(link.byServer ? 'links.sinceByServer' : 'links.since', { date: date(link.linkedAt) })}</p>
                    <LinkActions linkId={link.linkId} onDone={reload} />
                  </>
                )}
              </ListItem>
            ))}
            {done && <p role="status">{t('links.done')}</p>}
            {own.some((server) => !server.link) && (
              <LinkCode
                onLinked={async () => {
                  setDone(true)
                  await reload()
                }}
              />
            )}
          </Card>
        )}
        {past.length > 0 && (
          <Card>
            <Heading level={3} text={t('links.past')} />
            <p>{t('links.pastHint')}</p>
            {past.map((link) => (
              <ListItem key={link.linkId} name={link.name ?? t('links.lostServer')} icon={<ServerIcon server={link.name} />} state={null}>
                <p>{t('links.since', { date: date(link.linkedAt) })}</p>
                <div>
                  <Disown linkId={link.linkId} text="links.erasePast" onDone={reload} />
                </div>
              </ListItem>
            ))}
          </Card>
        )}
      </Section>
      <OwnHistory onCleared={reload} />
    </>
  )
}

/** Najpierw kod, potem nazwa serwera do potwierdzenia. */
function LinkCode({ onLinked }: { onLinked: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const [found, setFound] = useState<{ code: string; name: string }>()
  if (found)
    return (
      <>
        <p role="status">
          <ServerIcon server={found.name} /><b>{t('links.confirm', { server: found.name })}</b> {t('links.confirmHint')}
        </p>
        <Actions>
          <Button
            disabled={busy}
            autoFocus
            onClick={() =>
              void run(async () => {
                await api('POST', '/api/account/links', { code: found.code })
                setFound(undefined)
                await onLinked()
              })
            }
          >
            {t('links.link')}
          </Button>
          <Button kind="link" onClick={() => setFound(undefined)}>
            {t('links.cancel')}
          </Button>
        </Actions>
        {alert}
      </>
    )
  return (
    <Form
      title={t('links.add')}
      submit={t('links.check')}
      action={async (data) => {
        const code = String(data.get('code'))
        const server = await api<{ name: string }>('POST', '/api/account/links/check', { code })
        setFound({ code, name: server.name })
      }}
    >
      <ol>
        <li>{t('links.step1')} <code>/Filmodex/polacz</code></li>
        <li>{t('links.step2')}</li>
        <li>{t('links.step3')}</li>
      </ol>
      <Field label={t('links.code')} hint={t('links.codeHint')} name="code" autoComplete="off" autoCapitalize="characters" spellCheck={false} maxLength={20} required />
    </Form>
  )
}

function OwnHistory({ onCleared }: { onCleared: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const visibility = useLoad<{ visibility: string }>('/api/history/visibility')
  const [notice, setNotice] = useState<string>()
  return (
    <Section id="history">
      <Heading level={2} text={t('mine.history')} />
      <Card>
        <Link to="/my-history">{t('mine.open')}</Link>
        {visibility.alert}
        {visibility.data && (
          <Select
            label={t('mine.visibility')}
            value={visibility.data.visibility}
            disabled={busy}
            options={['me', 'friends', 'everyone'].map((value) => ({ value, label: t(`mine.visible.${value}`) }))}
            onChange={(event) => {
              const { value } = event.target
              void run(async () => {
                await api('PUT', '/api/history/visibility', { visibility: value })
                await visibility.reload()
                setNotice('mine.visibilitySaved')
              })
            }}
          />
        )}
        <p>{t('mine.visibilityHint')}</p>
        <Button
          kind="danger"
          disabled={busy}
          onClick={() =>
            window.confirm(t('mine.clearConfirm')) &&
            void run(async () => {
              await api('DELETE', '/api/history')
              await onCleared()
              setNotice('mine.cleared')
            })
          }
        >
          {t('mine.clear')}
        </Button>
        <p>{t('mine.clearHint')}</p>
        {alert}
        {notice && <p role="status">{t(notice)}</p>}
      </Card>
    </Section>
  )
}
