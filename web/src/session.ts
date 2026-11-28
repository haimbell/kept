import { ref } from 'vue'
import { api, ApiError, type CurrentUser } from './api'
import { setLocale } from './i18n'

export const currentUser = ref<CurrentUser | null>(null)
let needsSetup: boolean | null = null

export function signedIn(user: CurrentUser) {
  currentUser.value = user
  needsSetup = false
  setLocale(user.language)
}

export function signedOut() {
  currentUser.value = null
}

/** Where a visitor must go first: setup on a fresh install, login when signed out, else nowhere. */
export async function requiredStop(): Promise<'setup' | 'login' | null> {
  needsSetup ??= (await api.setupStatus()).needsSetup
  if (needsSetup) return 'setup'
  if (currentUser.value) return null
  try {
    signedIn(await api.me())
    return null
  } catch (e) {
    if (e instanceof ApiError && e.status === 401) return 'login'
    throw e
  }
}
