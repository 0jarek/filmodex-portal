import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api'
import { Card } from '../components/Card'
import { Checkbox, Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'

/** Zmiana adresu i usunięcie konta. Obie rzeczy wymagają potwierdzenia tożsamości, tak jak zabezpieczenia. */
export function OwnAccountChanges(props: { confirmed: boolean; canMail: boolean; onDeleted: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const [sentTo, setSentTo] = useState<string>()
  return (
    <>
      <Card>
        {!props.canMail || !props.confirmed ? (
          <>
            <Heading level={3} text={t('emailChange.title')} />
            <p>{t(props.canMail ? 'account.confirmFirst' : 'emailChange.noMail')}</p>
          </>
        ) : (
          <Form
            title={t('emailChange.title')}
            submit={t('emailChange.submit')}
            action={async (data) => {
              await api('POST', '/api/account/email', { email: data.get('newEmail'), language: i18n.language })
              setSentTo(String(data.get('newEmail')))
            }}
          >
            <p>{t('emailChange.hint')}</p>
            <Field label={t('emailChange.new')} name="newEmail" type="email" autoComplete="email" required />
            {sentTo && <p role="status">{t('emailChange.sent', { email: sentTo })}</p>}
          </Form>
        )}
      </Card>
      <Card>
        {props.confirmed ? (
          <Form
            title={t('deleteAccount.title')}
            submit={t('deleteAccount.submit')}
            action={async () => {
              await api('DELETE', `/api/account?lang=${i18n.language}`)
              await props.onDeleted()
            }}
          >
            <p>{t('deleteAccount.hint')}</p>
            <Checkbox label={t('deleteAccount.agree')} required />
          </Form>
        ) : (
          <>
            <Heading level={3} text={t('deleteAccount.title')} />
            <p>{t('account.confirmFirst')}</p>
          </>
        )}
      </Card>
    </>
  )
}
