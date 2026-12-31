import { useEffect, useState } from 'react'
import { Navigate, Route, Routes, useLocation } from 'react-router'
import { api, type User } from './api'
import { refreshServers } from './servers'
import { Layout } from './layout/Layout'
import { About } from './screens/About'
import { Account } from './screens/Account'
import { Assignments } from './screens/Assignments'
import { Audit } from './screens/Audit'
import { Backups } from './screens/Backups'
import { Calendar } from './screens/Calendar'
import { Catalog } from './screens/Catalog'
import { Collection } from './screens/Collection'
import { Work } from './screens/Work'
import { Works } from './screens/Works'
import { Collections } from './screens/Collections'
import { CrashGuard, Failure } from './screens/Failure'
import { GoogleSettings } from './screens/GoogleSettings'
import { History } from './screens/History'
import { Home } from './screens/Home'
import { Integrations } from './screens/Integrations'
import { GoogleResult, Join, RequestLink, ResetPassword, Unsubscribe, VerifyEmail } from './screens/Links'
import { LegalPage } from './screens/LegalPage'
import { LegalSettings } from './screens/LegalSettings'
import { List } from './screens/List'
import { Lists } from './screens/Lists'
import { MailSettings } from './screens/MailSettings'
import { Group, WithFriends } from './screens/Group'
import { Moderation } from './screens/Moderation'
import { Movie } from './screens/Movie'
import { MovieEdit } from './screens/MovieEdit'
import { MovieNew } from './screens/MovieNew'
import { MyHistory } from './screens/MyHistory'
import { Newsletter } from './screens/Newsletter'
import { Newsletters } from './screens/Newsletters'
import { Notices } from './screens/Notices'
import { Pending } from './screens/Pending'
import { Person } from './screens/Person'
import { Ranking } from './screens/Ranking'
import { RequestNew } from './screens/RequestNew'
import { Requests } from './screens/Requests'
import { RequestsAdmin } from './screens/RequestsAdmin'
import { Servers } from './screens/Servers'
import { Settings } from './screens/Settings'
import { SignIn, type SetupState } from './screens/SignIn'
import { Stats } from './screens/Stats'
import { Statistics } from './screens/Statistics'
import { Suggestions } from './screens/Suggestions'
import { TermsQuestion } from './screens/TermsQuestion'
import { Tidy } from './screens/Tidy'
import { FriendLink, Together } from './screens/Together'
import { Tracked } from './screens/Tracked'
import { Users } from './screens/Users'
import { Watchlist } from './screens/Watchlist'
import { legalPages } from './legal'
import { useAction } from './useAction'
import { SkinProvider, type SkinChoice } from './useSkin'

interface Session {
  user: User | null
  /** Wersja regulaminu, którą trzeba zaakceptować, zanim otworzy się reszta portalu. */
  termsToAccept?: number | null
  secondStep?: boolean
  skin?: SkinChoice
}

interface Start {
  name: string
  setup: SetupState
}

/** Te ekrany działają także przed akceptacją regulaminu: sam regulamin, linki z wiadomości i konto, które można usunąć. */
const beforeTerms = /^\/(privacy|cookies|terms|account|join|reset|verify|google|unsubscribe)(\/|$)/

const catalogs = [['/movies', 'movie'], ['/series', 'series'], ['/search', 'all']] as const

