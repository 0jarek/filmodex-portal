import { api, ApiError } from './api'

/** Okno przeglądarki z passkey. Zamknięcie go to nie awaria, więc ma własny komunikat. */
async function ask(open: () => Promise<Credential | null>) {
  try {
    return ((await open()) as PublicKeyCredential).toJSON()
  } catch {
    throw new ApiError(0, 'passkey_cancelled')
  }
}

/** Potwierdza passkey: loguje albo potwierdza tożsamość, zależnie od adresu. */
export async function passkeyTo(path: '/api/passkeys/login' | '/api/account/confirm/passkey') {
  const options = await api<PublicKeyCredentialRequestOptionsJSON>('POST', '/api/passkeys/options', {})
  await api('POST', path, await ask(() => navigator.credentials.get({ publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(options) })))
}

export async function addPasskey(name: FormDataEntryValue | null) {
  const options = await api<PublicKeyCredentialCreationOptionsJSON>('POST', '/api/account/passkeys/options', {})
  const credential = await ask(() => navigator.credentials.create({ publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(options) }))
  return api<{ recoveryCodes: string[] | null }>('POST', '/api/account/passkeys', { name, credential })
}
