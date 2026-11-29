<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { connectorAppsApi, type ConnectorAppInput, type ConnectorAppView } from '../../api/connectorApps'
import { ApiError } from '../../api/http'
import { incomingApi, type SourceStatus } from '../../api/incoming'
import { loc, sourcesApi, type ProviderInfo } from '../../api/sources'
import { providerIcon, useProviders } from '../../composables/useProviders'
import { connectAction, connectionState } from '../../lib/connections'
import { suggestedSources, wizardReturnTo } from '../../lib/setupWizard'
import ConnectorAppCard from '../sources/ConnectorAppCard.vue'
import ProviderIcon from '../sources/ProviderIcon.vue'

/**
 * Wizard step "Connect": a compact gallery of the sources most useful for the team picked on the week step, from
 * the provider catalog. Connect starts the provider's sign-in with returnTo, so its callback comes back here.
 * Sources that need consent go through the consent screen first (and come back here too). An admin whose OAuth
 * app isn't set up yet sets it up inline, with the same card as Settings → Connections.
 */
const props = defineProps<{ admin: boolean; teamName: string | null; template: string | null }>()
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const catalog = useProviders()

const statuses = ref<SourceStatus[]>([])
const apps = ref<ConnectorAppView[]>([])
const openApp = ref<string | null>(null)
const busy = ref<string | null>(null)
const appErrors = ref<Record<string, string[]>>({})
const message = ref<{ text: string; bad: boolean } | null>(null)

async function load() {
  const [s] = await Promise.all([incomingApi.sourcesStatus().catch(() => null), catalog.reload()])
  statuses.value = s?.sources ?? []
}
onMounted(load)

// The provider's callback came back here: ?connected=gmail, or a failure under the provider's key (?google=denied).
onMounted(() => {
  const q = route.query
  if (typeof q.connected === 'string') {
    message.value = { text: t('connections.connected', { name: catalog.name(q.connected === 'calendar' ? 'google-calendar' : q.connected) }), bad: false }
  } else {
    const failure = Object.values(q).find((v): v is string => typeof v === 'string' && ['denied', 'failed', 'scope', 'invalid'].includes(v))
    if (failure) message.value = { text: t(`connections.callback.${failure}`), bad: true }
  }
  if (message.value) void router.replace({ query: {} })
})

const sources = computed(() => suggestedSources(catalog.providers.value, props.template, props.admin))
const stateOf = (info: ProviderInfo) => connectionState(statuses.value.find((s) => s.provider === info.provider))
const appName = (info: ProviderInfo) => {
  const app = catalog.apps.value.find((a) => a.key === info.app)
  return app ? loc(app.name, locale.value) : loc(info.name, locale.value)
}
const usedBy = (app: ConnectorAppView) => app.providers.map((p) => catalog.name(p)).join(', ')
const shownApp = computed(() => apps.value.find((a) => a.key === openApp.value) ?? null)

async function connect(info: ProviderInfo) {
  busy.value = info.provider
  message.value = null
  try {
    const { url } = await sourcesApi.connect(info, false, wizardReturnTo)
    window.location.assign(url)
  } catch (e) {
    message.value = { text: e instanceof ApiError && e.status === 409 ? t('connections.notSetUp') : t('connections.failed'), bad: true }
    busy.value = null
  }
}

async function setUp(info: ProviderInfo) {
  if (!apps.value.length) apps.value = await connectorAppsApi.list().catch(() => [])
  openApp.value = openApp.value === info.app ? null : info.app
}

async function saveApp(app: ConnectorAppView, input: ConnectorAppInput) {
  busy.value = `app:${app.key}`
  appErrors.value = {}
  try {
    await connectorAppsApi.save(app.key, input)
    const [list] = await Promise.all([connectorAppsApi.list(), catalog.reload()])
    apps.value = list
    openApp.value = null
    message.value = { text: t('setup.wizard.connect.appSaved', { name: loc(app.name, locale.value) }), bad: false }
  } catch (e) {
    if (e instanceof ApiError && e.status === 400) appErrors.value = e.fieldErrors
    else message.value = { text: e instanceof ApiError && e.status === 409 ? t('setup.wizard.connect.appLocked') : t('setup.wizard.connect.appFailed'), bad: true }
  } finally {
    busy.value = null
  }
}