/** Start aplikacji, sesja i adresy ekranów. Wygląd jest w layout, screens i components. */
export function App() {
  const { pathname, search } = useLocation()
  const { run, alert } = useAction()
  const [start, setStart] = useState<Start>()
  const [{ user, secondStep, skin, termsToAccept }, setSession] = useState<Session>({ user: null })

  const loadUser = async () => {
    setSession(await api<Session>('GET', '/api/session'))
    // Inna osoba widzi inne serwery.
    void refreshServers()
  }
  const loadSetup = async () => {
    const setup = await api<SetupState>('GET', '/api/setup')
    setStart((current) => current && { ...current, setup })
  }

  useEffect(() => {
    void run(async () => {
      const [info, setup] = await Promise.all([api<{ name: string }>('GET', '/api/info'), api<SetupState>('GET', '/api/setup'), loadUser()])
      document.title = info.name
      setStart({ name: info.name, setup })
    })
  }, [])

  return (
    <SkinProvider choice={skin}>
      <Layout name={start?.name} user={user}>
        {alert}
        {start && user && termsToAccept && !beforeTerms.test(pathname) ? (
          <TermsQuestion name={start.name} version={termsToAccept} onAccepted={loadUser} />
        ) : start && (
          <CrashGuard key={pathname}>
          <Routes>
            {/* Linki z wiadomości działają bez logowania. */}
            <Route path="/join" element={<Join google={start.setup.google} onSignedIn={loadUser} />} />
            <Route path="/reset" element={<ResetPassword onSignedOut={loadUser} />} />
            <Route path="/verify" element={<VerifyEmail />} />
            <Route path="/google" element={<GoogleResult />} />
            {legalPages.map((page) => <Route key={page} path={`/${page}`} element={<LegalPage key={page} page={page} />} />)}
            <Route path="/unsubscribe" element={<Unsubscribe from="notices" />} />
            <Route path="/unsubscribe/newsletter" element={<Unsubscribe from="newsletter" />} />
            {!user && start.setup.passwordReset && <Route path="/forgot" element={<RequestLink key="forgot" kind="forgot" />} />}
            {!user && start.setup.publicRegistration && <Route path="/register" element={<RequestLink key="register" kind="register" />} />}
            {/* Logowanie nie zmienia adresu, więc po nim otwiera się ekran z linku. */}
            {!user && <Route path="*" element={<SignIn setup={start.setup} secondStep={secondStep} onSignedIn={loadUser} />} />}
  
            {/* Dawniej katalog był pod adresem „/”, więc zakładki z filtrami prowadzą dalej do niego. */}
            {user && <Route path="/" element={search ? <Navigate to={`/movies${search}`} replace /> : <Home user={user} />} />}
            {user && catalogs.map(([path, kind]) => <Route key={path} path={path} element={<Catalog key={kind} screen={kind} canRefresh={user.canModerate || user.managesServers} />} />)}
            {user && <Route path="/movies/:mediaId" element={<Movie canModerate={user.canModerate} canRefresh={user.canModerate || user.managesServers} />} />}
            {user && ['/people', '/people/:personId'].map((path) => <Route key={path} path={path} element={<Person canModerate={!!user.canModerate} />} />)}
            {user && <Route path="/collections" element={<Collections />} />}
            {user && <Route path="/works" element={<Works canModerate={user.canModerate} />} />}
            {user && <Route path="/works/:workId" element={<Work canModerate={user.canModerate} />} />}
            {user && <Route path="/collections/:collectionId" element={<Collection />} />}
            {user && <Route path="/ranking" element={<Ranking name={start.name} />} />}
            {user && <Route path="/suggestions" element={<Suggestions />} />}
            {user && <Route path="/about" element={<About />} />}
            {user && <Route path="/watchlist" element={<Watchlist />} />}
            {user && <Route path="/lists" element={<Lists user={user} />} />}
            {user && <Route path="/list" element={<List user={user} />} />}
            {user && <Route path="/stats" element={<Stats />} />}
            {user && <Route path="/calendar" element={<Calendar />} />}
            {user && <Route path="/tracked" element={<Tracked />} />}
            {user && <Route path="/my-history" element={<MyHistory />} />}
            {user && <Route path="/together" element={<Together />} />}
            {user && <Route path="/together/group" element={<Group />} />}
            {user && <Route path="/together/friends" element={<WithFriends />} />}
            {user && <Route path="/friend" element={<FriendLink />} />}
            {user && <Route path="/requests" element={<Requests />} />}
            {user && <Route path="/requests/new" element={<RequestNew />} />}
            {user?.managesServers && <Route path="/requests/manage" element={<RequestsAdmin user={user} />} />}
            {user && <Route path="/notices" element={<Notices />} />}
            {user && <Route path="/account" element={<Account user={user} setup={start.setup} skin={skin} onChanged={loadUser} />} />}
            {user?.canModerate && <Route path="/moderation" element={<Moderation />} />}
            {user?.canModerate && <Route path="/history" element={<History />} />}
            {user?.canModerate && <Route path="/movies/new" element={<MovieNew />} />}
            {user?.canModerate && <Route path="/movies/:mediaId/edit" element={<MovieEdit />} />}
            {user?.managesServers && <Route path="/servers" element={<Servers user={user} />} />}
            {user?.managesServers && <Route path="/servers/:instanceId/users" element={<Assignments isMainAdmin={user.isMainAdmin} />} />}
            {user?.managesServers && <Route path="/servers/:instanceId/pending" element={<Pending />} />}
            {user?.managesServers && <Route path="/library" element={<Tidy isMainAdmin={user.isMainAdmin} />} />}
            {user?.managesServers && <Route path="/statistics" element={<Statistics isMainAdmin={user.isMainAdmin} />} />}
            {user?.isMainAdmin && <Route path="/users" element={<Users />} />}
            {user?.isMainAdmin && <Route path="/newsletters" element={<Newsletters />} />}
            {user?.isMainAdmin && <Route path="/newsletters/:id" element={<Newsletter />} />}
            {user?.isMainAdmin && <Route path="/audit" element={<Audit />} />}
            {user?.isMainAdmin && <Route path="/settings" element={<Settings skin={skin} onChanged={loadUser} />} />}
            {user?.isMainAdmin && <Route path="/mail" element={<MailSettings name={start.name} />} />}
            {user?.isMainAdmin && <Route path="/settings/integrations" element={<Integrations />} />}
            {user?.isMainAdmin && <Route path="/settings/backups" element={<Backups />} />}
            {user?.isMainAdmin && <Route path="/settings/legal" element={<LegalSettings />} />}
            {user?.isMainAdmin && <Route path="/settings/google" element={<GoogleSettings onChanged={loadSetup} />} />}
            {['/index.html', '/forgot', '/register'].map((path) => user && <Route key={path} path={path} element={<Navigate to="/" replace />} />)}
            {user && <Route path="*" element={<Failure kind="notFound" />} />}
          </Routes>
          </CrashGuard>
        )}
      </Layout>
    </SkinProvider>
  )
}
