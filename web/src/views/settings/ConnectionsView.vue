<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { isAdmin, isManager } from '../../api/auth'
import { ApiError } from '../../api/http'
import { incomingApi, type SourcesStatus } from '../../api/incoming'
import { mcpApi, type ConnectedClient, type McpInfo } from '../../api/mcp'
import { appState, connectorAppsApi, type ConnectorAppInput, type ConnectorAppView } from '../../api/connectorApps'
import { loc, slackApi, sourcesApi, type SlackSettings, type ConnectionsResponse, type ConnectionUpdate, type ConnectOptions, type ProviderInfo, type TwentyInput } from '../../api/sources'
import { sampleApi } from '../../api/sample'
import type { Provider } from '../../api/incoming'
import SampleBadge from '../../components/sample/SampleBadge.vue'
import SampleDataCard from '../../components/sample/SampleDataCard.vue'
import { removalLines } from '../../lib/sample'
import Icon, { type IconName } from '../../components/Icon.vue'
import AppTile from '../../components/sources/AppTile.vue'
import ConnectorAppCard from '../../components/sources/ConnectorAppCard.vue'
import IntakeRulesCard from '../../components/sources/IntakeRulesCard.vue'
import SideDrawer from '../../components/sources/SideDrawer.vue'
import SlackSettingsForm from '../../components/sources/SlackSettingsForm.vue'
import SourcePanel from '../../components/sources/SourcePanel.vue'
import TwentyForm from '../../components/sources/TwentyForm.vue'
import { providerIcon, useProviders } from '../../composables/useProviders'
import { actionFailure, twentyTasksLine, twentyWebhookLine, ago, sourceRows, stateChip, type SourceRow } from '../../lib/connections'
import { accountName, countKey, groupOrder, orgInstances, sourceTile, tileChip, tileState, twentyKeysUrl, userInstances, type Instance, type Tile, callbackOutcome, scopeGroups } from '../../lib/gallery'
import { currentUser } from '../../session'
import { useLive } from '../../lib/live'

/**
 * Connections (design: Connections) as an app gallery: one brand-coloured tile per app or source, with its state and
 * how many instances it has, grouped as Chatbots, Yours, Company (admin) and Apps to set up (admin, first while one is
 * missing). A tile opens its drawer: every instance with sync and disconnect, Add another where several are allowed,
 * what it reads and never does, and for admins the app's guided setup. Managers see who on their team connected each
 * source, yes or no only. Sources come from the provider catalog, so a new connector shows up without UI changes.
 * Two scopes: My connections (Chatbots and Yours, at /settings/connections, where OAuth callbacks land) and, under
 * Admin, Connector apps (Company and Apps to set up). My connections ends with the person's Ignored and later rules. A callback for a company source is passed on to Connector apps.
 */
const props = withDefaults(defineProps<{ scope?: 'mine' | 'org' }>(), { scope: 'mine' })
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
const selected = ref<string | null>(null)

const admin = computed(() => isAdmin(currentUser.value))
const manager = computed(() => isManager(currentUser.value))

useLive(['sources', 'incoming'], () => loaded.value && load())
async function load() {
  now.value = new Date()
  const [s, c, cl, info, a, slack] = await Promise.all([
    incomingApi.sourcesStatus().catch(() => null),
    sourcesApi.connections().catch(() => null),
    mcpApi.clients().catch(() => []),
    mcpApi.info().catch(() => null),
    admin.value ? connectorAppsApi.list().catch(() => []) : Promise.resolve([]),
    admin.value ? slackApi.info().catch(() => null) : Promise.resolve(null),
    catalog.reload(),
  ])
  slackSettings.value = slack?.settings ?? null
  status.value = s
  connections.value = c
  clients.value = cl
  mcp.value = info
  apps.value = a
  loaded.value = true
}

// What the provider's callback said: ?connected=gmail, or a failure under the provider's key (?google=denied).
// A success also opens that source's drawer, so the new instance is in view.
onMounted(async () => {
  const q = route.query
  const outcome = callbackOutcome(q)
  // The GitHub App's install lands as github-app: it shows as GitHub, and that drawer opens.
  const justConnected = outcome?.connected ? outcome.about : null
  const next = !outcome ? null
    : outcome.connected ? { text: t('connections.connected', { name: catalog.name(outcome.about) }), bad: false }
    : { text: t(`connections.callback.${outcome.failure}`), bad: true }
  await load()
  // A company source's callback came back to My connections: its tile lives under Admin → Connector apps. (Only
  // source tiles: ?google=denied is about someone's own Gmail or Calendar, not the Google app.)
  const tile = outcome ? tiles.value.find((x) => x.kind !== 'app' && x.key === outcome.about) : null
  if (tile && !scopeGroups[props.scope].includes(tile.group)) {
    await router.replace({ name: props.scope === 'mine' ? 'settings-connector-apps' : 'settings-connections', query: q })
    return
  }
  message.value = next
  if (next) void router.replace({ query: {} })
  if (justConnected && shown.value.some((x) => x.key === justConnected)) selected.value = justConnected
})

