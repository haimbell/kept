<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { authApi, type InviteInfo } from '../api/auth'
import { ApiError } from '../api/http'
import { signedIn } from '../session'

/**
 * Where an invite link lands, signed out: who is joining which organisation, then choose a password (or continue with
 * single sign-on when it is set up) and go on into setup. A used or out-of-date link says so and points to sign-in.
 */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()

const guideUrl = 'https://github.com/haimbell/kept/blob/main/docs/getting-started.md'
const userId = String(route.query.user ?? '')
const token = String(route.query.token ?? '')

const info = ref<InviteInfo | null>(null)
const gone = ref(false)
const password = ref('')
const confirm = ref('')
const error = ref<string | null>(null)
const busy = ref(false)

onMounted(async () => {
  try {
    info.value = await authApi.invite(userId, token)
  } catch (e) {
    if (e instanceof ApiError && (e.status === 410 || e.status === 400)) gone.value = true
    else error.value = t('errors.generic')
  }
})

async function submit() {
  error.value = password.value.length < 10 ? t('welcome.tooShort') : password.value !== confirm.value ? t('welcome.mismatch') : null
  if (error.value) return
  busy.value = true
  try {
    signedIn(await authApi.acceptInvite(userId, token, password.value))
    // The router sends a new person on into the setup wizard.
    await router.push({ name: 'today' })
  } catch (e) {
    if (e instanceof ApiError && e.status === 410) gone.value = true
    else error.value = e instanceof ApiError && e.status === 400 ? t('welcome.rejected') : t('errors.generic')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="page">
    <div class="brand">{{ t('app.name') }}</div>
    <div v-if="gone" class="card form narrow">
      <h1 class="h1">{{ t('welcome.gone') }}</h1>
      <p class="muted">{{ t('welcome.goneHint') }}</p>
      <RouterLink class="btn pri" :to="{ name: 'login' }">{{ t('welcome.signIn') }}</RouterLink>
    </div>
    <form v-else-if="info" class="card form narrow" @submit.prevent="submit">
      <h1 class="h1">{{ t('welcome.title') }}</h1>
      <p class="muted">{{ t('welcome.lead', { org: info.org }) }}</p>
      <template v-if="info.sso">
        <a class="btn" href="/api/auth/oidc/login">{{ t('welcome.sso', { name: info.sso }) }}</a>
        <div class="or muted">{{ t('welcome.or') }}</div>
      </template>
      <label class="field">{{ t('welcome.email') }}<input :value="info.email" type="email" readonly autocomplete="username" dir="ltr" /></label>
      <label class="field">
        {{ t('welcome.password') }}
        <input v-model="password" type="password" required minlength="10" autocomplete="new-password" dir="ltr" />
        <small class="muted">{{ t('welcome.passwordHint') }}</small>
      </label>
      <label class="field">{{ t('welcome.confirm') }}<input v-model="confirm" type="password" required autocomplete="new-password" dir="ltr" /></label>
      <p v-if="error" class="error" role="alert">{{ error }}</p>
      <button class="btn pri" type="submit" :disabled="busy">{{ t('welcome.submit') }}</button>
      <a class="s guide" :href="guideUrl" target="_blank" rel="noopener">{{ t('welcome.guide') }}</a>
    </form>
    <p v-else-if="error" class="error" role="alert">{{ error }}</p>
  </div>
</template>

<style scoped>
.guide { text-align: center; color: var(--link); }
</style>
