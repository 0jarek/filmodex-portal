import { useTranslation } from 'react-i18next'
import { useNewVersion } from '../pwa'
import { Button } from './Button'
import styles from './NewVersion.module.css'

/** Po wdrożeniu nowej wersji otwarta strona jest stara. Nie przerywa pracy: bez role="alert" i nigdy przy wypełnianym formularzu. */
export function NewVersion({ screen }: { screen: string }) {
  const { t } = useTranslation()
  const { ready, refresh } = useNewVersion(screen)
  // Obszar jest zawsze, bo czytnik ekranu ogłasza dopiero zmianę w nim.
  return (
    <div role="status" className={ready ? styles.bar : undefined}>
      {ready && (
        <>
          {t('install.newVersion')}{' '}
          <Button kind="link" onClick={refresh}>
            {t('install.refresh')}
          </Button>
        </>
      )}
    </div>
  )
}
