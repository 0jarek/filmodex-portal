import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useParams } from 'react-router'
import { api, type Group } from '../api'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Cover } from '../components/Cover'
import { DecisionForm } from '../components/DecisionForm'
import { Field } from '../components/Field'
import { FileField } from '../components/FileField'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { HistoryList } from '../components/HistoryList'
import { Select } from '../components/Select'
import { ServerName } from '../components/ServerIcon'
import { SourceDetails } from '../components/Sources'
import { countryName, languageName } from '../format'
import { useAction, useLoad } from '../useAction'
import styles from './MovieEdit.module.css'

interface LanguageTexts {
  language: string
  title: string | null
  overview: string | null
  genres: string[]
  manualFields: string[]
}

interface Editable {
  movie: {
    type: 'movie' | 'series'
    endYear: number | null
    seriesStatus: string | null
    originalTitle: string | null
    year: number | null
    runtimeMinutes: number | null
    countries: string[]
    announcement: boolean
    hidden: boolean
    manualFields: string[]
    ids: Partial<Group['ids']>
    coverUrl: string | null
    languages: LanguageTexts[]
  }
  sources: Group[]
}

interface Change {
  field: string
  language?: string
  value?: unknown
  useImport?: boolean
}

export function MovieEdit() {
  const { t, i18n } = useTranslation()
  const { mediaId } = useParams()
  const path = `/api/admin/movies/${mediaId}`
  const { data, reload, alert: loadAlert } = useLoad<Editable>(path)
  const { busy, run, alert } = useAction()
  const [added, setAdded] = useState<string>()
  const [open, setOpen] = useState<string>()
  const [version, setVersion] = useState(0)
  if (!data) return loadAlert || null
  const { movie, sources } = data
  const isSeries = movie.type === 'series'
  const text = (key: string) => t(key, { context: movie.type })

  const refresh = async () => {
    await reload()
    setVersion((current) => current + 1) // Formularze i historia zaczynają od nowych danych.
  }
  const save = async (changes: Change[]) => {
    if (changes.length > 0) await api('POST', `${path}/changes`, { changes })
    await refresh()
  }

  /** Tylko pola, które użytkownik zmienił. Reszty nie wysyłamy, żeby nie zdjąć ich z importu. */
  const changed = (data: FormData, before: Record<string, unknown>, language?: string): Change[] =>
    Object.entries(before).flatMap(([field, old]) => {
      const typed = String(data.get(field) ?? '').trim()
      const value =
        field === 'genres' || field === 'countries'
          ? typed.split(',').map((name) => name.trim()).filter(Boolean)
          : field === 'year' || field === 'endYear' || field === 'runtimeMinutes'
            ? Number(typed) || null
            : typed.replaceAll('\r\n', '\n') || null
      return JSON.stringify(value) === JSON.stringify(old ?? null) ? [] : [{ field, language, value }]
    })

  const manual = (fields: string[], language?: string) =>
    fields.length > 0 && (
      <div className={styles.manual}>
        <span>{t('edit.manual')}</span>
        {fields.map((field) => (
          <Button
            key={field}
            kind="secondary"
            type="button"
            disabled={busy}
            title={t('edit.useImport')}
            onClick={() => void run(() => save([{ field, language, useImport: true }]))}
          >
            {t(`history.fields.${field}`)} ✕
          </Button>
        ))}
      </div>
    )

  const texts = [...movie.languages]
  if (added && !texts.some((item) => item.language === added))
    texts.push({ language: added, title: null, overview: null, genres: [], manualFields: [] })
  const heading = movie.languages.find((item) => item.language === i18n.language)?.title ?? movie.languages.find((item) => item.title)?.title ?? ''
  const general = {
    originalTitle: movie.originalTitle,
    year: movie.year,
    ...(isSeries ? { endYear: movie.endYear, seriesStatus: movie.seriesStatus } : { runtimeMinutes: movie.runtimeMinutes }),
    countries: movie.countries.map((code) => countryName(code, i18n.language)),
    imdb: movie.ids.imdb ?? null,
    tmdb: movie.ids.tmdb ?? null,
    tvdb: movie.ids.tvdb ?? null,
  }

  return (
    <div className={styles.screen} key={version}>
      <Heading level={2} text={heading}>
        {movie.hidden && <Badge tone="danger">{t('edit.hidden')}</Badge>}
        {movie.announcement && <Badge tone="accent">{t('movie.announcement')}</Badge>}
        {!movie.hidden && <Link to={`/movies/${mediaId}`}>{t('edit.show')}</Link>}
      </Heading>
      <p>{t('edit.hint')}</p>
      {alert}
      <Card>
        <Form title={t('edit.general')} submit={t('edit.save')} action={(data) => save(changed(data, general))}>
          <Field label={t('edit.originalTitle')} name="originalTitle" defaultValue={movie.originalTitle ?? ''} maxLength={500} />
          <Field label={t('edit.year')} name="year" type="number" min={1870} max={2200} defaultValue={movie.year ?? ''} />
          {isSeries ? (
            <>
              <Field label={t('history.fields.endYear')} name="endYear" type="number" min={1870} max={2200} defaultValue={movie.endYear ?? ''} />
              <Select
                label={t('history.fields.seriesStatus')}
                name="seriesStatus"
                defaultValue={movie.seriesStatus ?? ''}
                options={['', 'continuing', 'ended', 'unreleased'].map((value) => ({ value, label: value ? t(`series.states.${value}`) : t('history.empty') }))}
              />
            </>
          ) : (
            <Field label={t('edit.runtime')} name="runtimeMinutes" type="number" min={1} max={10000} defaultValue={movie.runtimeMinutes ?? ''} />
          )}
          <Field label={t('history.fields.countries')} hint={t('edit.countriesHint')} name="countries" defaultValue={general.countries.join(', ')} />
          <Field label="IMDb" name="imdb" defaultValue={general.imdb ?? ''} />
          <Field label="TMDB" name="tmdb" defaultValue={general.tmdb ?? ''} />
          <Field label="TVDB" name="tvdb" defaultValue={general.tvdb ?? ''} />
        </Form>
        {manual(movie.manualFields)}
        <Button kind="secondary" disabled={busy} onClick={() => void run(() => save([{ field: 'announcement', value: !movie.announcement }]))}>
          {t(movie.announcement ? 'edit.notAnnouncement' : 'edit.markAnnouncement')}
        </Button>
        <Button
          kind={movie.hidden ? 'secondary' : 'danger'}
          disabled={busy}
          onClick={() => void run(() => save([{ field: 'hidden', value: !movie.hidden }]))}
        >
          {text(movie.hidden ? 'edit.unhide' : 'edit.hide')}
        </Button>
      </Card>
      {texts.map((item) => (
        <Card key={item.language}>
          <Form
            title={item.language === 'und' ? t('movie.unknownLanguage') : languageName(item.language, i18n.language)}
            submit={t('edit.save')}
            action={(data) => save(changed(data, { title: item.title, overview: item.overview, genres: item.genres }, item.language))}
          >
            <Field label={t('edit.title')} name="title" defaultValue={item.title ?? ''} maxLength={500} />
            <Field label={t('edit.overview')} name="overview" defaultValue={item.overview ?? ''} maxLength={10000} multiline />
            <Field label={t('edit.genres')} hint={t('edit.genresHint')} name="genres" defaultValue={item.genres.join(', ')} />
          </Form>
          {manual(item.manualFields, item.language)}
        </Card>
      ))}
      <Card>
        <Form title={t('edit.addLanguage')} submit={t('edit.add')} action={async (data) => setAdded(String(data.get('language')))}>
          <Field label={t('edit.language')} hint={t('edit.languageHint')} name="language" pattern="[a-z]{2,3}" required />
        </Form>
      </Card>
      <Card>
        <h3>{t('history.fields.cover')}</h3>
        <div className={styles.cover}>
          <Cover url={movie.coverUrl} />
        </div>
        <FileField
          label={t('edit.coverFile')}
          hint={t('edit.coverHint')}
          accept="image/jpeg,image/png,image/webp"
          disabled={busy}
          onPick={(file) => {
            if (file)
              void run(async () => {
                await api('PUT', `${path}/cover`, file)
                await refresh()
              })
          }}
        />
      </Card>
      <h3>{t('edit.sources')}</h3>
      <p>{text('edit.sourcesHint')}</p>
      {sources.length === 0 && <p>{text('edit.noSources')}</p>}
      {sources.map((group) => {
        const id = group.instanceId + group.key
        return (
          <Card key={id}>
            <Heading level={3} text={group.title}>
              {group.decided && <Badge>{t('edit.decided')}</Badge>}
            </Heading>
            <p><ServerName id={group.instanceId} name={group.instanceName} /></p>
            <SourceDetails group={group} />
            <Button kind="secondary" aria-expanded={open === id} onClick={() => setOpen(open === id ? undefined : id)}>
              {text(open === id ? 'moderation.close' : 'edit.separate')}
            </Button>
            {open === id && <DecisionForm group={group} onDone={refresh} />}
          </Card>
        )
      })}
      <h3>{t('history.title')}</h3>
      <HistoryList mediaId={mediaId} onUndone={refresh} />
    </div>
  )
}
