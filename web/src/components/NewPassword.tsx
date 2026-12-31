import { useTranslation } from 'react-i18next'
import { ApiError } from '../api'
import { Field } from './Field'

/** Nowe hasło wpisane dwa razy. */
export function NewPassword() {
  const { t } = useTranslation()
  return (
    <>
      <Field label={t('newPassword.label')} hint={t('newPassword.hint')} name="password" type="password" autoComplete="new-password" minLength={12} maxLength={128} required />
      <Field label={t('newPassword.repeat')} name="repeat" type="password" autoComplete="new-password" required />
    </>
  )
}

/** Hasło z formularza. Przy różnych hasłach przerywa zapis komunikatem. */
export function readPassword(data: FormData) {
  if (data.get('password') !== data.get('repeat')) throw new ApiError(0, 'password_mismatch')
  return data.get('password')
}
