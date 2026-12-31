import { useTranslation } from 'react-i18next'

export const isPublicAddress = (publicUrl: string) => window.location.origin === publicUrl

/** Passkeys i Google działają tylko pod adresem z konfiguracji portalu. */
export function AddressHint({ publicUrl }: { publicUrl: string }) {
  const { t } = useTranslation()
  if (isPublicAddress(publicUrl)) return null
  return (
    <p>
      {t('addressHint')} <a href={publicUrl}>{publicUrl}</a>
    </p>
  )
}
