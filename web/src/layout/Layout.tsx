import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, NavLink, useLocation, useNavigate, useNavigationType } from 'react-router'
import { api, type User } from '../api'
import { forgetAsked } from '../asked'
import { BackupAlert } from '../components/BackupAlert'
import { Bell, Count } from '../components/Bell'
import { Footer } from '../components/Footer'
import { Icon, type IconName } from '../components/Icon'
import { LegalAlert } from '../components/LegalAlert'
import { LinkNotice } from '../components/LinkNotice'
import { Logo } from '../components/Logo'
import { NewVersion } from '../components/NewVersion'
import { Message } from '../components/Message'
import { Popup } from '../components/Popup'
import { SearchBox } from '../components/SearchBox'
import { SourceAlert } from '../components/SourceAlert'
import { useNotices } from '../notices'
import { needsBack } from '../pwa'
import { useAction } from '../useAction'
import { useSkin } from '../useSkin'
import { LanguageSelect } from './LanguageSelect'
import styles from './Layout.module.css'
import { UserMenu } from './UserMenu'

/** Wspólna rama strony: nazwa, wyszukiwarka, konto i nawigacja. */
export function Layout({ name, user, children }: { name?: string; user: User | null; children: ReactNode }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const { pathname, search, hash } = useLocation()
  const navigation = useNavigationType()
  const navigate = useNavigate()
  const notices = useNotices(!!user, pathname)
  const newRequests = notices?.newRequests ?? 0
  // Dotyczy tylko telefonu. Na szerokim ekranie menu jest zawsze widoczne.
  const [menu, setMenu] = useState(false)

  // Nowy ekran, strona wyników albo hasło zaczynają się od góry. Zmiana filtra nie, bo zabrałaby listę wyboru spod palca.
  // Przy Wstecz położenie przywraca przeglądarka.
  const params = new URLSearchParams(search)
  const view = `${pathname} ${params.get('page') ?? ''} ${params.get('q') ?? ''}`
  useEffect(() => {
    // Link do części ekranu przewija ją sam.
    if (navigation !== 'POP' && !document.getElementById(hash.slice(1))) window.scrollTo(0, 0)
  }, [view, navigation])

  useEffect(() => setMenu(false), [pathname])

  // Pasek systemowy telefonu ma kolor nagłówka w tej skórce. „Archiwum” zmienia go razem z ciemnym trybem urządzenia.
  const skin = useSkin()
  const header = useRef<HTMLElement>(null)
  useEffect(() => {
    const dark = window.matchMedia('(prefers-color-scheme: dark)')
    const paint = () => header.current && document.querySelector('meta[name=theme-color]')?.setAttribute('content', getComputedStyle(header.current).backgroundColor)
    paint()
    dark.addEventListener('change', paint)
    return () => dark.removeEventListener('change', paint)
  }, [skin.id])

  // Pełne przeładowanie usuwa z pamięci strony dane poprzedniego użytkownika.
  const logout = () =>
    run(async () => {
      await api('DELETE', '/api/session')
      forgetAsked()
      window.location.assign('/')
    })

  const links: [string, IconName, string][] = user
    ? [
        ['/', 'home', 'nav.home'],
        ['/suggestions', 'suggestion', 'suggestions.title'],
        ['/movies', 'movie', 'kinds.movie'],
        ['/series', 'series', 'kinds.series'],
        ['/collections', 'collection', 'collections.title'],
        ['/ranking', 'ranking', 'ranking.title'],
        ['/calendar', 'announcement', 'calendar.nav'],
      ]
    : []
  const adminLinks: [string, IconName, string][] = user
    ? [
        ...(user.canModerate ? [['/moderation', 'moderation', 'nav.moderation'], ['/history', 'history', 'nav.history']] as [string, IconName, string][] : []),
        ...(user.managesServers ? [['/requests/manage', 'request', 'requests.adminTitle'], [user.isMainAdmin ? '/search?absent=any' : '/search?absent=mine', 'elsewhere', 'nav.missing'], ['/library', 'tidy', 'tidy.title'], ['/servers', 'server', 'nav.servers'], ['/statistics', 'ranking', 'statistics.title']] as [string, IconName, string][] : []),
        ...(user.isMainAdmin ? [['/users', 'people', 'nav.users'], ['/newsletters', 'letter', 'newsletter.title'], ['/settings', 'gear', 'nav.settings']] as [string, IconName, string][] : []),
      ]
    : []

  const link = ([to, icon, text]: [string, IconName, string]) => to.includes('?') ? (
    // Skrót do listy z filtrem. Sam ekran wyników nie może go zaznaczać.
    <Link key={to} to={to}>
      <Icon name={icon} />
      {t(text)}
    </Link>
  ) : (
    <NavLink key={to} to={to} end={['/', '/movies'].includes(to)}>
      <Icon name={icon} />
      {t(text)}
      {to === '/requests/manage' && <Count value={newRequests} />}
    </NavLink>
  )

  const here = `${pathname}${search}`
  const within = (group: typeof links) => (group.some(([to]) => pathname === to || pathname.startsWith(`${to}/`)) ? styles.here : '')
  const manages = within(adminLinks)

  return (
    <div className={styles.page}>
      <header ref={header} className={styles.header}>
        {needsBack() && pathname !== '/' && (
          <button type="button" className={styles.back} aria-label={t('install.back')} onClick={() => void navigate(-1)}>
            <Icon name="previous" />
          </button>
        )}
        <h1 className={styles.name}>
          <Link to="/">
            <Logo />
            {name}
          </Link>
        </h1>
        {user && <SearchBox />}
        {user && <Bell unread={notices?.unread ?? 0} />}
        {user && (
          <button type="button" className={styles.toggle} aria-expanded={menu} aria-controls="menu" onClick={() => setMenu(!menu)}>
            {t('nav.menu')}
          </button>
        )}
        {user && <UserMenu user={user} busy={busy} onLogout={() => void logout()} />}
        <div id="menu" className={user && !menu ? `${styles.menu} ${styles.closed}` : styles.menu}>
          {!user && <LanguageSelect />}
          {user && (
            <nav className={styles.group}>
              {links.map(link)}
              {adminLinks.length > 0 && (
                <Popup closeOn={here} className={manages} text={<><Icon name="gear" />{t('nav.admin')}<Count value={newRequests} /></>}>
                  {adminLinks.map(link)}
                </Popup>
              )}
            </nav>
          )}
        </div>
      </header>
      <NewVersion screen={pathname} />
      <main className={styles.main}>
        {alert}
        {user?.testAdminEnabled && <Message kind="warning">{t('testAdminWarning')}</Message>}
        {user?.isMainAdmin && (['tmdb', 'tvdb', 'mdblist'] as const).map((service) => <SourceAlert key={service} service={service} screen={pathname} />)}
        {user?.isMainAdmin && <BackupAlert screen={pathname} />}
        {user?.isMainAdmin && <LegalAlert screen={pathname} />}
        {user && pathname !== '/account' && <LinkNotice screen={pathname} />}
        {children}
      </main>
      <Footer signedIn={!!user} />
    </div>
  )
}
