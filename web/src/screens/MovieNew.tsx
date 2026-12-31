import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router'
import { api } from '../api'
import { Card } from '../components/Card'
import { MovieFields } from '../components/DecisionForm'
import { Checkbox } from '../components/Field'
import { Form } from '../components/Form'
import { Select } from '../components/Select'

export function MovieNew() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  return (
    <Card>
      <Form
        title={t('edit.newMovie')}
        submit={t('edit.add')}
        action={async (data) => {
          const { mediaId } = await api<{ mediaId: string }>('POST', '/api/admin/movies', {
            type: data.get('type'),
            title: data.get('title'),
            language: data.get('language'),
            year: Number(data.get('year')) || null,
            announcement: data.get('announcement') === 'on',
            ids: { imdb: data.get('imdb'), tmdb: data.get('tmdb'), tvdb: data.get('tvdb') },
          })
          await navigate(`/movies/${mediaId}/edit`)
        }}
      >
        <p>{t('edit.newHint')}</p>
        <Select label={t('kinds.choose')} name="type" options={['movie', 'series'].map((value) => ({ value, label: t(`kinds.one.${value}`) }))} />
        <MovieFields />
        <Checkbox label={t('edit.announcement')} name="announcement" />
      </Form>
    </Card>
  )
}
