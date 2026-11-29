import { reactive, ref } from 'vue'
import { ApiError } from '../api/http'
import { setupApi, type SetupWeek } from '../api/setup'
import { setLocale, type Locale } from '../i18n'
import { currentUser } from '../session'

/**
 * My settings' Hours and Language screens: the same "Your week" record the setup wizard writes (GET/PUT
 * /api/setup/week). Each screen edits its own fields and saves the rest as loaded, so recurring work is left as it is
 * (the server only adds or updates recurring rows, never removes them). One start and end for every working day, as
 * in the wizard.
 */
export function useMyWeek() {
  const form = reactive<SetupWeek>({ days: [], start: '09:00', end: '17:00', timeZone: '', language: 'en', recurring: [] })
  const loaded = ref(false)
  const failed = ref(false)
  const saving = ref(false)
  const saved = ref(false)
  const saveFailed = ref(false)
  const errors = ref<Record<string, string[]>>({})

  async function load() {
    try {
      Object.assign(form, await setupApi.week())
      failed.value = false
    } catch {
      failed.value = true
    } finally {
      loaded.value = true
    }
  }

  /** Saves the form; true when it went through. A new language applies at once and to the signed-in session. */
  async function save(): Promise<boolean> {
    saving.value = true
    saved.value = false
    saveFailed.value = false
    errors.value = {}
    try {
      await setupApi.saveWeek({ ...form, recurring: form.recurring.map((r) => ({ ...r })) })
      const user = currentUser.value
      if (user) currentUser.value = { ...user, timeZone: form.timeZone, language: form.language as Locale }
      setLocale(form.language as Locale)
      saved.value = true
      return true
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) errors.value = e.fieldErrors
      else saveFailed.value = true
      return false
    } finally {
      saving.value = false
    }
  }

  return { form, loaded, failed, saving, saved, saveFailed, errors, load, save }
}
