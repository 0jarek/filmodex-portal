import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import type { User } from '../api'
import { entryText } from '../calendar'
import { Card } from '../components/Card'
import { Empty } from '../components/Empty'
import { TvdbSource } from '../components/TvdbSource'
import { VodSource } from '../components/VodSource'
import { formatAgo, formatDay } from '../format'
import { homeSections, type HomeData, type HomeItem, type HomeSection, type NewEpisodes } from '../home'
import { partText } from '../suggestions'
import { useLoad } from '../useAction'
import { useSkin } from '../useSkin'

/** Dane i logika strony głównej. Każda skórka układa ją po swojemu. */
export function Home({ user }: { user: User }) {
  const { t, i18n } = useTranslation()
  const { Home: View } = useSkin()
  const { data, reload, alert } = useLoad<HomeData>(`/api/home?lang=${i18n.language}`)
  if (!data) return alert || null

  const what = (episodes: NewEpisodes | null) =>
    !episodes
      ? null
      : episodes.all
        ? `${t('home.newSeries')} · ${t('series.episodes', { count: episodes.count })}`
        : episodes.count === 1 && episodes.number !== null
          ? episodes.season === 0
            ? t('series.specials')
            : [episodes.season !== null && t('series.season', { number: episodes.season }), t('series.episode', { number: episodes.number })].filter(Boolean).join(' · ')
          : t('home.newEpisodes', { count: episodes.count })
  const sections: HomeSection[] = data.sections
    // Starsza strona może nie znać części z nowszego API.
    .filter(({ id }) => homeSections[id])
    .map(({ id, items }) => ({
      id,
      icon: homeSections[id].icon,
      more: homeSections[id].more ?? null,
      title: t(`home.sections.${id}`),
      hint: t(`home.hints.${id}`, { defaultValue: '' }) || null,
      items: items.map(
        ({ movie, addedAt, episodes, premiere }): HomeItem => ({ movie: { ...movie, labelled: ['watchlist', 'elsewhere', 'thisWeek', 'comingSoon'].includes(id) }, when: addedAt && formatAgo(addedAt, i18n.language), what: premiere ? [formatDay(premiere.day, i18n.language), ...entryText(t, i18n.language, premiere), ...premiere.services.map(({ name }) => name)].join(' · ') : what(episodes) }),
      ),
    }))
  const dated = (source: string) => data.sections.some(({ items }) => items.some(({ premiere }) => premiere?.source === source))
  const { suggestions } = data
  // Tuż pod pierwszymi nowościami, które w każdej skórce mają własne miejsce na górze.
  const extra = [
    { id: 'suggestions', items: (suggestions?.items ?? []).map(({ movie, reason }): HomeItem => ({ movie: { ...movie, labelled: true }, when: null, what: partText(t, i18n.language, reason) })) },
    // Gdy portal wie za mało: zwykłe najlepiej oceniane, pod własną nazwą.
    { id: 'best', items: (suggestions?.best ?? []).map((movie): HomeItem => ({ movie: { ...movie, labelled: true }, when: null, what: null })) },
  ].filter(({ items }) => items.length > 0)
  sections.splice(
    sections[0]?.id === 'newMovies' || sections[0]?.id === 'newSeries' ? 1 : 0,
    0,
    ...extra.map(({ id, items }) => ({ id, icon: homeSections[id].icon, more: homeSections[id].more ?? null, title: t(`home.sections.${id}`), hint: t(`home.hints.${id}`), items })),
  )
  const newest = sections.filter(({ id }) => id === 'newMovies' || id === 'newSeries').flatMap(({ items }) => items)

  return (
    <View
      featured={data.featured}
      featuredBest={data.featuredBest ?? null}
      featuredWhen={newest.find(({ movie }) => movie.mediaId === data.featured?.mediaId)?.when ?? null}
      sections={sections}
      notice={
        alert ||
        (!data.hasTitles ? (
          <Empty picture="empty" title={t('home.empty')} text={t(user.isMainAdmin ? 'home.emptyAdmin' : 'home.emptyText')}>
            {user.isMainAdmin && <Link to="/servers">{t('home.openServers')}</Link>}
          </Empty>
        ) : !data.hasServer ? (
          <Empty picture="noServer" title={t('home.noServer')} text={t(user.managesServers ? 'home.noServerAdmin' : 'home.noServerText')}>
            {user.managesServers && <Link to="/servers">{t('home.openServers')}</Link>}
            <Link to="/movies">{t('home.openCatalog')}</Link>
          </Empty>
        ) : newest.length === 0 ? (
          <Empty picture="nothing" title={t('home.nothingNew')} text={t('home.nothingNewText')}>
            <Link to="/movies">{t('home.openCatalog')}</Link>
          </Empty>
        ) : suggestions?.state === 'new' || suggestions?.state === 'few' ? (
          <Card>
            <p>
              {t(suggestions.state === 'new' ? 'home.suggestionsNew' : 'home.suggestionsFew')} <Link to="/suggestions">{t('home.suggestionsStart')}</Link>
            </p>
          </Card>
        ) : null)
      }
      source={
        <>
          {(data.featured?.vod.status === 'available' || dated('tmdb') || sections.some(({ items }) => items.some(({ movie }) => movie.onVod))) && <VodSource />}
          {dated('tvdb') && <TvdbSource />}
        </>
      }
      onChanged={reload}
    />
  )
}
