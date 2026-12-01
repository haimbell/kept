<script setup lang="ts">
import { computed, nextTick, onMounted, reactive, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { notificationsApi, type NotificationChannel, type NotificationSettings, type NotificationsInfo, type PushDevice } from '../../api/notifications'
import { slackNote } from '../../lib/push'
import { currentEnvironment, pushBlock } from '../../lib/push'
import { checkPush, subscribeThisBrowser } from '../../composables/usePushGate'
import { currentUser } from '../../session'
import { desktopEndpoint, desktopOffer, keptDesktop, type DesktopOffer } from '../../lib/desktop'
import DesktopDownload from '../../components/DesktopDownload.vue'
import OwnReminderLevel from '../../components/settings/OwnReminderLevel.vue'

/**
 * Notifications (My settings): Web Push to this phone or computer. Turning it on asks the browser's permission only
 * on that click. Then: which kinds to send (Act now, Needs you, the morning message, check-ins), where they go (push,
 * a Slack DM from the Kept bot, or both, with what Slack still needs), the person's own reminder level for tasks someone
 * gives them (read-only: their manager sets it; not shown in a solo workspace), the devices that get them with Remove, and a test
 * push. Pushes wait outside the person's working hours. Where push can't work (no HTTPS, an iPhone outside the Home
 * Screen app, an old iOS) the page says what to do instead. On a Mac or Windows browser it offers the desktop app
 * (#desktop, which the profile menu links to).
 */
const { t, locale } = useI18n()
const info = ref<NotificationsInfo | null>(null)
const failed = ref(false)
const busy = ref<'enable' | 'test' | 'settings' | string | null>(null)
const message = ref<{ kind: 'ok' | 'error'; text: string } | null>(null)
/** This browser's push endpoint, when it has a subscription. */
const endpoint = ref<string | null>(null)
const permission = ref<NotificationPermission | 'unsupported'>('default')
const settings = reactive<NotificationSettings>({ actNow: true, needsYou: true, morning: true, checkIns: true, channel: 'push' })

const env = currentEnvironment()
// In the Kept desktop app the app itself is the device (it pairs when signed in), so the browser's push checks don't apply.
const desktop = keptDesktop() !== null
const block = desktop ? null : pushBlock(env, navigator.maxTouchPoints > 1)
const thisDevice = computed(() => info.value?.devices.find((d) => d.endpoint === endpoint.value) ?? null)
const zone = computed(() => currentUser.value?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone)

async function load() {
  try {
    info.value = await notificationsApi.get()
    Object.assign(settings, info.value.settings)
    failed.value = false
  } catch {
    failed.value = true
  }
  permission.value = 'Notification' in window ? Notification.permission : 'unsupported'
  if (desktop) {
    endpoint.value = await desktopEndpoint()
  } else if (block === null) {
    const registration = await navigator.serviceWorker.getRegistration('/')
    endpoint.value = (await registration?.pushManager.getSubscription())?.endpoint ?? null
  }
}
const route = useRoute()
const offer = ref<DesktopOffer | null>(null)
// From the profile menu's "Get the desktop app", also when this page is already open.
async function showDesktop() {
  if (route.hash !== '#desktop' || !offer.value) return
  await nextTick()
  document.getElementById('desktop')?.scrollIntoView({ block: 'start' })
}
onMounted(async () => {
  offer.value = await desktopOffer()
  await load()
  await showDesktop()
})
watch(() => route.hash, showDesktop)

/** Asks permission (only on the click), then subscribes this browser with the install's key and registers it. */
async function enable() {
  if (!info.value || busy.value) return
  busy.value = 'enable'
  message.value = null
  try {
    permission.value = await Notification.requestPermission()
    if (permission.value !== 'granted') return
    await subscribeThisBrowser(info.value)
    await load()
    void checkPush()
    message.value = { kind: 'ok', text: t('notifications.enabled') }
  } catch {
    message.value = { kind: 'error', text: t('notifications.enableFailed') }
  } finally {
    busy.value = null
  }
}

async function remove(device: PushDevice) {
  busy.value = device.id
  message.value = null
  try {
    await notificationsApi.removeDevice(device.id)
    // Removing this browser also drops its subscription, so nothing is left behind.
    if (device.endpoint === endpoint.value) {
      const registration = await navigator.serviceWorker.getRegistration('/')
      await (await registration?.pushManager.getSubscription())?.unsubscribe()
    }
    await load()
    // Kept needs this browser's notifications: without them the turn-on page comes back.
    if (device.endpoint === endpoint.value) void checkPush()
  } catch {
    message.value = { kind: 'error', text: t('notifications.removeFailed') }
  } finally {
    busy.value = null
  }
}

async function test() {
  busy.value = 'test'
  message.value = null
  try {
    const result = await notificationsApi.test()
    message.value = result.delivered > 0
      ? { kind: 'ok', text: t('notifications.testSent', { n: result.delivered }, result.delivered) }
      : { kind: 'error', text: t('notifications.testFailed') }
    if (result.removed > 0) await load()
  } catch {
    message.value = { kind: 'error', text: t('notifications.testFailed') }
  } finally {
    busy.value = null
  }
}

type Kind = 'actNow' | 'needsYou' | 'morning' | 'checkIns'

async function save<K extends Kind | 'channel'>(key: K, value: NotificationSettings[K]) {
  const before = settings[key]
  settings[key] = value
  busy.value = 'settings'
  try {
    Object.assign(settings, await notificationsApi.saveSettings({ ...settings }))
  } catch {
    settings[key] = before
    message.value = { kind: 'error', text: t('settings.saveFailed') }
  } finally {
    busy.value = null
  }
}

const when = (iso: string) => new Intl.DateTimeFormat(locale.value, { timeZone: zone.value, day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', hourCycle: 'h23' }).format(new Date(iso))
const kinds: { key: Kind; hint: string }[] = [
  { key: 'actNow', hint: 'notifications.actNowHint' },
  { key: 'needsYou', hint: 'notifications.needsYouHint' },
  { key: 'morning', hint: 'notifications.morningHint' },
  { key: 'checkIns', hint: 'notifications.checkInsHint' },
]
const channels: NotificationChannel[] = ['push', 'slack', 'both']
/** What Slack still needs before DMs work for this person, or null when they do. */
const slack = computed(() => (info.value ? slackNote(info.value.slack) : null))
</script>

<template>
  <p v-if="failed" class="card error" role="alert">{{ t('settings.loadFailed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <p v-else-if="!info" class="muted">{{ t('common.loading') }}</p>
  <div v-else class="stack">
    <section class="card mine" aria-labelledby="push-h">
      <div>
        <h2 id="push-h" class="h2">{{ t('settings.notifications') }}</h2>
        <p class="s">{{ t('notifications.lead') }}</p>
      </div>

      <div v-if="block" class="banner warn" role="note">
        <b>{{ t(`notifications.block.${block}.title`) }}</b>
        <span>{{ t(`notifications.block.${block}.text`) }}</span>
      </div>
      <div v-else-if="permission === 'denied'" class="banner warn" role="note">
        <b>{{ t('notifications.denied.title') }}</b>
        <span>{{ t('notifications.denied.text') }}</span>
      </div>

      <div class="here">
        <div class="here-t">
          <b>{{ t('notifications.thisDevice') }}</b>
          <span class="s">{{ thisDevice ? t('notifications.onHere', { label: thisDevice.label }) : t('notifications.offHere') }}</span>
        </div>
        <span v-if="thisDevice" class="chip ok">{{ t('notifications.on') }}</span>
        <button v-else class="btn pri" type="button" :disabled="desktop || !!block || permission === 'denied' || busy !== null" @click="enable">
          {{ busy === 'enable' ? t('notifications.enabling') : t('notifications.enable') }}
        </button>
      </div>

      <div class="acts">
        <button class="btn" type="button" :disabled="info.devices.length === 0 || busy !== null" @click="test">{{ busy === 'test' ? t('notifications.testing') : t('notifications.test') }}</button>
        <span v-if="message" class="s" :class="message.kind === 'ok' ? 'ok' : 'error'" :role="message.kind === 'ok' ? 'status' : 'alert'">{{ message.text }}</span>
      </div>
    </section>

    <section v-if="offer" id="desktop" class="card mine" aria-labelledby="desktop-h">
      <div>
        <h2 id="desktop-h" class="h2">{{ t('desktopApp.title') }}</h2>
        <p class="s">{{ t('desktopApp.lead') }}</p>
      </div>
      <DesktopDownload :offer="offer" />
    </section>

    <section class="card mine" aria-labelledby="kinds-h">
      <div>
        <h2 id="kinds-h" class="h2">{{ t('notifications.kindsTitle') }}</h2>
        <p class="s">
          {{ t('notifications.quiet') }}
          <RouterLink :to="{ name: 'settings-hours' }">{{ t('settings.hours') }}</RouterLink>
        </p>
      </div>
      <label v-for="k in kinds" :key="k.key" class="tog kind">
        <input type="checkbox" :checked="settings[k.key]" :disabled="busy === 'settings'" @change="save(k.key, ($event.target as HTMLInputElement).checked)" />
        <span><b>{{ t(`notifications.kinds.${k.key}`) }}</b><span class="s">{{ t(k.hint) }}</span></span>
      </label>
    </section>

    <section class="card mine" aria-labelledby="where-h">
      <div>
        <h2 id="where-h" class="h2">{{ t('notifications.whereTitle') }}</h2>
        <p class="s">{{ t('notifications.whereLead') }}</p>
      </div>
      <div class="where" role="radiogroup" :aria-labelledby="'where-h'">
        <label v-for="c in channels" :key="c" class="tog kind">
          <input type="radio" name="channel" :value="c" :checked="settings.channel === c"
            :disabled="busy === 'settings' || (c !== 'push' && slack === 'noBot')" @change="save('channel', c)" />
          <span><b>{{ t(`notifications.channel.${c}`) }}</b></span>
        </label>
      </div>
      <div v-if="slack && (settings.channel !== 'push' || slack !== 'noBot')" class="banner" :class="{ warn: settings.channel !== 'push' }" role="note">
        <b>{{ t(`notifications.slack.${slack}.title`) }}</b>
        <span>
          {{ t(`notifications.slack.${slack}.text`, { url: info.slack.publicUrl ?? '' }) }}
          <RouterLink v-if="slack === 'notConnected'" :to="{ name: 'settings-connections' }">{{ t('settings.connections') }}</RouterLink>
        </span>
      </div>
    </section>

    <section v-if="currentUser?.org.mode !== 'solo'" class="card mine" aria-labelledby="own-level-h">
      <OwnReminderLevel :level="info.reminders" />
    </section>

    <section class="card mine" aria-labelledby="devices-h">
      <h2 id="devices-h" class="h2">{{ t('notifications.devices') }}</h2>
      <p v-if="info.devices.length === 0" class="s">{{ t('notifications.noDevices') }}</p>
      <ul v-else class="devices">
        <li v-for="d in info.devices" :key="d.id">
          <div class="dev-t">
            <b>{{ d.label }} <span v-if="d.endpoint === endpoint" class="chip accent">{{ t('notifications.thisOne') }}</span></b>
            <span class="s">
              {{ t('notifications.added', { when: when(d.createdAt) }) }}
              <template v-if="d.failures > 0"> · <span class="error">{{ t('notifications.failures', { n: d.failures }, d.failures) }}</span></template>
              <template v-else-if="d.lastSuccessAt"> · {{ t('notifications.lastSent', { when: when(d.lastSuccessAt) }) }}</template>
            </span>
          </div>
          <button class="btn sm danger" type="button" :disabled="busy !== null" @click="remove(d)">{{ t('notifications.remove') }}</button>
        </li>
      </ul>
    </section>
  </div>
</template>

<style scoped>
.stack { display: flex; flex-direction: column; gap: 16px; max-inline-size: 720px; }
.mine { padding: 24px; display: flex; flex-direction: column; gap: 16px; }
.h2 { margin: 0; font-size: 18px; }
.mine .s { margin: 4px 0 0; }
.banner { display: flex; flex-direction: column; gap: 4px; margin: 0; }
.here { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; padding: 14px; border: 1px solid var(--line); border-radius: var(--radius-sm); background: var(--bg); }
.here-t { display: flex; flex-direction: column; gap: 2px; flex: 1 1 220px; }
.here-t .s { margin: 0; }
.acts { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; }
.acts .s { margin: 0; }
.kind { display: flex; align-items: flex-start; gap: 10px; font-size: 14px; cursor: pointer; }
.kind input { flex: none; inline-size: 16px; block-size: 16px; margin: 2px 0 0; }
.kind > span { display: flex; flex-direction: column; gap: 2px; }
.kind .s { margin: 0; }
.where { display: flex; flex-wrap: wrap; gap: 16px; }
.devices { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; }
.devices li { display: flex; align-items: center; gap: 12px; padding-block: 12px; border-block-start: 1px solid var(--line-soft); }
.devices li:first-child { border-block-start: 0; padding-block-start: 0; }
.dev-t { display: flex; flex-direction: column; gap: 2px; flex: 1 1 auto; min-inline-size: 0; }
.dev-t .s { margin: 0; }
.ok { color: var(--ok-ink); }
</style>