async function copy(text: string) {
  await navigator.clipboard?.writeText(text).catch(() => undefined)
  message.value = { text: t('connections.copied'), bad: false }
}

defineExpose({ save: async () => true })
</script>

<template>
  <div class="connect">
    <div>
      <h1 class="h1">{{ t('setup.wizard.connect.title') }}</h1>
      <p class="muted lead">{{ teamName ? t('setup.wizard.connect.leadTeam', { team: teamName }) : t('setup.wizard.connect.lead') }}</p>
    </div>
    <p v-if="message" class="banner" :class="{ bad: message.bad }" role="status">{{ message.text }}</p>

    <div v-if="sources.length" class="gallery">
      <div v-for="info in sources" :key="info.provider" class="src" :data-provider="info.provider" :data-state="stateOf(info)">
        <ProviderIcon :provider="info.provider" :icon="providerIcon(info.icon)" />
        <div class="txt">
          <div class="t">{{ loc(info.name, locale) }}</div>
          <div class="s">{{ loc(info.summary, locale) }}</div>
        </div>
        <div class="act">
          <span v-if="stateOf(info) === 'connected'" class="chip ok">{{ t('setup.wizard.connect.connected') }}</span>
          <template v-else>
            <RouterLink v-if="connectAction(info) === 'consent'" class="btn sm pri" :aria-label="t('setup.wizard.connect.reviewLabel', { name: loc(info.name, locale) })" :to="{ name: 'settings-consent', query: { provider: info.provider, returnTo: wizardReturnTo } }">
              {{ t('setup.wizard.connect.review') }}
            </RouterLink>
            <button v-else-if="connectAction(info) === 'connect'" class="btn sm pri" type="button" :disabled="busy === info.provider"
              :aria-label="t('setup.wizard.connect.connectLabel', { name: loc(info.name, locale) })" @click="connect(info)">{{ t('setup.wizard.connect.connect') }}</button>
            <button v-else-if="connectAction(info) === 'unavailable' && admin && info.app" class="btn sm" type="button" :aria-expanded="openApp === info.app"
              :aria-label="t('setup.wizard.connect.setUpLabel', { app: appName(info) })" @click="setUp(info)">
              {{ t('setup.wizard.connect.setUp') }}
            </button>
            <span v-else-if="connectAction(info) === 'unavailable'" class="s">{{ t('setup.wizard.connect.askAdmin', { app: appName(info) }) }}</span>
            <RouterLink v-else-if="admin" class="btn sm" :to="{ name: info.scope === 'org' ? 'settings-connector-apps' : 'settings-connections' }">{{ t('setup.wizard.connect.openConnections') }}</RouterLink>
          </template>
        </div>
      </div>
    </div>
    <p v-else class="s">{{ catalog.providers.value.length ? t('setup.wizard.connect.none') : t('common.loading') }}</p>

    <ConnectorAppCard v-if="shownApp" :key="shownApp.key" :app="shownApp" :used-by="usedBy(shownApp)" :busy="busy === `app:${shownApp.key}`" :errors="appErrors"
      @save="(input) => saveApp(shownApp!, input)" @remove="openApp = null" @copy="copy" />

    <p class="s"><RouterLink :to="{ name: 'settings-connections' }">{{ t('setup.wizard.connect.more') }}</RouterLink></p>
  </div>
</template>

<style scoped>
.connect { display: flex; flex-direction: column; gap: 18px; }
.lead { margin: 6px 0 0; }
.banner { margin: 0; }
.gallery { display: grid; grid-template-columns: repeat(auto-fill, minmax(min(300px, 100%), 1fr)); gap: 10px; }
/* Icon and text share the row with the action while there's room; a long action wraps under them instead of squeezing the text. */
.src { display: flex; flex-wrap: wrap; align-items: center; gap: 10px 12px; padding: 12px; border: 1px solid var(--line); border-radius: var(--radius); background: var(--surface); min-inline-size: 0; }
.src[data-state='connected'] { border-color: var(--yes-line); background: var(--yes-bg); }
.txt { flex: 1 1 11rem; min-inline-size: 0; }
.txt .t { overflow-wrap: anywhere; }
.txt .s { overflow: hidden; display: -webkit-box; -webkit-line-clamp: 2; line-clamp: 2; -webkit-box-orient: vertical; }
.act { flex: none; margin-inline-start: auto; max-inline-size: 100%; }
.act > .s { display: block; }
</style>
