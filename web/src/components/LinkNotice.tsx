import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import type { LinkedServer } from '../mine'
import { useAction } from '../useAction'
import { Button } from './Button'
import { Card } from './Card'
import { LinkActions } from './LinkActions'
import { ServerIcon } from './ServerIcon'

/** Powiadomienie, że konto połączył administrator Jellyfina. Zostaje, dopóki osoba go nie zamknie albo nie rozłączy konta. */
export function LinkNotice({ screen }: { screen: string }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const [servers, setServers] = useState<LinkedServer[]>([])
  const load = async () => setServers((await api<{ servers: LinkedServer[] }>('GET', '/api/account/links')).servers)
  useEffect(() => void load().catch(() => undefined), [screen])
  const news = servers.filter((server) => server.link?.notice)
  // Na ekranie konta te same przyciski są przy serwerze.
  if (news.length === 0) return null
  return news.map(({ instanceId, name, link }) => (
    <Card key={instanceId}>
      <p role="status">
        <ServerIcon server={instanceId} /><b>{t('links.notice', { server: name ?? '' })}</b> {t('links.noticeText')}
      </p>
      <Button
        disabled={busy}
        onClick={() =>
          void run(async () => {
            await api('POST', `/api/account/links/${link!.linkId}/notice`, {})
            await load()
          })
        }
      >
        {t('links.noticeOk')}
      </Button>
      <LinkActions linkId={link!.linkId} onDone={load} />
      {alert}
    </Card>
  ))
}
