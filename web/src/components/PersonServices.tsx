import { useTranslation } from 'react-i18next'
import { useServices } from '../subscriptions'
import { ServiceLogos } from './ServiceLogo'

/** Serwisy, które ta osoba pokazuje innym. Gdy nic nie pokazuje, nic tu nie ma i nie widać dlaczego. */
export function PersonServices({ person }: { person: string }) {
  const { t } = useTranslation()
  const services = useServices(person)
  if (!services?.length) return null
  return <ServiceLogos label={t('subscriptions.has')} services={services} />
}
