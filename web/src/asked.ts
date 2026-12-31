const key = 'filmodex.asked'
const most = 200

/** Tytuły, o które portal już pytał „Jak Ci się podobało?”. Tylko w tej przeglądarce i do wylogowania, bo na serwerze nic więcej nie zapisujemy. */
const read = (): string[] => {
  try {
    const saved: unknown = JSON.parse(localStorage.getItem(key) ?? '[]')
    return Array.isArray(saved) ? saved : []
  } catch {
    return []
  }
}

/** True tylko za pierwszym razem dla danego tytułu. */
export function askOnce(mediaId: string) {
  const asked = read()
  if (asked.includes(mediaId)) return false
  localStorage.setItem(key, JSON.stringify([mediaId, ...asked].slice(0, most)))
  return true
}

export const forgetAsked = () => localStorage.removeItem(key)
