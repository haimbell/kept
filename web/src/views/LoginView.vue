<script setup lang="ts">
import { ref } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { api, ApiError } from '../api'
import { signedIn } from '../session'

const { t } = useI18n()
const router = useRouter()
const email = ref('')
const password = ref('')
const error = ref<string | null>(null)
const busy = ref(false)

async function submit() {
  busy.value = true
  error.value = null
  try {
    signedIn(await api.login(email.value, password.value))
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
      <label class="field">{{ t('login.email') }}<input v-model="email" type="email" required autocomplete="email" dir="ltr" /></label>
      <label class="field">{{ t('login.password') }}<input v-model="password" type="password" required autocomplete="current-password" dir="ltr" /></label>
      <p v-if="error" class="error" role="alert">{{ error }}</p>
      <button class="btn pri" type="submit" :disabled="busy">{{ t('login.submit') }}</button>
    </form>
  </div>
</template>
