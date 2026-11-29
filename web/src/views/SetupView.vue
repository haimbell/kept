<script setup lang="ts">
import { reactive, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../api/http'
import { setupApi, type SetupRequest } from '../api/setup'
import { locales, setLocale, type Locale } from '../i18n'
import { signedIn } from '../session'
import StepIndicator from '../components/setup/StepIndicator.vue'
import { stepsFor } from '../lib/setupWizard'

const { t, locale } = useI18n()
const router = useRouter()

const timeZones = Intl.supportedValuesOf('timeZone')
const form = reactive<SetupRequest>({
  orgName: '',
  mode: 'organisation',
  displayName: '',
  email: '',
  password: '',
  language: locale.value,
  timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
})
const errors = ref<Record<string, string[]>>({})
const failed = ref(false)
const busy = ref(false)

watch(() => form.language, (value) => setLocale(value as Locale))

async function submit() {
  busy.value = true
  errors.value = {}
  failed.value = false
  try {
    const user = await setupApi.setup(form)
    signedIn(user)
    // Step 1 done: on into the wizard (your team & week, connect, AI, chatbot, start).
    await router.push({ name: 'setup-step', params: { step: stepsFor(user)[0]! } })
  } catch (e) {
    if (e instanceof ApiError && e.status === 400) errors.value = e.fieldErrors
    else if (e instanceof ApiError && e.status === 409) await router.push({ name: 'login' })
    else failed.value = true
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="page">
    <div class="brand">{{ t('app.name') }}</div>
    <StepIndicator :steps="['account', 'week', 'connect', 'ai', 'chatbot', 'start']" current="account" />
    <form class="card form" novalidate @submit.prevent="submit">
      <div>
        <h1 class="h1">{{ t('setup.title') }}</h1>
        <p class="muted">{{ t('setup.lead') }}</p>
      </div>

      <fieldset class="field">
        <legend>{{ t('setup.mode') }}</legend>
        <div class="pills">
          <label class="pill" :class="{ on: form.mode === 'organisation' }"><input v-model="form.mode" type="radio" value="organisation" />{{ t('setup.modeOrganisation') }}</label>
          <label class="pill" :class="{ on: form.mode === 'solo' }"><input v-model="form.mode" type="radio" value="solo" />{{ t('setup.modeSolo') }}</label>
        </div>
      </fieldset>

      <label class="field">{{ t('setup.orgName') }}<input v-model="form.orgName" required maxlength="200" autocomplete="organization" /><small v-if="errors.orgName" class="error">{{ errors.orgName[0] }}</small></label>
      <label class="field">{{ t('setup.displayName') }}<input v-model="form.displayName" required maxlength="200" autocomplete="name" /><small v-if="errors.displayName" class="error">{{ errors.displayName[0] }}</small></label>
      <label class="field">{{ t('setup.email') }}<input v-model="form.email" type="email" required autocomplete="email" dir="ltr" /><small v-if="errors.email" class="error">{{ errors.email[0] }}</small></label>
      <label class="field">{{ t('setup.password') }}<input v-model="form.password" type="password" required minlength="10" autocomplete="new-password" dir="ltr" /><small :class="errors.password ? 'error' : 'muted'">{{ errors.password?.[0] ?? t('setup.passwordHint') }}</small></label>

      <div class="row">
        <label class="field">{{ t('setup.language') }}
          <select v-model="form.language"><option v-for="l in locales" :key="l.code" :value="l.code">{{ l.name }}</option></select>
        </label>
        <label class="field">{{ t('setup.timeZone') }}
          <select v-model="form.timeZone" dir="ltr"><option v-for="z in timeZones" :key="z" :value="z">{{ z }}</option></select>
          <small v-if="errors.timeZone" class="error">{{ errors.timeZone[0] }}</small>
        </label>
      </div>

      <p v-if="failed" class="error" role="alert">{{ t('errors.generic') }}</p>
      <button class="btn pri" type="submit" :disabled="busy">{{ t('setup.submit') }}</button>
    </form>
  </div>
</template>
