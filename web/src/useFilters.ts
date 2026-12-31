import { useLocation, useNavigate, useSearchParams } from 'react-router'

/**
 * Filtry i strona są w adresie, więc działają Wstecz, odświeżenie i zakładki. Kilka wartości to powtórzony parametr,
 * dlatego stary link z jedną wartością działa dalej. Puste wartości znikają z adresu.
 * Z keepHash zostaje część po #, w której bywa numer listy.
 */
export function useFilters<Name extends string>(names: readonly Name[], keepHash = false) {
  const [params, setParams] = useSearchParams()
  const { hash } = useLocation()
  const navigate = useNavigate()
  const page = Math.max(1, Number.parseInt(params.get('page') ?? '1', 10) || 1)
  const values = Object.fromEntries(names.map((name) => [name, [...new Set(params.getAll(name).filter(Boolean))]])) as Record<Name, string[]>
  const pairs = (from: Record<string, string[]>) => Object.entries(from).flatMap(([name, list]) => list.map((value) => [name, value]))

  const show = (next: Partial<Record<Name, string[]>>, nextPage = 1, replace = false) => {
    const list = [...pairs({ ...values, ...next }), ...(nextPage > 1 ? [['page', String(nextPage)]] : [])] as [string, string][]
    if (keepHash) void navigate({ search: new URLSearchParams(list).toString(), hash }, { replace })
    else setParams(list, { replace })
  }

  return {
    values,
    page,
    /** Zmiana filtra wraca na pierwszą stronę. Z replace nie zostawia śladu dla Wstecz, np. przy pisaniu. */
    change: (next: Partial<Record<Name, string[]>>, replace = false) => show(next, 1, replace),
    toPage: (nextPage: number) => show({}, nextPage),
    active: Object.values<string[]>(values).some((list) => list.length > 0),
    /** Parametry zapytania do API, bez pominiętych. */
    query: (language: string, without: Name[] = []) =>
      new URLSearchParams([['lang', language], ['page', String(page)], ...pairs(values).filter(([name]) => !without.includes(name as Name))] as [string, string][]).toString(),
  }
}
