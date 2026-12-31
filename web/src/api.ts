import type { AvatarPicture } from './avatars'

export interface User {
  email: string
  displayName: string
  isMainAdmin: boolean
  canModerate: boolean
  managesServers: boolean
  testAdminEnabled: boolean
  isTestAccount: boolean
  avatar: AvatarPicture | null
}

export type InstanceStatus = 'pending' | 'active' | 'blocked' | 'revoked'

export interface Instance {
  instanceId: string
  name: string
  status: InstanceStatus
  jellyfinVersion: string | null
  pluginVersion: string | null
  createdAt: string
  lastSeenAt: string | null
  /** Kiedy cała lista plików była ostatnio potwierdzona: pełną synchronizacją albo zgodnym porównaniem. */
  lastSyncAt: string | null
  comparedAt?: string | null
  /** Serwer odpowiada, ale nie może odczytać części dysków. Null, gdy ostatnio odczytał wszystko. */
  partialAt?: string | null
  isSilent?: boolean
  copyCount: number
  pendingCount: number
}

/** Kopie jednego filmu albo wpisy jednego serialu na jednym serwerze, razem z tym, co serwer o nim podał. */
export interface Group {
  instanceId: string
  instanceName: string
  key: string
  type: 'movie' | 'series'
  reason: 'missing_id' | 'conflict' | 'new_film' | 'ignored' | null
  title: string
  originalTitle: string | null
  year: number | null
  language: string | null
  ids: { imdb: string | null; tmdb: string | null; tvdb: string | null }
  copies: number
  decided: boolean
}

export interface MovieRow {
  mediaId: string
  title: string
  year: number | null
}

export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
  ) {
    super(code)
  }
}

let csrfToken = ''

/** Wszystkie zapytania do API. Plik (Blob) wysyła bez zmian, resztę jako JSON. Sam dokłada i zapamiętuje token CSRF. */
export async function api<T>(method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  let response: Response
  try {
    response = await fetch(path, {
      method,
      signal,
      headers: {
        ...(body === undefined || body instanceof Blob ? {} : { 'Content-Type': 'application/json' }),
        ...(method !== 'GET' && csrfToken ? { 'X-CSRF-Token': csrfToken } : {}),
      },
      body: body === undefined || body instanceof Blob ? body : JSON.stringify(body),
    })
  } catch {
    throw new ApiError(0, 'network')
  }
  const text = await response.text()
  let data: any
  try {
    data = text ? JSON.parse(text) : undefined
  } catch {
    data = undefined
  }
  if (!response.ok) throw new ApiError(response.status, data?.error?.code ?? 'unknown')
  if (typeof data?.csrfToken === 'string') csrfToken = data.csrfToken
  return data as T
}