const statuses = computed(() => status.value?.sources ?? [])
const mine = computed(() => sourceRows(catalog.providers.value, statuses.value, 'user'))
const company = computed(() => sourceRows(catalog.providers.value, statuses.value, 'org'))
const personal = computed(() => catalog.providers.value.filter((p) => p.scope === 'user'))
const orgConnections = computed(() => connections.value?.org ?? [])
const webhooks = computed(() => connections.value?.webhooks ?? [])
const appName = (info: ProviderInfo) => {
  const app = catalog.apps.value.find((a) => a.key === info.app)
  return app ? loc(app.name, locale.value) : null
}
const note = (row: SourceRow) =>
  row.info.provider === 'gmail' && connections.value?.mailboxPoliciesOn ? t('connections.mailboxPolicies') : row.info.needsConsent ? t('connections.yourChoice') : null

// ---- The gallery ----
const rowOf = (provider: string) => [...mine.value, ...company.value].find((r) => r.info.provider === provider) ?? null
const instancesOf = (row: SourceRow): Instance[] => (row.info.scope === 'user' ? userInstances(row) : orgInstances(orgConnections.value, row.info.provider))

const tiles = computed<Tile[]>(() => {
  const list: Tile[] = [
    { key: 'chatbots', kind: 'chatbots', group: 'chatbots', provider: 'chatbots', state: clients.value.length ? 'connected' : 'notConnected', count: clients.value.length, countKey: 'chatbots' },
    ...mine.value.map((row) => sourceTile(row, instancesOf(row), 'yours')),
  ]
  if (!admin.value) return list
  for (const row of company.value) {
    const p = row.info.provider
    if (p === 'webhook') {
      const on = webhooks.value.some((h) => h.status === 'on')
      list.push({ key: p, kind: 'webhooks', group: 'company', provider: p, state: on ? 'connected' : 'notConnected', count: webhooks.value.length, countKey: countKey(p) })
    } else if (p === 'fireflies') {
      const instances = instancesOf(row)
      list.push({ key: p, kind: 'fireflies', group: 'company', provider: p, state: tileState(instances), count: instances.length, countKey: countKey(p) })
    } else if (p === 'twenty') {
      const instances = instancesOf(row)
      list.push({ key: p, kind: 'twenty', group: 'company', provider: p, state: tileState(instances), count: instances.length, countKey: countKey(p) })
    } else {
      list.push(sourceTile(row, instancesOf(row), 'company'))
    }
  }
  for (const app of apps.value) {
    list.push({ key: `app:${app.key}`, kind: 'app', group: 'apps', provider: app.key, state: app.configured ? 'connected' : 'needsSetup', count: 0, countKey: 'connections' })
  }
  return list
})

// While an app is missing, the admin's next step is to set it up, so that group comes first.
const appsFirst = computed(() => apps.value.some((a) => !a.configured))
const shown = computed(() => tiles.value.filter((x) => scopeGroups[props.scope].includes(x.group)))
const groups = computed(() =>
  groupOrder(appsFirst.value)
    .map((group) => ({ group, tiles: shown.value.filter((x) => x.group === group) }))
    .filter((g) => g.tiles.length > 0),
)

const appOf = (key: string) => apps.value.find((a) => a.key === key) ?? null
const usedBy = (app: ConnectorAppView) => app.providers.map((p) => catalog.name(p)).join(', ')

interface Face { name: string; icon: IconName; summary: string | null; stateLabel: string | null }
function face(tile: Tile): Face {
  if (tile.kind === 'chatbots') return { name: t('gallery.chatbotsTile'), icon: 'bot', summary: t('gallery.chatbotsSummary'), stateLabel: null }
  if (tile.kind === 'app') {
    const app = appOf(tile.provider)
    const state = app ? appState(app) : 'missing'
    return { name: app ? loc(app.name, locale.value) : tile.provider, icon: 'key', summary: app ? t('connectorApps.for', { names: usedBy(app) }) : null,
      stateLabel: state === 'missing' ? null : t(`connectorApps.state.${state}`) }
  }
  const info = catalog.info(tile.provider)
  return { name: catalog.name(tile.provider), icon: providerIcon(info?.icon), summary: info ? loc(info.summary, locale.value) || null : null, stateLabel: null }
}

