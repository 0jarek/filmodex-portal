import { useTranslation } from 'react-i18next'
import { languages } from '../i18n'
import styles from './LanguageSelect.module.css'

export function LanguageSelect() {
  const { t, i18n } = useTranslation()
  return (
    <label className={styles.language}>
      {t('language')}
      <select value={i18n.language} onChange={(event) => void i18n.changeLanguage(event.target.value)}>
        {languages.map((language) => (
          <option key={language} value={language}>
            {language.toUpperCase()}
          </option>
        ))}
      </select>
    </label>
  )
}
