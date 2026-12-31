import { useTranslation } from 'react-i18next'
import { findSkin, skinName, skins } from '../skins'
import { Form } from './Form'
import styles from './SkinPicker.module.css'

interface Props {
  title: string
  value: string | null
  /** Domyślna skórka portalu. Podana dodaje wybór „taka jak w portalu”. */
  standard?: string
  onSave: (skin: string | null) => Promise<void>
}

/** Wybór skórki. Każda próbka ma kolory i krój swojej skórki. */
export function SkinPicker({ title, value, standard, onSave }: Props) {
  const { t, i18n } = useTranslation()
  const name = (id: string) => skinName(findSkin(id), i18n.language)
  const sorted = skins.map((skin) => ({ id: skin.id, label: name(skin.id) })).sort((a, b) => a.label.localeCompare(b.label, i18n.language))
  const options = [...(standard ? [{ id: '', label: t('skin.standard', { name: name(standard) }) }] : []), ...sorted]
  return (
    <Form title={title} submit={t('skin.save')} action={(data) => onSave(String(data.get('skin')) || null)}>
      <div role="radiogroup" aria-label={title} className={styles.options}>
        {options.map(({ id, label }) => (
          <label key={id} className={styles.option} data-skin={id || findSkin(standard).id}>
            <input type="radio" name="skin" value={id} defaultChecked={id === (value === null ? '' : findSkin(value).id)} />
            <span>{label}</span>
          </label>
        ))}
      </div>
    </Form>
  )
}
