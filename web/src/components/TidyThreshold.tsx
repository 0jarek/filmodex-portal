import { useTranslation } from 'react-i18next'
import { api } from '../api'
import type { TidyServer } from '../tidy'
import { useAction } from '../useAction'
import { FilterRow } from './Filters'
import { Select } from './Select'
import { ServerIcon } from './ServerIcon'

/** Od jakiej jakości plik jest w porządku. Każdy serwer ma własny próg. */
export function TidyThreshold({ servers, onChanged }: { servers: TidyServer[]; onChanged: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  return (
    <>
      <FilterRow>
        {servers.map((server) => (
          <Select
            key={server.instanceId}
            label={t('tidy.threshold', { server: server.name })}
            picture={<ServerIcon server={server.instanceId} />}
            value={String(server.lowBelow)}
            aria-disabled={busy}
            options={[['720', '720p'], ['1080', '1080p'], ['1440', '1440p'], ['2160', '4K']].map(([value, name]) => ({ value, label: t('tidy.below', { quality: name }) }))}
            onChange={(event) => {
              const lowBelow = Number(event.target.value)
              if (!busy) void run(async () => {
                await api('PUT', `/api/admin/tidy/settings/${server.instanceId}`, { lowBelow })
                await onChanged()
              })
            }}
          />
        ))}
      </FilterRow>
      {alert}
    </>
  )
}
