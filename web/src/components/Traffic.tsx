import { useTranslation } from 'react-i18next'
import { Badge } from './Badge'
import { Card } from './Card'
import { ListItem } from './ListItem'

/** Wszystkie miejsca w Internecie, z którymi łączy się portal. Pełny opis jest w podręczniku administratora. */
export function Traffic({ traffic }: { traffic: Record<string, boolean> }) {
  const { t } = useTranslation()
  return (
    <Card>
      <h3>{t('traffic.title')}</h3>
      <p>{t('traffic.hint')}</p>
      {Object.entries(traffic).map(([place, active]) => (
        <ListItem key={place} name={t(`traffic.places.${place}.name`)} state={<Badge tone={active ? 'good' : 'neutral'}>{t(active ? 'traffic.on' : 'traffic.off')}</Badge>}>
          <p>{t(`traffic.places.${place}.text`)}</p>
        </ListItem>
      ))}
    </Card>
  )
}
