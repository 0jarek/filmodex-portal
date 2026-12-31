import type { TitlePerson } from './components/Cast'

/** Najważniejsza ekipa w kolejności na stronie. Prace po angielsku, bo tak podają je Jellyfin i TMDB. */
const crewGroups = {
  writing: ['screenplay', 'writer', 'teleplay', 'story', 'screenwriter', 'co-writer', 'cowriter'],
  camera: ['director of photography', 'cinematography', 'cinematographer'],
  music: ['original music composer', 'music', 'composer'],
  editing: ['editor', 'film editor'],
  production: ['producer'],
}

type CrewGroup = keyof typeof crewGroups

/** „Screenplay / Producer (uncredited)” to dwie prace. */
export const jobsOf = (character: string | null) => (character ?? '').split('/').map((job) => job.replace(/\([^)]*\)\s*$/, '').trim()).filter(Boolean)

const isIn = (group: CrewGroup) => (job: string) => crewGroups[group].includes(job.toLowerCase())

/** Ta sama osoba bywa w odpowiedzi dwa razy: w ekipie i między aktorami. */
const once = (people: TitlePerson[]) => people.filter((person, index) => people.findIndex((other) => other.personId === person.personId && other.name === person.name) === index)

export function sortCrew(people: TitlePerson[]) {
  const crew = people.filter((person) => person.role === 'crew')
  const doing = (is: (job: string) => boolean) => once(crew.filter((person) => jobsOf(person.character).some(is)))
  // Seriale mają w TMDB zwykle samych producentów wykonawczych.
  const isExecutive = (job: string) => job.toLowerCase() === 'executive producer'
  const isProducer = doing(isIn('production')).length > 0 ? isIn('production') : isExecutive
  const checks = (Object.keys(crewGroups) as CrewGroup[]).map((id) => ({ id, is: id === 'production' ? isProducer : isIn(id) }))
  const groups = checks.map(({ id, is }) => ({ id, people: doing(is) })).filter((group) => group.people.length > 0)
  const isKey = (job: string) => checks.some(({ is }) => is(job))
  const others = once(crew.filter((person) => jobsOf(person.character).some((job) => !isKey(job)))).map((person) => ({ ...person, jobs: jobsOf(person.character).filter((job) => !isKey(job)) }))
  return { groups, others, size: once(crew).length }
}
