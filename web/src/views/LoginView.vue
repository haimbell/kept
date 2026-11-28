<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { authApi } from '../api/auth'
import { ApiError } from '../api/http'
import { signedIn } from '../session'

const { t } = useI18n()
const router = useRouter()
const route = useRoute()
const email = ref('')
const password = ref('')
const error = ref<string | null>(route.query.error === 'sso' ? t('login.ssoFailed') : null)
const sso = ref<{ name: string } | null>(null)

// The button only shows when an OIDC provider is configured; failure to ask just hides it.
onMounted(async () => {
  sso.value = (await authApi.providers().catch(() => null))?.oidc ?? null
})
const busy = ref(false)

async function submit() {
  busy.value = true
  error.value = null
  try {
    signedIn(await authApi.login(email.value, password.value))
    await router.push({ name: 'today' })
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 401 ? t('login.failed') : t('errors.generic')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="page">
    <div class="brand">{{ t('app.name') }}</div>
    <form class="card form narrow" @submit.prevent="submit">
      <h1 class="h1">{{ t('login.title') }}</h1>
      <template v-if="sso">
        <a class="btn" href="/api/auth/oidc/login">{{ t('login.sso', { name: sso.name }) }}</a>
        <div class="or muted">{{ t('login.or') }}</div>
      </template>
      <label class="field">{{ t('login.email') }}<input v-model="email" type="email" required autocomplete="email" dir="ltr" /></label>
      <label class="field">{{ t('login.password') }}<input v-model="password" type="password" required autocomplete="current-password" dir="ltr" /></label>
      <p v-if="error" class="error" role="alert">{{ error }}</p>
      <button class="btn pri" type="submit" :disabled="busy">{{ t('login.submit') }}</button>
    </form>
  </div>
</template>
