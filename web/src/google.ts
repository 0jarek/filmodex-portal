import { api } from './api'

/** Przechodzi na stronę Google. Wynik wraca przez API na właściwy ekran. */
export async function openGoogle(purpose: 'login' | 'join' | 'link' | 'avatar', details: object = {}) {
  const { url } = await api<{ url: string }>('POST', '/api/google/start', { purpose, ...details })
  window.location.assign(url)
}
