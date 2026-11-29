<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { isAdmin, isManager } from '../../api/auth'
import { ApiError } from '../../api/http'
import { incomingApi, type SourcesStatus } from '../../api/incoming'
import { mcpApi, type ConnectedClient, type McpInfo } from '../../api/mcp'
import { connectorAppsApi, type ConnectorAppInput, type ConnectorAppView } from '../../api/connectorApps'
import { loc, sourcesApi, type ConnectionsResponse, type ProviderInfo, type TwentyInput } from '../../api/sources'
import Icon from '../../components/Icon.vue'
import ConnectionCard from '../../components/sources/ConnectionCard.vue'
import ConnectorAppCard from '../../components/sources/ConnectorAppCard.vue'
import ProviderIcon from '../../components/sources/ProviderIcon.vue'
import { useProviders } from '../../composables/useProviders'
import { ago, sourceRows, type SourceRow } from '../../lib/connections'
import { currentUser } from '../../session'

/**
 * Connections (design: Connections). Everyone: the chatbots connected to Kept and their own sources (calendar,
 * mailbox, chat, docs), with connect and disconnect, status, last sync, error and what each reads. Managers: who on
 * their team connected each source, yes or no only. Admins: the OAuth apps, the CRM, shared inboxes and the policy
 * webhook keys. Sources come from the provider catalog, so a new connector shows up here without UI changes.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const catalog = useProviders()

const status = ref<SourcesStatus | null>(null)
const connections = ref<ConnectionsResponse | null>(null)
const clients = ref<ConnectedClient[]>([])
const mcp = ref<McpInfo | null>(null)
const apps = ref<ConnectorAppView[]>([])
const loaded = ref(false)
const busy = ref<string | null>(null)
const message = ref<{ text: string; bad: boolean } | null>(null)
const now = ref(new Date())

const admin = computed(() => isAdmin(currentUser.value))
const manager = computed(() => isManager(currentUser.value))

async function load() {
  now.value = new Date()
  const [s, c, cl, info, a] = await Promise.all([
    incomingApi.sourcesStatus().catch(() => null),
    sourcesApi.connections().catch(() => null),
    mcpApi.clients().catch(() => []),
    mcpApi.info().catch(() => null),
    admin.value ? connectorAppsApi.list().catch(() => []) : Promise.resolve([]),
    catalog.reload(),
  ])
  status.value = s
  connections.value = c
  clients.value = cl
  mcp.value = info
  apps.value = a
  loaded.value = true
}
onMounted(load)

// What the provider's callback said: ?connected=gmail, or a failure under the provider's key (?google=denied).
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

const statuses = computed(() => status.value?.sources ?? [])
const mine = computed(() => sourceRows(catalog.providers.value, statuses.value, 'user'))
const company = computed(() => sourceRows(catalog.providers.value, statuses.value, 'org'))
const personal = computed(() => catalog.providers.value.filter((p) => p.scope === 'user'))
const appName = (info: ProviderInfo) => {
  const app = catalog.apps.value.find((a) => a.key === info.app)
  return app ? loc(app.name, locale.value) : null
}
const note = (row: SourceRow) =>
  row.info.provider === 'gmail' && connections.value?.mailboxPoliciesOn ? t('connections.mailboxPolicies') : row.info.needsConsent ? t('connections.yourChoice') : null

async function act(key: string, work: () => Promise<void>) {
  busy.value = key
  message.value = null
  try {
    await work()
  } catch (e) {
    message.value = { text: e instanceof ApiError && e.status === 409 ? t('connections.notSetUp') : t('connections.failed'), bad: true }
  } finally {
    busy.value = null
  }
}

const connect = (row: SourceRow) =>
  act(row.info.provider, async () => {
    const { url } = await sourcesApi.connect(row.info, false)
    window.location.assign(url)
  })
const syncConnection = (key: string, id: string) =>
  act(key, async () => {
    const result = await sourcesApi.sync(id)
    await load()
    message.value = result.error ? { text: t('connections.error', { error: result.error }), bad: true } : { text: t('connections.synced'), bad: false }
  })
const disconnectConnection = (key: string, id: string, name: string) =>
  act(key, async () => {
    if (!window.confirm(t('connections.confirmDisconnect', { name }))) return
    await sourcesApi.disconnect(id)
    await load()
  })
const sync = (row: SourceRow) => syncConnection(row.info.provider, row.status!.connectionId!)
const disconnect = (row: SourceRow) => disconnectConnection(row.info.provider, row.status!.connectionId!, loc(row.info.name, locale.value))
const revokeClient = (c: ConnectedClient) =>
  act(c.id, async () => {
    if (!window.confirm(t('chatbot.confirmRevoke', { name: c.name }))) return
    await mcpApi.revokeClient(c.id)
    clients.value = await mcpApi.clients()
  })

// ---- Org connections (admin) ----
const orgConnections = computed(() => connections.value?.org ?? [])
const sharedInboxes = computed(() => orgConnections.value.filter((c) => c.provider === 'gmail-shared'))
const twentyConnection = computed(() => orgConnections.value.find((c) => c.provider === 'twenty') ?? null)
const twenty = ref<TwentyInput>({ baseUrl: 'https://api.twenty.com', apiKey: '', tierField: 'tier' })
const twentyOpen = ref(false)
const twentyErrors = ref<Record<string, string[]>>({})
function editTwenty() {
  const s = twentyConnection.value?.twenty
  twenty.value = { baseUrl: s?.baseUrl ?? 'https://api.twenty.com', apiKey: '', tierField: s?.tierField ?? 'tier', tierMap: s?.tierMap ?? null }
  twentyErrors.value = {}
  twentyOpen.value = true
}
const saveTwenty = () =>
  act('twenty', async () => {
    try {
      await sourcesApi.twenty({ ...twenty.value, apiKey: twenty.value.apiKey || undefined })
      twentyOpen.value = false
      await load()
      message.value = { text: t('connections.twentySaved'), bad: false }
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) twentyErrors.value = e.fieldErrors
      else throw e
    }
  })
const orgRow = (provider: string) => company.value.find((r) => r.info.provider === provider) ?? null
const twentyRow = computed(() => orgRow('twenty'))
const sharedRow = computed(() => orgRow('gmail-shared'))
const genericOrg = computed(() => company.value.filter((r) => !['twenty', 'webhook', 'gmail-shared'].includes(r.info.provider)))
const errorOf = (id: string) => orgConnections.value.find((c) => c.id === id)?.lastError ?? null

// ---- Connector apps (admin): the OAuth apps people connect through, set up here instead of env vars ----
const appErrors = ref<Record<string, Record<string, string[]>>>({})
// Plain object, not a ref: function refs run on every render, and writing reactive state there re-renders forever.
const appCards: Record<string, InstanceType<typeof ConnectorAppCard> | null> = {}
const usedBy = (app: ConnectorAppView) => app.providers.map((p) => catalog.name(p)).join(', ')
// While an app is missing, the admin's next step is to set it up, so that section comes first.
const appsFirst = computed(() => apps.value.some((a) => !a.configured))
function showApp(key: string | null) {
  if (key) document.getElementById(`connector-app-${key}`)?.scrollIntoView({ behavior: 'smooth', block: 'start' })
}
async function refreshApps() {
  const [a] = await Promise.all([connectorAppsApi.list(), catalog.reload()])
  apps.value = a
}
const saveApp = (app: ConnectorAppView, input: ConnectorAppInput) =>
  act(`app:${app.key}`, async () => {
    appErrors.value = { ...appErrors.value, [app.key]: {} }
    try {
      await connectorAppsApi.save(app.key, input)
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) {
        appErrors.value = { ...appErrors.value, [app.key]: e.fieldErrors }
        return
      }
      message.value = { text: e instanceof ApiError && e.status === 409 ? t('connectorApps.locked') : t('connectorApps.failed'), bad: true }
      return
    }
    appCards[app.key]?.close()
    await refreshApps()
    message.value = { text: t('connectorApps.saved', { name: loc(app.name, locale.value) }), bad: false }
  })
const removeApp = (app: ConnectorAppView) =>
  act(`app:${app.key}`, async () => {
    const name = loc(app.name, locale.value)
    if (!window.confirm(t('connectorApps.confirmRemove', { name }))) return
    await connectorAppsApi.remove(app.key)
    await refreshApps()
    message.value = { text: t('connectorApps.removed', { name }), bad: false }
  })

async function copy(text: string) {
  await navigator.clipboard?.writeText(text).catch(() => undefined)
  message.value = { text: t('connections.copied'), bad: false }
}
</script>

<template>
  <div class="conn">
    <p v-if="message" class="banner" :class="{ bad: message.bad }" role="status">{{ message.text }}</p>

    <p class="sec">{{ t('connections.chatbots') }}</p>
    <div class="cards">
      <div v-for="c in clients" :key="c.id" class="cn">
        <div class="hd">
          <ProviderIcon icon="bot" />
          <div class="hd-text">
            <div class="t">{{ c.name }}</div>
            <div class="s">{{ c.lastUsedAt ? t('chatbot.lastUsed', { when: ago(c.lastUsedAt, now, locale) }) : t('chatbot.neverUsed') }} · {{ c.scopes.map((s) => t(`chatbot.scopes.${s.replace(':', '_')}`)).join(', ') }}</div>
          </div>
          <span class="chip ok">{{ t('connections.state.connected') }}</span>
        </div>
        <div class="acts"><button class="btn" type="button" :disabled="busy === c.id" @click="revokeClient(c)">{{ t('chatbot.revoke') }}</button></div>
      </div>
      <div class="cn">
        <div class="hd">
          <ProviderIcon icon="plus" />
          <div class="hd-text"><div class="t">{{ t('connections.connectChatbot') }}</div><div class="s">{{ t('connections.anyMcp') }}</div></div>
        </div>
        <div v-if="mcp" class="code">{{ mcp.mcpUrl }}</div>
        <div class="acts"><RouterLink class="btn" :to="{ name: 'settings-chatbot' }">{{ t('connections.howToConnect') }}</RouterLink></div>
      </div>
    </div>

    <p class="sec">{{ t('connections.yours') }}</p>
    <div class="cards">
      <ConnectionCard v-for="row in mine" :key="row.info.provider" :row="row" :now="now" :busy="busy === row.info.provider" :note="note(row)"
        :app-name="appName(row.info)" :can-set-up="admin && !!row.info.app" @connect="connect(row)" @sync="sync(row)" @disconnect="disconnect(row)"
        @setup="showApp(row.info.app)" />
    </div>
    <p v-if="!loaded" class="s">{{ t('common.loading') }}</p>

    <template v-if="manager && status?.team.length">
      <p class="sec">{{ t('connections.team') }}</p>
      <div class="card">
        <p class="s team-note">{{ t('connections.teamNote') }}</p>
        <div class="team-scroll">
          <table>
            <thead>
              <tr><th scope="col">{{ t('connections.person') }}</th><th v-for="p in personal" :key="p.provider" scope="col">{{ loc(p.name, locale) }}</th></tr>
            </thead>
            <tbody>
              <tr v-for="person in status.team" :key="person.userId">
                <th scope="row">{{ person.name }}</th>
                <td v-for="p in personal" :key="p.provider">
                  <span v-if="person.connected[p.provider]" class="yes">{{ t('connections.yes') }}</span><span v-else class="no">{{ t('connections.no') }}</span>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </template>

    <section v-if="admin && apps.length" class="apps-sec" :class="{ first: appsFirst }">
      <p class="sec">{{ t('connectorApps.title') }}</p>
      <p class="s intro">{{ t('connectorApps.intro') }}</p>
      <div class="cards">
        <ConnectorAppCard v-for="app in apps" :key="app.key" :ref="(el) => (appCards[app.key] = el as InstanceType<typeof ConnectorAppCard> | null)"
          :app="app" :used-by="usedBy(app)" :busy="busy === `app:${app.key}`" :errors="appErrors[app.key]"
          @save="(input) => saveApp(app, input)" @remove="removeApp(app)" @copy="copy" />
      </div>
    </section>

    <template v-if="admin">
      <p class="sec">{{ t('connections.company') }}</p>
      <div class="cards">
        <div v-if="twentyRow" class="cn">
          <div class="hd">
            <ProviderIcon icon="crm" />
            <div class="hd-text"><div class="t">{{ catalog.name('twenty') }}</div><div class="s">{{ loc(twentyRow.info.summary, locale) }}</div></div>
            <span class="chip" :class="twentyConnection ? (twentyConnection.lastError ? 'warn' : 'ok') : ''">
              {{ twentyConnection ? (twentyConnection.lastError ? t('connections.state.error') : t('connections.state.connected')) : t('connections.state.notConnected') }}
            </span>
          </div>
          <div v-if="twentyConnection" class="s">
            {{ twentyConnection.twenty?.baseUrl }} · {{ t('connections.tierField', { field: twentyConnection.twenty?.tierField ?? '' }) }}
            <template v-if="twentyConnection.lastSyncedAt"> · {{ t('connections.lastSync', { when: ago(twentyConnection.lastSyncedAt, now, locale) }) }}</template>
          </div>
          <p v-if="twentyConnection?.lastError" class="s err">{{ t('connections.error', { error: twentyConnection.lastError }) }}</p>
          <form v-if="twentyOpen" class="mini" @submit.prevent="saveTwenty">
            <label class="field">{{ t('connections.twentyUrl') }}<input v-model="twenty.baseUrl" type="url" required dir="ltr" /><small v-if="twentyErrors.baseUrl" class="error">{{ twentyErrors.baseUrl[0] }}</small></label>
            <label class="field">{{ t('connections.twentyKey') }}<input v-model="twenty.apiKey" type="password" autocomplete="off" dir="ltr" :placeholder="twentyConnection ? t('connections.keepKey') : ''" /><small v-if="twentyErrors.apiKey" class="error">{{ twentyErrors.apiKey[0] }}</small></label>
            <label class="field">{{ t('connections.twentyTierField') }}<input v-model="twenty.tierField" required dir="ltr" /><small v-if="twentyErrors.tierField" class="error">{{ twentyErrors.tierField[0] }}</small></label>
            <div class="acts"><button class="btn" type="button" @click="twentyOpen = false">{{ t('connections.cancel') }}</button><button class="btn pri" type="submit" :disabled="busy === 'twenty'">{{ t('connections.save') }}</button></div>
          </form>
          <div v-else class="acts">
            <button class="btn" :class="{ pri: !twentyConnection }" type="button" @click="editTwenty">{{ twentyConnection ? t('connections.edit') : t('connections.connect') }}</button>
            <template v-if="twentyConnection">
              <button class="btn" type="button" :disabled="busy === 'twenty'" @click="syncConnection('twenty', twentyConnection.id)">{{ t('connections.syncNow') }}</button>
              <button class="btn" type="button" :disabled="busy === 'twenty'" @click="disconnectConnection('twenty', twentyConnection.id, catalog.name('twenty'))">{{ t('connections.disconnect') }}</button>
            </template>
          </div>
        </div>

        <div v-for="inbox in sharedInboxes" :key="inbox.id" class="cn">
          <div class="hd">
            <ProviderIcon icon="inbox" />
            <div class="hd-text"><div class="t">{{ t('connections.sharedInbox', { name: inbox.displayName }) }}</div><div class="s">{{ sharedRow ? loc(sharedRow.info.summary, locale) : '' }}</div></div>
            <span class="chip" :class="inbox.status === 'needsAttention' || errorOf(inbox.id) ? 'warn' : 'ok'">
              {{ inbox.status === 'needsAttention' ? t('connections.state.needsAttention') : errorOf(inbox.id) ? t('connections.state.error') : t('connections.state.connected') }}
            </span>
          </div>
          <div v-if="inbox.lastSyncedAt" class="s">{{ t('connections.lastSync', { when: ago(inbox.lastSyncedAt, now, locale) }) }}</div>
          <p v-if="errorOf(inbox.id)" class="s err">{{ t('connections.error', { error: errorOf(inbox.id) ?? '' }) }}</p>
          <div class="acts">
            <button class="btn" type="button" :disabled="busy === inbox.id" @click="syncConnection(inbox.id, inbox.id)">{{ t('connections.syncNow') }}</button>
            <button class="btn" type="button" :disabled="busy === inbox.id" @click="disconnectConnection(inbox.id, inbox.id, inbox.displayName)">{{ t('connections.disconnect') }}</button>
          </div>
        </div>
        <div v-if="sharedRow?.info.connect" class="cn">
          <div class="hd">
            <ProviderIcon icon="inbox" />
            <div class="hd-text"><div class="t">{{ t('connections.addSharedInbox') }}</div><div class="s">{{ loc(sharedRow.info.summary, locale) }}</div></div>
          </div>
          <div class="acts">
            <button v-if="sharedRow.info.appConfigured !== false" class="btn" type="button" :disabled="busy === 'gmail-shared'" @click="connect(sharedRow)">{{ t('connections.connect') }}</button>
            <button v-else class="btn pri" type="button" @click="showApp(sharedRow.info.app)">{{ t('connections.setUpApp', { app: appName(sharedRow.info) ?? '' }) }}</button>
          </div>
        </div>

        <div v-for="hook in connections?.webhooks ?? []" :key="hook.policyId" class="cn">
          <div class="hd">
            <ProviderIcon icon="webhook" />
            <div class="hd-text"><div class="t">{{ t('connections.webhook', { name: hook.name }) }}</div><div class="s">{{ t('connections.webhookSigned') }}</div></div>
            <span class="chip" :class="{ ok: hook.status === 'on' }">{{ t(`policies.status.${hook.status}`) }}</span>
          </div>
          <div class="code-row">
            <div class="code">POST {{ hook.path }}</div>
            <button class="btn sm" type="button" :aria-label="t('connections.copy')" :title="t('connections.copy')" @click="copy(hook.path)"><Icon name="copy" /></button>
          </div>
          <div class="acts"><RouterLink :to="{ name: 'settings-policies', query: { id: hook.policyId } }">{{ t('connections.webhookSecret') }}</RouterLink></div>
        </div>

        <ConnectionCard v-for="row in genericOrg" :key="row.info.provider" :row="row" :now="now" :busy="busy === row.info.provider" :app-name="appName(row.info)"
          @connect="connect(row)" @sync="sync(row)" @disconnect="disconnect(row)" />
      </div>
    </template>
  </div>
</template>

<style scoped>
.cn { background: var(--surface); border: 1px solid var(--line); border-radius: var(--radius); padding: 16px; display: flex; flex-direction: column; gap: 10px; min-inline-size: 0; }
.hd { display: flex; align-items: center; gap: 12px; }
.hd-text { min-inline-size: 0; flex: 1 1 auto; }
.hd .chip { margin-inline-start: auto; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.err { color: var(--error); margin: 0; overflow-wrap: anywhere; }
.mini { display: flex; flex-direction: column; gap: 10px; }
.code-row { display: flex; gap: 6px; align-items: center; }
.code-row .code { flex: 1 1 auto; min-inline-size: 0; }
.team-note { margin: 0 0 8px; }
.intro { margin-block: -4px 10px; }
/* The page is a column so the connector apps can move to the top (order) without repeating their markup. */
.conn { display: flex; flex-direction: column; }
.apps-sec.first { order: -1; }
.apps-sec.first .sec { margin-block-start: 0; }
.conn:has(.apps-sec.first) > .sec:first-child { margin-block-start: 24px; }
.team-scroll { overflow-x: auto; }
table { border-collapse: collapse; inline-size: 100%; font-size: 13px; }
th, td { text-align: start; padding: 8px 10px; border-block-start: 1px solid var(--grid); white-space: nowrap; }
thead th { border-block-start: 0; color: var(--muted); font-weight: 600; }
tbody th { font-weight: 500; }
.yes { color: var(--ok-ink); font-weight: 600; }
.no { color: var(--faint); }
</style>
