import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useNavigate, useParams } from 'react-router'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Field, TextArea } from '../components/Field'
import { Heading } from '../components/Heading'
import { Message } from '../components/Message'
import { NewsletterNews } from '../components/NewsletterNews'
import { LetterFacts, LetterStateBadge } from '../components/NewsletterParts'
import { NewsletterPreview } from '../components/NewsletterPreview'
import { NewsletterSend } from '../components/NewsletterSend'
import { Tabs } from '../components/Tabs'
import { letters, useDraft, writtenLanguages, type Check, type Letter, type LetterList, type LetterText, type Written } from '../newsletters'
import { useAction, useLoad } from '../useAction'
import styles from './Newsletter.module.css'

const refreshEvery = 5000

/** Jeden newsletter: szkic do pisania albo wysyłka i jej wynik. */
export function Newsletter() {
  const { t } = useTranslation()
  const { id = '' } = useParams()
  const { data, reload, alert } = useLoad<Letter>(`${letters}/${encodeURIComponent(id)}`)
  // Ponowne wczytanie zaczyna edycję od zapisanej wersji.
  const [round, setRound] = useState(0)
  const again = async () => {
    await reload()
    setRound((value) => value + 1)
  }
  if (!data) return alert || <p role="status">{t('newsletter.loading')}</p>
  return data.state === 'draft' ? <Editor key={round} letter={data} onReload={again} /> : <Result letter={data} onChanged={again} />
}

function Editor({ letter, onReload }: { letter: Letter; onReload: () => Promise<void> }) {
  const { t, i18n } = useTranslation()
  const navigate = useNavigate()
  const { busy, run, alert } = useAction()
  const { draft, change, flush, state, error, version, check } = useDraft(letter)
  const [language, setLanguage] = useState<Written>(i18n.language === 'en' && draft.content.en.subject ? 'en' : 'pl')
  const [deleting, setDeleting] = useState(false)
  const text = draft.content[language]
  const write = (part: Partial<LetterText>) => change({ content: { ...draft.content, [language]: { ...text, ...part } } })
  const written = (value: Written) => Object.values(draft.content[value]).some((item) => item.trim())
  return (
    <>
      <Heading level={2} text={t('newsletter.draftTitle')}>
        <Link to="/newsletters">{t('newsletter.back')}</Link>
      </Heading>
      <p role="status" className={styles.saved}>
        {t(`newsletter.saves.${state}`)}
      </p>
      {error && (
        <Message kind="error">
          {t([`errors.${error.code}`, 'errors.unknown'])}{' '}
          <Button type="button" kind="link" onClick={() => void (error.code === 'newsletter_changed' ? run(onReload) : flush())}>
            {t(error.code === 'newsletter_changed' ? 'newsletter.loadAgain' : 'newsletter.saveAgain')}
          </Button>
        </Message>
      )}
      <Card>
        <h3>{t('newsletter.content')}</h3>
        <Tabs label={t('newsletter.kind')} value={draft.kind} options={(['template', 'html'] as const).map((value) => ({ value, label: t(`newsletter.kinds.${value}`) }))} onChange={(kind) => change({ kind })} />
        <p>{t(`newsletter.kindHints.${draft.kind}`)}</p>
        <Tabs
          label={t('newsletter.language')}
          value={language}
          options={writtenLanguages.map((value) => ({ value, label: `${t(`newsletter.languages.${value}`)}${written(value) ? '' : ` (${t('newsletter.blank')})`}` }))}
          onChange={setLanguage}
        />
        <small>{t('newsletter.languageHint')}</small>
        {/* key: pola każdego języka mają własne cofanie zmian. */}
        <div key={language} lang={language} className={styles.fields}>
          <Field label={t('newsletter.subject')} value={text.subject} maxLength={200} onChange={(event) => write({ subject: event.target.value })} />
          {draft.kind === 'template' ? (
            <>
              <TextArea label={t('newsletter.intro')} hint={t('newsletter.textHint')} value={text.intro} rows={5} maxLength={10_000} onChange={(event) => write({ intro: event.target.value })} />
              <TextArea label={t('newsletter.outro')} value={text.outro} rows={3} maxLength={10_000} onChange={(event) => write({ outro: event.target.value })} />
            </>
          ) : (
            <TextArea label={t('newsletter.html')} value={text.html} rows={16} maxLength={200_000} spellCheck={false} className={styles.code} onChange={(event) => write({ html: event.target.value })} />
          )}
        </div>
        {draft.kind === 'html' && <HtmlHelp check={check} />}
      </Card>
      <Card>
        <NewsletterNews draft={draft} lastUntil={letter.lastUntil} onChange={change} />
      </Card>
      <Card>
        <NewsletterPreview id={letter.newsletterId} version={version} />
      </Card>
      <Card>
        <NewsletterSend id={letter.newsletterId} check={check} language={language} save={flush} onStarted={onReload} />
      </Card>
      {alert}
      <Actions>
        <Button
          type="button"
          kind="danger"
          disabled={busy}
          onClick={() =>
            deleting
              ? void run(async () => {
                  await api('DELETE', `${letters}/${letter.newsletterId}`)
                  await navigate('/newsletters', { replace: true })
                })
              : setDeleting(true)
          }
        >
          {t(deleting ? 'newsletter.deleteSure' : 'newsletter.delete')}
        </Button>
        {deleting && (
          <Button type="button" kind="secondary" onClick={() => setDeleting(false)}>
            {t('links.cancel')}
          </Button>
        )}
      </Actions>
    </>
  )
}

