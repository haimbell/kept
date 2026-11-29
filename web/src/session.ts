import { ref } from 'vue'
import { authApi, type CurrentUser } from './api/auth'
import { ApiError } from './api/http'
import { setupApi, type SetupProgress } from './api/setup'
import { setLocale } from './i18n'

export const currentUser = ref<CurrentUser | null>(null)
let needsSetup: boolean | null = null

export function signedIn(user: CurrentUser) {
  currentUser.value = user
  needsSetup = false
  setLocale(user.language)
}

/** The wizard's progress after a save, so the router and Today see it without reloading /api/me. */
export function setupProgressed(progress: SetupProgress) {
  if (currentUser.value) currentUser.value = { ...currentUser.value, setup: progress }
}

export function signedOut() {
  currentUser.value = null
}

/** Where a visitor must go first: setup on a fresh install, login when signed out, else nowhere. */
export async function requiredStop(): Promise<'setup' | 'login' | null> {
  needsSetup ??= (await setupApi.status()).needsSetup
  if (needsSetup) return 'setup'
  if (currentUser.value) return null
  try {
    signedIn(await authApi.me())
    return null
  } catch (e) {
    if (e instanceof ApiError && e.status === 401) return 'login'
    throw e
  }
}
