<script setup lang="ts">
import { computed, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { authApi } from '../api/auth'
import { ApiError } from '../api/http'
import { currentUser, signedIn, signedOut } from '../session'
import { isServerPath, safeNext } from '../lib/next'

/**
 * Set a new password. Someone signed in with an admin's one-time password lands here before anything else (the router
 * holds them, and so does the API); anyone else opens it from the profile menu. Either way, success goes on to `?next=`.
 */
const { t } = useI18n()
const router = useRouter()
const route = useRoute()

const first = computed(() => !!currentUser.value?.mustChangePassword)
const next = computed(() => safeNext(route.query.next))
const current = ref('')
const password = ref('')
const confirm = ref('')
const error = ref<string | null>(null)
const busy = ref(false)

async function submit() {
  error.value = password.value.length < 10 ? t('password.tooShort') : password.value !== confirm.value ? t('password.mismatch') : null
  if (error.value) return
  busy.value = true
  try {
    signedIn(await authApi.changePassword(current.value, password.value))
    if (next.value && isServerPath(next.value)) window.location.assign(next.value)
    else await router.push(next.value ?? { name: 'today' })
  } catch (e) {
    if (e instanceof ApiError && e.status === 401) {
      signedOut()
      await router.push({ name: 'login' })
      return
    }
    error.value = !(e instanceof ApiError) || e.status !== 400 ? t('errors.generic')
      : e.fieldErrors.currentPassword ? t('password.wrongCurrent') : t('password.rejected')
  } finally {
    busy.value = false
  }
}

async function signOut() {
  await authApi.logout()
  signedOut()
  await router.push({ name: 'login' })
}
</script>

<template>
  <div class="page">
    <div class="brand">{{ t('app.name') }}</div>
    <form class="card form narrow" @submit.prevent="submit">
      <h1 class="h1">{{ first ? t('password.firstTitle') : t('password.title') }}</h1>
      <p v-if="first" class="muted">{{ t('password.firstHint') }}</p>
      <label class="field">{{ first ? t('password.oneTime') : t('password.current') }}<input v-model="current" type="password" required autocomplete="current-password" dir="ltr" /></label>
      <label class="field">
        {{ t('password.new') }}
        <input v-model="password" type="password" required minlength="10" autocomplete="new-password" dir="ltr" />
        <small class="muted">{{ t('password.newHint') }}</small>
      </label>
      <label class="field">{{ t('password.confirm') }}<input v-model="confirm" type="password" required autocomplete="new-password" dir="ltr" /></label>
      <p v-if="error" class="error" role="alert">{{ error }}</p>
      <button class="btn pri" type="submit" :disabled="busy">{{ t('password.submit') }}</button>
      <button v-if="first" class="btn" type="button" @click="signOut">{{ t('password.signOut') }}</button>
      <RouterLink v-else class="btn" :to="next ?? { name: 'today' }">{{ t('password.cancel') }}</RouterLink>
    </form>
  </div>
</template>