/** Znaczniki do własnego HTML i to, co portal z niego usunął. */
function HtmlHelp({ check }: { check: Check }) {
  const { t } = useTranslation()
  return (
    <>
      <div>
        <h4>{t('newsletter.marks.title')}</h4>
        <dl className={styles.marks}>
          {(['list', 'count', 'portal'] as const).map((mark) => (
            <div key={mark}>
              <dt>
                <code>{`{{${t(`newsletter.marks.names.${mark}`)}}}`}</code>
              </dt>
              <dd>{t(`newsletter.marks.${mark}`)}</dd>
            </div>
          ))}
        </dl>
        <p>{t('newsletter.marks.allowed')}</p>
      </div>
      <div role="status">
        <h4>{t('newsletter.removed.title')}</h4>
        {check.removed.length === 0 ? (
          <p>{t('newsletter.removed.none')}</p>
        ) : (
          <ul className={styles.removed}>
            {check.removed.map((item) => (
              <li key={`${item.language} ${item.kind} ${item.name}`}>
                {t(`newsletter.languages.${item.language}`)}: {t([`newsletter.removed.kinds.${item.kind}`, 'newsletter.removed.kinds.tag'])} {item.name && <code>{item.name}</code>} {item.count > 1 && `× ${item.count}`}
              </li>
            ))}
          </ul>
        )}
      </div>
    </>
  )
}

function Result({ letter, onChanged }: { letter: Letter; onChanged: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const { data, reload, alert: loadAlert } = useLoad<LetterList>(letters)
  const [stopping, setStopping] = useState(false)
  const row = data?.newsletters.find((item) => item.newsletterId === letter.newsletterId)
  const moving = row?.state === 'sending' || row?.state === 'scheduled'

  useEffect(() => {
    if (!moving) return
    const timer = setInterval(() => !document.hidden && void reload().catch(() => undefined), refreshEvery)
    return () => clearInterval(timer)
  }, [moving])

  const set = (state: 'paused' | 'sending' | 'stopped' | 'draft') =>
    run(async () => {
      try {
        await api('PUT', `${letters}/${letter.newsletterId}/state`, { state })
        if (state === 'draft') await onChanged()
      } finally {
        setStopping(false)
        await reload()
      }
    })
  const left = row ? row.people - row.sent - row.failed - row.skipped : 0
  return (
    <>
      <Heading level={2} text={row?.subject || t('newsletter.title')}>
        <Link to="/newsletters">{t('newsletter.back')}</Link>
      </Heading>
      {alert || loadAlert}
      {data && row && !row.finishedAt && !data.canMail && <Message kind="warning">{t('newsletter.mailGone')}</Message>}
      {row && (
        <Card>
          <LetterStateBadge state={row.state} />
          <LetterFacts row={row} />
          {row.state === 'sending' && left > 0 && <p>{t('newsletter.timeLeft', { count: Math.max(1, Math.ceil(left / data!.perMinute)) })}</p>}
          <Actions>
            {row.state === 'sending' && (
              <Button type="button" disabled={busy} onClick={() => void set('paused')}>
                {t('newsletter.pause')}
              </Button>
            )}
            {row.state === 'paused' && (
              <Button type="button" disabled={busy} onClick={() => void set('sending')}>
                {t('newsletter.resume')}
              </Button>
            )}
            {(row.state === 'sending' || row.state === 'paused') && (
              <Button type="button" kind="danger" disabled={busy} onClick={() => (stopping ? void set('stopped') : setStopping(true))}>
                {t(stopping ? 'newsletter.stopSure' : 'newsletter.stop')}
              </Button>
            )}
            {row.state === 'scheduled' && (
              <Button type="button" kind="secondary" disabled={busy} onClick={() => void set('draft')}>
                {t('newsletter.unschedule')}
              </Button>
            )}
          </Actions>
          {row.state === 'paused' && <p>{t('newsletter.pausedHint')}</p>}
        </Card>
      )}
      <Card>
        <NewsletterPreview id={letter.newsletterId} version={letter.version} />
      </Card>
    </>
  )
}
