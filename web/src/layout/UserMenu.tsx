import { useId, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useLocation } from 'react-router'
import type { User } from '../api'
import { Avatar } from '../components/Avatar'
import { Button } from '../components/Button'
import { Popup } from '../components/Popup'
import { useInstall } from '../pwa'
import { LanguageSelect } from './LanguageSelect'
import styles from './UserMenu.module.css'

type Links = [to: string, text: string][]

/** Ikona osoby w prawym górnym rogu, a pod nią wszystko, co jej dotyczy. Linki prowadzą do konkretnego miejsca na ekranie konta. */
export function UserMenu({ user, busy, onLogout }: { user: User; busy: boolean; onLogout: () => void }) {
  const { t } = useTranslation()
  const { key } = useLocation()
  // Konto testowe nie ma haseł ani zabezpieczeń do zmiany.
  const lasting = !user.isTestAccount
  const groups: [string, Links][] = [
    ['menu.titles', [
      ['/watchlist', 'nav.watchlist'],
      ['/lists', 'lists.title'],
      ['/tracked', 'tracking.title'],
      ['/my-history', 'mine.history'],
      ['/stats', 'stats.title'],
      ['/requests', 'requests.title'],
      ['/together', 'together.title'],
    ]],
    ['menu.account', [
      ['/account', 'menu.name'],
      ['/account#avatar', 'avatar.title'],
      ['/account#skin', 'skin.title'],
      ['/account#links', 'links.title'],
      ['/account#subscriptions', 'subscriptions.title'],
    ]],
    ['menu.notices', [
      ['/notices', 'notices.title'],
      ['/account#notices', 'menu.mail'],
      ['/account#tracking', 'menu.tracking'],
    ]],
    ['menu.privacy', [
      ['/account#history', 'menu.history'],
      ['/account#findable', 'together.findableTitle'],
      ['/account#avatar-visibility', 'menu.avatar'],
      ['/account#subscriptions-visibility', 'subscriptions.visibility'],
      ['/account#suggestions', 'menu.suggestions'],
    ]],
    ['menu.security', [
      ...((lasting ? [['/account#password', 'account.password'], ['/account#security', 'menu.secondStep']] : []) as Links),
      ['/account#sessions', 'account.sessions'],
    ]],
  ]
  return (
    <Popup end label={t('menu.open', { name: user.displayName })} closeOn={key} text={<Avatar name={user.displayName} picture={user.avatar} size="medium" />}>
      <div className={styles.menu}>
        <p className={styles.who}>
          <Avatar name={user.displayName} picture={user.avatar} size="medium" />
          <b>{user.displayName}</b>
        </p>
        <nav aria-label={t('menu.title')} className={styles.groups}>
          {groups.map(([title, links]) => (
            <Group key={title} title={t(title)}>
              {links.map(([to, text]) => (
                <li key={to}>
                  <Link to={to}>{t(text)}</Link>
                </li>
              ))}
            </Group>
          ))}
        </nav>
        <Install />
        <div className={styles.end}>
          <LanguageSelect />
          <Button kind="secondary" disabled={busy} onClick={onLogout}>
            {t('logout')}
          </Button>
        </div>
      </div>
    </Popup>
  )
}

/** Tylko wtedy, gdy ta przeglądarka naprawdę może zainstalować portal. */
function Install() {
  const { t } = useTranslation()
  const install = useInstall()
  if (!install) return null
  if (install !== 'manual') {
    return (
      <Button kind="secondary" onClick={() => void install()}>
        {t('install.title')}
      </Button>
    )
  }
  return (
    <details>
      <summary>{t('install.title')}</summary>
      <p>{t('install.manual')}</p>
    </details>
  )
}

function Group({ title, children }: { title: string; children: ReactNode }) {
  const id = useId()
  return (
    <div>
      <p id={id} className={styles.title}>
        {title}
      </p>
      <ul aria-labelledby={id}>{children}</ul>
    </div>
  )
}
