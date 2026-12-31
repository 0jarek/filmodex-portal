import { useId, useState, type InputHTMLAttributes } from 'react'
import { useTranslation } from 'react-i18next'
import buttons from './Button.module.css'
import styles from './FileField.module.css'

/** Wybór pliku z własnym przyciskiem w języku portalu. Pole przeglądarki zostaje pod spodem, więc klawiatura i czytnik działają jak zwykle. */
export function FileField({ label, hint, onPick, ...input }: Omit<InputHTMLAttributes<HTMLInputElement>, 'type' | 'onChange'> & { label: string; hint?: string; onPick: (file: File | undefined) => void }) {
  const { t } = useTranslation()
  const id = useId()
  const [name, setName] = useState<string>()
  return (
    <div className={styles.field}>
      <label className={`${buttons.button} ${buttons.secondary} ${styles.button}`}>
        {label}
        <input
          {...input}
          type="file"
          aria-describedby={hint && id}
          onChange={(event) => {
            const file = event.target.files?.[0]
            setName(file?.name)
            onPick(file)
          }}
        />
      </label>
      <span className={styles.name}>{name ?? t('file.none')}</span>
      {hint && <small id={id}>{hint}</small>}
    </div>
  )
}
