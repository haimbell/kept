<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { authApi } from '../api/auth'
import { checkDesktopAgain, pushBusy, pushProblem, pushState, turnOnPush } from '../composables/usePushGate'
import { desktopOffer, type DesktopOffer } from '../lib/desktop'
import { siteSettings, type PushGate } from '../lib/push'
import { currentUser, signedOut } from '../session'
import DesktopDownload from './DesktopDownload.vue'
import Icon from './Icon.vue'

/**
 * The page Kept shows instead of the app while this browser can't get its notifications (push is required). Off: one
 * button that asks the browser. Denied: the browser won't ask again, so the steps for its site settings. On an iPhone
 * outside the Home Screen app, an old iOS, a browser without push or plain http: what to do instead. Delivery is
 * unchanged: pushes still wait for working hours and leave. On a Mac or Windows browser, the desktop app is offered as
 * the other way in (it shows notifications itself). Change password and Sign out stay one click away.
 */
const props = defineProps<{ state: Exclude<PushGate, null | 'checking'> }>()
const { t, tm, rt } = useI18n()
const router = useRouter()

const host = window.location.host
const browser = siteSettings(navigator.userAgent, navigator.maxTouchPoints > 1)
const steps = computed(() => {
  const key = props.state === 'denied' ? `pushGate.denied.steps.${browser}` : props.state === 'iosNotInstalled' ? 'pushGate.iosNotInstalled.steps' : null
  return key ? (tm(key) as unknown as Parameters<typeof rt>[0][]).map((s) => rt(s, { host })) : []
})
const title = computed(() => (props.state === 'off' ? t('pushGate.title') : t(`pushGate.${props.state}.title`)))
const lead = computed(() => (props.state === 'off' ? t('pushGate.lead') : t(`pushGate.${props.state}.lead`)))
const tile = computed(() => (props.state === 'off' || props.state === 'desktopPairing' ? '' : 'warn'))

async function checkAgain() {
  // Allowed in site settings: the permission is granted (or back to "ask"), so this turns on in one go.
  await turnOnPush()
  if (pushState.value === 'denied') pushProblem.value = 'stillBlocked'
}

const reload = () => window.location.reload()

const offer = ref<DesktopOffer | null>(null)
void desktopOffer().then((o) => (offer.value = o))

// The desktop app pairs itself a moment after signing in: nudge it and look again every few seconds until it has.
let timer: ReturnType<typeof setInterval> | null = null
onMounted(() => {
  if (props.state === 'desktopPairing') {
    void checkDesktopAgain()
    timer = setInterval(() => void checkDesktopAgain(), 3000)
  }
})
onBeforeUnmount(() => {
  if (timer) clearInterval(timer)
})

async function signOut() {
  await authApi.logout()
  signedOut()
  await router.push({ name: 'login' })
}
</script>

<template>
  <div class="page">
    <div class="brand">{{ t('app.name') }}</div>
    <section class="card form gate" aria-labelledby="gate-h">
      <span class="tile" :class="tile"><Icon name="attention" /></span>
      <h1 id="gate-h" class="h1">{{ title }}</h1>
      <p class="muted">{{ lead }}</p>

      <ol v-if="steps.length" class="steps">
        <li v-for="(s, i) in steps" :key="i">{{ s }}</li>
      </ol>

      <p v-if="state === 'desktopPairing'" class="s quiet" role="status">{{ t('pushGate.desktopPairing.wait') }}</p>
      <p v-if="state === 'off' || state === 'denied'" class="s quiet">{{ t('pushGate.quiet') }}</p>

      <div v-if="state === 'off'" class="acts">
        <button class="btn pri lg" type="button" :disabled="pushBusy" @click="turnOnPush">{{ pushBusy ? t('pushGate.enabling') : t('pushGate.enable') }}</button>
        <span class="s">{{ t('pushGate.asks') }}</span>
      </div>
      <div v-else-if="state === 'denied'" class="acts">
        <button class="btn pri lg" type="button" :disabled="pushBusy" @click="checkAgain">{{ pushBusy ? t('pushGate.enabling') : t('pushGate.checkAgain') }}</button>
        <button class="btn lg" type="button" @click="reload">{{ t('pushGate.reload') }}</button>
      </div>

      <p v-if="pushProblem" class="error" role="alert">{{ t(`pushGate.${pushProblem}`) }}</p>

      <div v-if="offer && state !== 'desktopPairing'" class="desk">
        <p class="s">{{ t('desktopApp.gateLead') }}</p>
        <DesktopDownload :offer="offer" compact />
      </div>

      <div class="who">
        <span class="s">{{ t('pushGate.signedInAs', { name: currentUser?.displayName ?? '' }) }}</span>
        <span class="links">
          <RouterLink class="btn sm" :to="{ name: 'password' }">{{ t('nav.changePassword') }}</RouterLink>
          <button class="btn sm" type="button" @click="signOut">{{ t('nav.signOut') }}</button>
        </span>
      </div>
    </section>
  </div>
</template>

<style scoped>
.page { justify-content: center; }
.brand { margin-block-end: 28px; }
.gate { max-inline-size: 520px; gap: 14px; }
.gate .h1 { font-size: 24px; }
.gate .tile { inline-size: 44px; block-size: 44px; }
.gate .tile :deep(svg) { inline-size: 22px; block-size: 22px; }
.steps { margin: 0; padding-inline-start: 22px; display: flex; flex-direction: column; gap: 6px; font-size: 14px; color: var(--ink-2); }
.quiet { margin: 0; }
.acts { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; margin-block-start: 4px; }
.error { margin: 0; font-size: 13px; }
.desk { display: flex; flex-direction: column; gap: 10px; padding-block-start: 14px; border-block-start: 1px solid var(--line-soft); }
.desk .s { margin: 0; }
.who { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; padding-block-start: 14px; margin-block-start: 4px; border-block-start: 1px solid var(--line-soft); }
.who .s { flex: 1 1 160px; }
.links { display: flex; gap: 8px; }
</style>