const current = computed(() => tiles.value.find((x) => x.key === selected.value) ?? null)
const currentFace = computed(() => (current.value ? face(current.value) : null))
const currentRow = computed(() => (current.value?.kind === 'source' || current.value?.kind === 'twenty' || current.value?.kind === 'fireflies' ? rowOf(current.value.provider) : null))
const currentChip = computed(() => {
  if (!current.value || !currentFace.value) return null
  const chip = tileChip(current.value.state)
  return { cls: chip.cls, label: currentFace.value.stateLabel ?? t(chip.key) }
})
const open = (key: string) => (selected.value = key)
const close = () => (selected.value = null)

// ---- Actions ----
async function act(key: string, work: () => Promise<void>) {
  busy.value = key
  message.value = null
  try {
    await work()
  } catch (e) {
    const failed = actionFailure(e)
    message.value = { text: t(failed.key), bad: failed.bad }
  } finally {
    busy.value = null
  }
}

const connect = (row: SourceRow, options: ConnectOptions = {}) =>
  act(row.info.provider, async () => {
    const { url } = await sourcesApi.connect(row.info, false, undefined, options)
    window.location.assign(url)
  })
// A Google account's label or Private switch; its Gmail and Calendar change together.
const updateInstance = (i: Instance, update: ConnectionUpdate) =>
  act(i.id, async () => {
    await sourcesApi.update(i.id, update)
    await load()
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
// A real source connected beside a sample one: remove the sample one (and what it brought), after saying what goes.
const removeSample = (provider: Provider) =>
  act(`sample:${provider}`, async () => {
    const name = catalog.name(provider)
    const lines = removalLines(await sampleApi.preview(provider)).map(([key, n]) => `• ${t(key, n)}`).join('\n')
    if (!window.confirm(t('sample.confirmRemoveOne', { name, lines }))) return
    await sampleApi.remove(provider)
    await load()
    message.value = { text: t('sample.removedOne', { name }), bad: false }
  })
const syncInstance = (i: Instance) => syncConnection(i.id, i.id)
const disconnectInstance = (row: SourceRow, i: Instance) =>
  disconnectConnection(i.id, i.id, row.info.scope === 'user' ? (i.account ? `${loc(row.info.name, locale.value)} · ${accountName(i)}` : loc(row.info.name, locale.value)) : i.name)
const revokeClient = (c: ConnectedClient) =>
  act(c.id, async () => {
    if (!window.confirm(t('chatbot.confirmRevoke', { name: c.name }))) return
    await mcpApi.revokeClient(c.id)
    clients.value = await mcpApi.clients()
  })

// ---- Twenty (admin): an API key, not OAuth; fine for an org-level read-only CRM ----
// The real CRM first; a sample one beside it is offered for removal.
const twentyConnection = computed(() => orgConnections.value.find((c) => c.provider === 'twenty' && !c.sample) ?? orgConnections.value.find((c) => c.provider === 'twenty') ?? null)
const twentySampleBeside = computed(() => !twentyConnection.value?.sample && orgConnections.value.some((c) => c.provider === 'twenty' && c.sample))
const twenty = ref<TwentyInput>({ baseUrl: 'https://api.twenty.com', linkUrl: '', apiKey: '', tierField: '', includeAutoCreated: false })
const twentyOpen = ref(false)
const twentyErrors = ref<Record<string, string[]>>({})
const twentyKeys = computed(() => twentyKeysUrl(twentyOpen.value ? twenty.value.baseUrl : twentyConnection.value?.twenty?.baseUrl))
/** The tier field as the admin named it, as Kept found it, or none: tiers are optional. */
const twentyTierLine = computed(() => {
  const s = twentyConnection.value?.twenty
  if (s?.tierField) return t('connections.tierField', { field: s.tierField })
  if (s?.detectedTierField) return t('connections.tierFieldDetected', { field: s.detectedTierField })
  // Before the first sync nothing has been looked for yet.
  return twentyConnection.value?.lastSyncedAt ? t('connections.noTierField') : ''
})
const twentyTasks = computed(() => twentyConnection.value?.twenty?.tasks ?? null)
const twentyTasksText = computed(() => twentyTasksLine(twentyTasks.value))
const twentyHook = computed(() => twentyWebhookLine(twentyConnection.value?.twenty?.webhook))
const toggleTwentyTasks = () =>
  act('twenty', async () => {
    const enabled = !twentyTasks.value?.enabled
    await sourcesApi.twentyTasks(enabled)
    await load()
    message.value = { text: t(enabled ? 'connections.tasksOnSaved' : 'connections.tasksOffSaved'), bad: false }
  })
function editTwenty() {
  // Connecting the real CRM beside the sample one starts from a blank form.
  const s = twentyConnection.value?.sample ? null : twentyConnection.value?.twenty
  twenty.value = { baseUrl: s?.baseUrl ?? 'https://api.twenty.com', linkUrl: s?.linkUrl ?? '', apiKey: '', tierField: s?.tierField ?? '', tierMap: s?.tierMap ?? null, includeAutoCreated: s?.includeAutoCreated ?? false }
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

// ---- Fireflies (admin): one team key reads every meeting; action items wait for each person's Accept ----
const firefliesConnection = computed(() => orgConnections.value.find((c) => c.provider === 'fireflies') ?? null)
const firefliesKey = ref('')
const firefliesOpen = ref(false)
const firefliesErrors = ref<Record<string, string[]>>({})
/** "12 meetings read, 30 action items, 9 for people in Kept", once there was a read. */
const firefliesLine = computed(() => {
  const s = firefliesConnection.value?.fireflies
  return s?.meetings == null ? '' : t('connections.firefliesRead', { meetings: s.meetings, items: s.items ?? 0, assigned: s.assigned ?? 0 })
})
function editFireflies() {
  firefliesKey.value = ''
  firefliesErrors.value = {}
  firefliesOpen.value = true
}
const saveFireflies = () =>
  act('fireflies', async () => {
    try {
      await sourcesApi.fireflies(firefliesKey.value.trim() || undefined)
      firefliesOpen.value = false
      firefliesKey.value = ''
      await load()
      message.value = { text: t('connections.firefliesSaved'), bad: false }
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) firefliesErrors.value = e.fieldErrors
      else throw e
    }
  })

// ---- Slack settings (admin): how long DMs and mentions wait, ignored channels, bots, reminders ----
const slackSettings = ref<SlackSettings | null>(null)
const slackErrors = ref<Record<string, string[]>>({})
const saveSlack = (settings: SlackSettings) =>
  act('slack-settings', async () => {
    slackErrors.value = {}
    try {
      slackSettings.value = await slackApi.save(settings)
      message.value = { text: t('slack.settings.saved'), bad: false }
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) slackErrors.value = e.fieldErrors
      else message.value = { text: t('slack.settings.failed'), bad: true }
    }
  })

// ---- Connector apps (admin): the OAuth apps people connect through, set up here instead of env vars ----
const appErrors = ref<Record<string, Record<string, string[]>>>({})
// Plain object, not a ref: function refs run on every render, and writing reactive state there re-renders forever.
const appCards: Record<string, InstanceType<typeof ConnectorAppCard> | null> = {}
const showApp = (key: string | null) => {
  if (key) selected.value = `app:${key}`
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
// Whether the app is ready: what the server resolves now (saved or environment), so people can connect.
const checkApp = (app: ConnectorAppView) =>
  act(`app:${app.key}`, async () => {
    await refreshApps()
    const fresh = appOf(app.key) ?? app
    const name = loc(fresh.name, locale.value)
    message.value = fresh.configured ? { text: t('connectorApps.checkReady', { name }), bad: false } : { text: t('connectorApps.checkMissing', { name }), bad: true }
  })

async function copy(text: string) {
  await navigator.clipboard?.writeText(text).catch(() => undefined)
  message.value = { text: t('connections.copied'), bad: false }
}
</script>

<template>
  <div class="conn">
    <p v-if="message && !current" class="banner" :class="{ bad: message.bad }" role="status">{{ message.text }}</p>
    <SampleDataCard v-if="scope === 'mine' && loaded" @changed="load" />

    <template v-for="g in groups" :key="g.group">
      <section class="group" :data-group="g.group">
        <h2 class="sec">{{ t(`gallery.groups.${g.group}`) }}</h2>
        <p v-if="g.group === 'apps'" class="s intro">{{ t('gallery.appsIntro') }}</p>
        <div class="gallery">
          <AppTile v-for="tile in g.tiles" :key="tile.key" :tile="tile" :name="face(tile).name" :icon="face(tile).icon" :summary="face(tile).summary"
            :state-label="face(tile).stateLabel" :selected="selected === tile.key" @open="open(tile.key)" />
        </div>
      </section>

      <section v-if="g.group === 'yours' && manager && status?.team.length" class="group">
        <h2 class="sec">{{ t('connections.team') }}</h2>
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
      </section>
    </template>
    <IntakeRulesCard v-if="scope === 'mine' && loaded" />
    <p v-if="!loaded" class="s">{{ t('common.loading') }}</p>

    <SideDrawer :open="!!current" :title="currentFace?.name ?? ''" :subtitle="current?.kind === 'app' ? currentFace?.summary : null" :icon="currentFace?.icon ?? 'link'"
      :provider="current?.provider ?? ''" :chip="currentChip" @close="close">
      <p v-if="message" class="banner drawer-banner" :class="{ bad: message.bad }" role="status">{{ message.text }}</p>

      <!-- Chatbots: each signed-in client, and how to connect another -->
      <template v-if="current?.kind === 'chatbots'">
        <ul v-if="clients.length" class="instances">
          <li v-for="c in clients" :key="c.id" class="inst">
            <div class="row"><span class="t name">{{ c.name }}</span><span class="chip ok">{{ t('connections.state.connected') }}</span></div>
            <div class="s">{{ c.lastUsedAt ? t('chatbot.lastUsed', { when: ago(c.lastUsedAt, now, locale) }) : t('chatbot.neverUsed') }} · {{ c.scopes.map((s) => t(`chatbot.scopes.${s.replace(':', '_')}`)).join(', ') }}</div>
            <div class="acts"><button class="btn sm" type="button" :disabled="busy === c.id" @click="revokeClient(c)">{{ t('chatbot.revoke') }}</button></div>
          </li>
        </ul>
        <section class="block">
          <h3 class="ch">{{ t('connections.connectChatbot') }}</h3>
          <p class="s">{{ t('connections.anyMcp') }}</p>
          <div v-if="mcp" class="code-row">
            <div class="code">{{ mcp.mcpUrl }}</div>
            <button class="btn sm" type="button" :aria-label="t('connections.copy')" :title="t('connections.copy')" @click="copy(mcp.mcpUrl)"><Icon name="copy" /></button>
          </div>
          <div class="acts"><RouterLink class="btn pri" :to="{ name: 'settings-chatbot' }">{{ t('connections.howToConnect') }}</RouterLink></div>
        </section>
      </template>

      <!-- A source: its instances, the next step, what it reads; admins also get its app -->
      <SourcePanel v-else-if="current?.kind === 'source' && currentRow" :info="currentRow.info" :instances="instancesOf(currentRow)" :now="now" :busy="busy"
        :note="note(currentRow)" :app-name="appName(currentRow.info)" :can-set-up="admin && !!currentRow.info.app" :sample-beside="!!currentRow.status?.sampleConnectionId" :feed="admin && currentRow.info.scope === 'org'"
        @remove-sample="removeSample(currentRow.info.provider)" @connect="(options) => connect(currentRow!, options)" @update="updateInstance" @sync="syncInstance"
        @disconnect="(i) => disconnectInstance(currentRow!, i)" @setup="showApp(currentRow.info.app)">
        <template v-if="admin && currentRow.info.app && appOf(currentRow.info.app)" #app>
          <section class="block">
            <h3 class="ch">{{ t('gallery.appSetup') }}</h3>
            <ConnectorAppCard :ref="(el) => (appCards[currentRow!.info.app!] = el as InstanceType<typeof ConnectorAppCard> | null)" :app="appOf(currentRow.info.app)!"
              :used-by="usedBy(appOf(currentRow.info.app)!)" :busy="busy === `app:${currentRow.info.app}`" :errors="appErrors[currentRow.info.app]"
              @save="(input) => saveApp(appOf(currentRow!.info.app!)!, input)" @remove="removeApp(appOf(currentRow!.info.app!)!)" @check="checkApp(appOf(currentRow!.info.app!)!)" @copy="copy" />
          </section>
          <section v-if="currentRow.info.provider === 'slack' && slackSettings" class="block" data-testid="slack-settings">
            <h3 class="ch">{{ t('slack.settings.title') }}</h3>
            <SlackSettingsForm :settings="slackSettings" :busy="busy === 'slack-settings'" :errors="slackErrors" @save="saveSlack" />
          </section>
        </template>
      </SourcePanel>

      <!-- Twenty CRM: one workspace, by API key -->
      <template v-else-if="current?.kind === 'twenty'">
        <p v-if="currentRow" class="s">{{ loc(currentRow.info.summary, locale) }}</p>
        <div v-if="twentyConnection" class="inst" :data-state="twentyConnection.lastError ? 'error' : 'connected'">
          <div class="row">
            <span class="t name" dir="ltr">{{ twentyConnection.sample ? twentyConnection.displayName : twentyConnection.twenty?.baseUrl }}</span>
            <SampleBadge v-if="twentyConnection.sample" />
            <span class="chip" :class="stateChip(twentyConnection.lastError ? 'error' : 'connected').cls">{{ t(stateChip(twentyConnection.lastError ? 'error' : 'connected').key) }}</span>
          </div>
          <div class="s">
            {{ twentyTierLine }}
            <template v-if="twentyConnection.lastSyncedAt"> · {{ t('connections.lastSync', { when: ago(twentyConnection.lastSyncedAt, now, locale) }) }}</template>
          </div>
          <p v-if="twentyConnection.lastError" class="s err">{{ t('connections.error', { error: twentyConnection.lastError }) }}</p>
          <template v-if="!twentyConnection.sample">
            <div class="s tasks" :class="{ err: twentyTasks?.error }" data-testid="twenty-tasks">{{ t(twentyTasksText.key, twentyTasksText.values) }}</div>
            <p v-if="twentyTasks?.enabled" class="s">{{ t('connections.tasksHint') }}</p>
            <div class="s hook" :class="{ live: twentyHook.live }" data-testid="twenty-webhook">
              <span class="dot" aria-hidden="true"></span>{{ t(twentyHook.key, { when: twentyConnection.twenty?.webhook?.lastEventAt ? ago(twentyConnection.twenty.webhook.lastEventAt, now, locale) : '' }) }}
            </div>
            <template v-if="twentyConnection.twenty?.webhook?.url && twentyConnection.twenty.webhook.secret">
              <p class="s">{{ t('connections.twentyHook.howTo') }}</p>
              <p v-if="twentyConnection.twenty.webhook.error" class="s err">{{ t('connections.twentyHook.why', { error: twentyConnection.twenty.webhook.error }) }}</p>
              <div class="code-row">
                <div class="code" dir="ltr">{{ twentyConnection.twenty.webhook.url }}</div>
                <button class="btn sm" type="button" :aria-label="t('connections.copy')" :title="t('connections.copy')" @click="copy(twentyConnection.twenty.webhook.url)"><Icon name="copy" /></button>
              </div>
              <div class="code-row">
                <div class="code" dir="ltr">{{ t('connections.twentyHook.secret') }} {{ twentyConnection.twenty.webhook.secret }}</div>
                <button class="btn sm" type="button" :aria-label="t('connections.copy')" :title="t('connections.copy')" @click="copy(twentyConnection.twenty.webhook.secret)"><Icon name="copy" /></button>
              </div>
            </template>
          </template>
          <div v-if="!twentyOpen && twentyConnection.sample" class="acts">
            <button class="btn sm" type="button" :disabled="busy === 'sample:twenty'" @click="removeSample('twenty')">{{ t('sample.removeOne', { name: catalog.name('twenty') }) }}</button>
          </div>
          <div v-else-if="!twentyOpen" class="acts">
            <button class="btn sm" type="button" @click="editTwenty">{{ t('connections.edit') }}</button>
            <button class="btn sm" type="button" :disabled="busy === 'twenty'" data-testid="twenty-tasks-toggle" @click="toggleTwentyTasks">
              {{ t(twentyTasks?.enabled ? 'connections.tasksTurnOff' : 'connections.tasksTurnOn') }}
            </button>
            <button class="btn sm" type="button" :disabled="busy === 'twenty'" @click="syncConnection('twenty', twentyConnection.id)">{{ t('connections.syncNow') }}</button>
            <RouterLink v-if="admin" class="btn sm" :to="{ name: 'settings-connection-feed', params: { id: twentyConnection.id } }" data-testid="twenty-feed">{{ t('connectionFeed.open') }}</RouterLink>
            <button class="btn sm" type="button" :disabled="busy === 'twenty'" @click="disconnectConnection('twenty', twentyConnection.id, catalog.name('twenty'))">{{ t('connections.disconnect') }}</button>
          </div>
        </div>
        <div v-if="twentySampleBeside" class="inst" data-state="connected">
          <div class="row"><span class="s">{{ t('sample.beside', { name: catalog.name('twenty') }) }}</span><SampleBadge /></div>
          <div class="acts"><button class="btn sm" type="button" :disabled="busy === 'sample:twenty'" @click="removeSample('twenty')">{{ t('sample.removeOne', { name: catalog.name('twenty') }) }}</button></div>
        </div>
        <section v-if="twentyOpen || !twentyConnection || twentyConnection.sample" class="block">
          <ol class="steps">
            <li>
              {{ t('gallery.twentyKeyStep') }}
              <a class="key-link" :href="twentyKeys" target="_blank" rel="noopener noreferrer">{{ t('gallery.twentyKeyLink') }}</a>
            </li>
          </ol>
          <TwentyForm v-if="twentyOpen" v-model="twenty" :keep-key="!!twentyConnection && !twentyConnection.sample" :busy="busy === 'twenty'" :errors="twentyErrors" @save="saveTwenty" @cancel="twentyOpen = false" />
          <div v-else class="acts"><button class="btn pri" type="button" @click="editTwenty">{{ t('connections.connect') }}</button></div>
        </section>
        <section v-if="currentRow?.info.reads.length" class="block reads">
          <h3 class="ch">{{ t('gallery.reads') }}</h3>
          <ul><li v-for="(r, i) in currentRow.info.reads" :key="i">{{ loc(r, locale) }}</li></ul>
        </section>
        <section v-if="currentRow?.info.never.length" class="block never">
          <h3 class="ch">{{ t('gallery.never') }}</h3>
          <ul><li v-for="(r, i) in currentRow.info.never" :key="i">{{ loc(r, locale) }}</li></ul>
        </section>
      </template>

      <!-- Inbound webhooks: one signed address per policy -->
      <!-- Fireflies: the team's meetings, by an admin's API key -->
      <template v-else-if="current?.kind === 'fireflies'">
        <p v-if="currentRow" class="s">{{ loc(currentRow.info.summary, locale) }}</p>
        <div v-if="firefliesConnection" class="inst" :data-state="firefliesConnection.lastError ? 'error' : 'connected'" data-testid="fireflies-connection">
          <div class="row">
            <span class="t name" dir="ltr">{{ firefliesConnection.fireflies?.account ?? firefliesConnection.displayName }}</span>
            <span class="chip" :class="stateChip(firefliesConnection.lastError ? 'error' : 'connected').cls">{{ t(stateChip(firefliesConnection.lastError ? 'error' : 'connected').key) }}</span>
          </div>
          <div class="s">
            {{ firefliesLine }}
            <template v-if="firefliesConnection.lastSyncedAt"> · {{ t('connections.lastSync', { when: ago(firefliesConnection.lastSyncedAt, now, locale) }) }}</template>
          </div>
          <p class="s">{{ t('connections.firefliesHint') }}</p>
          <p v-if="firefliesConnection.lastError" class="s err">{{ t('connections.error', { error: firefliesConnection.lastError }) }}</p>
          <div v-if="!firefliesOpen" class="acts">
            <button class="btn sm" type="button" @click="editFireflies">{{ t('connections.edit') }}</button>
            <button class="btn sm" type="button" :disabled="busy === 'fireflies'" @click="syncConnection('fireflies', firefliesConnection.id)">{{ t('connections.syncNow') }}</button>
            <RouterLink v-if="admin" class="btn sm pri" :to="{ name: 'settings-connection-feed', params: { id: firefliesConnection.id } }" data-testid="fireflies-feed">{{ t('connectionFeed.open') }}</RouterLink>
            <button class="btn sm" type="button" :disabled="busy === 'fireflies'" @click="disconnectConnection('fireflies', firefliesConnection.id, catalog.name('fireflies'))">{{ t('connections.disconnect') }}</button>
          </div>
        </div>
        <section v-if="firefliesOpen || !firefliesConnection" class="block">
          <ol class="steps">
            <li>
              {{ t('gallery.firefliesKeyStep') }}
              <a class="key-link" href="https://app.fireflies.ai/integrations" target="_blank" rel="noopener noreferrer">{{ t('gallery.firefliesKeyLink') }}</a>
            </li>
          </ol>
          <form v-if="firefliesOpen" class="mini" data-testid="fireflies-form" @submit.prevent="saveFireflies">
            <label class="field">{{ t('connections.twentyKey') }}<input v-model="firefliesKey" type="password" autocomplete="off" dir="ltr" :required="!firefliesConnection" :placeholder="firefliesConnection ? t('connections.keepKey') : ''" /><small v-if="firefliesErrors.apiKey" class="error">{{ firefliesErrors.apiKey[0] }}</small></label>
            <div class="acts"><button class="btn" type="button" @click="firefliesOpen = false">{{ t('connections.cancel') }}</button><button class="btn pri" type="submit" :disabled="busy === 'fireflies'">{{ t('connections.save') }}</button></div>
          </form>
          <div v-else class="acts"><button class="btn pri" type="button" @click="editFireflies">{{ t('connections.connect') }}</button></div>
        </section>
        <section v-if="currentRow?.info.reads.length" class="block reads">
          <h3 class="ch">{{ t('gallery.reads') }}</h3>
          <ul><li v-for="(r, i) in currentRow.info.reads" :key="i">{{ loc(r, locale) }}</li></ul>
        </section>
        <section v-if="currentRow?.info.never.length" class="block never">
          <h3 class="ch">{{ t('gallery.never') }}</h3>
          <ul><li v-for="(r, i) in currentRow.info.never" :key="i">{{ loc(r, locale) }}</li></ul>
        </section>
      </template>

      <template v-else-if="current?.kind === 'webhooks'">
        <p class="s">{{ t('connections.webhookSigned') }}</p>
        <ul v-if="webhooks.length" class="instances">
          <li v-for="hook in webhooks" :key="hook.policyId" class="inst" :data-state="hook.status === 'on' ? 'connected' : 'notConnected'">
            <div class="row"><span class="t name">{{ t('connections.webhook', { name: hook.name }) }}</span><span class="chip" :class="{ ok: hook.status === 'on' }">{{ t(`policies.status.${hook.status}`) }}</span></div>
            <div class="code-row">
              <div class="code">POST {{ hook.path }}</div>
              <button class="btn sm" type="button" :aria-label="t('connections.copy')" :title="t('connections.copy')" @click="copy(hook.path)"><Icon name="copy" /></button>
            </div>
            <div class="acts"><RouterLink :to="{ name: 'settings-policies', query: { id: hook.policyId } }">{{ t('connections.webhookSecret') }}</RouterLink></div>
          </li>
        </ul>
        <p v-else class="s">{{ t('gallery.noWebhooks') }}</p>
      </template>

      <!-- An OAuth app: the guided setup and its keys -->
      <template v-else-if="current?.kind === 'app' && appOf(current.provider)">
        <ConnectorAppCard :ref="(el) => (appCards[current!.provider] = el as InstanceType<typeof ConnectorAppCard> | null)" :app="appOf(current.provider)!"
          :used-by="usedBy(appOf(current.provider)!)" :busy="busy === `app:${current.provider}`" :errors="appErrors[current.provider]"
          @save="(input) => saveApp(appOf(current!.provider)!, input)" @remove="removeApp(appOf(current!.provider)!)" @check="checkApp(appOf(current!.provider)!)" @copy="copy" />
      </template>
    </SideDrawer>
  </div>
</template>

<style scoped>
/* Twenty's webhook line: a green dot while Twenty sends changes as they happen, grey while Kept only polls. */
.hook { display: flex; align-items: center; gap: 6px; }
.hook .dot { flex: none; inline-size: 8px; block-size: 8px; border-radius: 50%; background: var(--faint); }
.hook.live .dot { background: var(--ok); }
/* Each heading is its section's first child, so the global .sec:first-child rule zeroes its top margin; the gap spaces them instead. */
.conn { display: flex; flex-direction: column; gap: 32px; }
.conn > .banner { margin: 0; }
.group .sec { margin-block: 0 14px; }
.intro { margin-block: -6px 14px; }
.gallery { display: grid; grid-template-columns: repeat(auto-fill, minmax(min(240px, 100%), 1fr)); gap: 14px; }
.drawer-banner { margin: 0; }
.instances { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
.inst { background: var(--surface); border: 1px solid var(--line); border-inline-start: 3px solid var(--ok-ink); border-radius: var(--radius-sm); padding: 12px; display: flex; flex-direction: column; gap: 6px; min-inline-size: 0; }
.inst[data-state='error'] { border-inline-start-color: var(--error); }
.inst[data-state='notConnected'] { border-inline-start-color: var(--line-2); }
.row { display: flex; align-items: center; gap: 8px; }
.name { flex: 1 1 auto; min-inline-size: 0; overflow-wrap: anywhere; }
.block { display: flex; flex-direction: column; gap: 8px; }
.block .ch { margin: 0; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.err { color: var(--error); margin: 0; overflow-wrap: anywhere; }
.code-row { display: flex; gap: 6px; align-items: center; min-inline-size: 0; }
.code-row .code { flex: 1 1 auto; min-inline-size: 0; }
.steps { margin: 0; padding-inline-start: 20px; font-size: 13px; }
.key-link { display: inline-block; margin-block-start: 4px; font-weight: 600; }
.reads ul, .never ul { margin: 0; padding-inline-start: 18px; display: flex; flex-direction: column; gap: 4px; font-size: 13px; }
.reads li::marker { color: var(--ok-ink); }
.never li::marker { color: var(--error); }
.team-note { margin: 0 0 8px; }
.team-scroll { position: relative; overflow-x: auto; }
table { border-collapse: collapse; inline-size: 100%; font-size: 13px; }
th, td { text-align: start; padding: 8px 10px; border-block-start: 1px solid var(--grid); white-space: nowrap; }
thead th { border-block-start: 0; color: var(--muted); font-weight: 600; }
tbody th { font-weight: 500; }
.yes { color: var(--ok-ink); font-weight: 600; }
.no { color: var(--faint); }
</style>
