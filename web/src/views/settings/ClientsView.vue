<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { clientsApi, type ClientRow, type ClientSuggestion, type ClientsPage, type Tier, type TierColour } from '../../api/clients'
import { toggleOne, togglePage, toneVars, tierTone } from '../../lib/clients'
import ClientsTable from '../../components/clients/ClientsTable.vue'
import CrmStatus from '../../components/clients/CrmStatus.vue'
import DomainRules from '../../components/clients/DomainRules.vue'
import NoCrm from '../../components/clients/NoCrm.vue'
import TierChip from '../../components/clients/TierChip.vue'
import TierList from '../../components/clients/TierList.vue'

/**
 * Settings → Clients (admins). Tiers are exceptions: most clients have none and are handled the same, which is normal.
 * The page leads with the clients that do have a tier, from any source, and how each got it (set in Kept, the CRM's
 * field, a domain rule), with a way to add one: find a client and set its tier in Kept. "All clients" shows the whole
 * list the background CRM sync keeps, each row compact, the picker only on demand; many can be set at once. A tier
 * set in Kept wins over the CRM's field, which wins over a domain rule; "Use the CRM's" or "Clear" hands it back.
 */
const { t } = useI18n()

const tiers = ref<Tier[]>([])
const data = ref<ClientsPage | null>(null)
const suggestion = ref<ClientSuggestion | null>(null)
const search = ref('')
const tierFilter = ref('')
/** "tiered": the exceptions, clients with a tier from any source; "all": every client. */
const view = ref<'tiered' | 'all'>('tiered')
const page = ref(1)
const selected = ref<string[]>([])
const busy = ref(false)
const refreshing = ref(false)
const message = ref<{ text: string; bad: boolean } | null>(null)
const loaded = ref(false)

const connected = computed(() => data.value?.crm.connected ?? false)
const pages = computed(() => (data.value ? Math.max(1, Math.ceil(data.value.total / data.value.pageSize)) : 1))
const now = ref(new Date())
const provider = computed(() => (data.value?.crm.provider === 'twenty' || !data.value?.crm.provider ? 'Twenty' : data.value.crm.provider))

const listQuery = () => ({ search: search.value.trim(), tier: tierFilter.value || (view.value === 'tiered' ? 'any' : ''), page: page.value })
const tiered = computed(() => Object.values(data.value?.tierCounts ?? {}).reduce((a, b) => a + b, 0))
const everyone = computed(() => tiered.value + (data.value?.untiered ?? 0))

async function loadList() {
  data.value = await clientsApi.list(listQuery())
}
async function loadAll() {
  const [tr, list] = await Promise.all([clientsApi.tiers(), clientsApi.list(listQuery())])
  tiers.value = tr
  data.value = list
  now.value = new Date()
  suggestion.value = list.crm.connected && list.crm.companies > 0 ? await clientsApi.suggestion() : null
}
onMounted(async () => {
  await loadAll().catch(() => (message.value = { text: t('clients.loadFailed'), bad: true }))
  loaded.value = true
})

// While the first background sync runs, look again now and then so the list appears without a reload.
let polls = 0
const poller = setInterval(() => {
  now.value = new Date()
  if (!data.value?.crm.connected || data.value.crm.lastSyncedAt || polls >= 40) return
  polls++
  void loadAll().catch(() => {})
}, 15000)
onUnmounted(() => clearInterval(poller))

/** A new search or filter starts at page 1; the page watcher loads it, or we do when already there. */
function firstPage() {
  if (page.value !== 1) page.value = 1
  else void loadList()
}
let timer: ReturnType<typeof setTimeout> | undefined
watch(search, () => {
  clearTimeout(timer)
  timer = setTimeout(firstPage, 250)
})
watch([tierFilter, view], firstPage)

// Adding an exception: find any client, then set its tier right there.
const find = ref('')
const found = ref<ClientRow[]>([])
let findTimer: ReturnType<typeof setTimeout> | undefined
async function lookUp() {
  const q = find.value.trim()
  found.value = q ? (await clientsApi.list({ search: q, page: 1 }).catch(() => null))?.items.slice(0, 5) ?? [] : []
}
watch(find, () => {
  clearTimeout(findTimer)
  findTimer = setTimeout(() => void lookUp(), 250)
})
watch(page, () => void loadList())

async function act(work: () => Promise<unknown>, done?: string) {
  busy.value = true
  message.value = null
  try {
    await work()
    await loadAll()
    if (done) message.value = { text: done, bad: false }
  } catch {
    message.value = { text: t('clients.failed'), bad: true }
  } finally {
    busy.value = false
  }
}

const pick = (id: string, tier: string) => act(() => clientsApi.setTier(id, tier))
const clear = (id: string) => act(() => clientsApi.setTier(id, null))
async function pickFound(id: string, tier: string) {
  const name = found.value.find((r) => r.id === id)?.name ?? ''
  await act(() => clientsApi.setTier(id, tier), t('clients.add.done', { name, tier }))
  if (!message.value?.bad) find.value = ''
}
const clearFound = async (id: string) => {
  await clear(id)
  await lookUp()
}
async function bulk(tier: string | null) {
  const ids = [...selected.value]
  await act(() => clientsApi.setTiers(ids, tier), tier ? t('clients.bulkDone', { n: ids.length, tier }, ids.length) : t('clients.bulkCleared', { n: ids.length }, ids.length))
  if (!message.value?.bad) selected.value = []
}
const selectSuggested = () => (selected.value = [...new Set([...selected.value, ...(suggestion.value?.items.map((s) => s.id) ?? [])])])
async function applySuggestion() {
  const s = suggestion.value
  if (!s?.tier) return
  const ids = s.items.map((x) => x.id)
  await act(() => clientsApi.setTiers(ids, s.tier), t('clients.bulkDone', { n: ids.length, tier: s.tier }, ids.length))
}

async function refresh() {
  refreshing.value = true
  message.value = null
  try {
    const r = await clientsApi.refresh()
    await loadAll()
    message.value = r.error ? { text: t('clients.refreshFailed', { error: r.error }), bad: true } : { text: t('clients.refreshed'), bad: false }
  } catch {
    message.value = { text: t('clients.refreshBusy'), bad: true }
  } finally {
    refreshing.value = false
  }
}

const filters = computed(() => [
  { value: '', label: t('clients.filter.all'), count: null as number | null, tone: null as TierColour | null },
  ...tiers.value.map((x) => ({ value: x.name, label: x.name, count: data.value?.tierCounts[x.name] ?? 0, tone: x.colour })),
])
const views = computed(() => [
  { value: 'tiered' as const, label: t('clients.view.tiered'), count: tiered.value },
  { value: 'all' as const, label: t('clients.view.all'), count: everyone.value },
])
/** No client has a tier yet, and nothing narrows the list: say that's fine rather than show an empty table. */
const noExceptions = computed(() => view.value === 'tiered' && !search.value.trim() && !tierFilter.value && tiered.value === 0)
</script>

<template>
  <p v-if="message" class="banner" :class="{ bad: message.bad }" role="status">{{ message.text }}</p>

  <template v-if="loaded && !connected">
    <NoCrm />
    <DomainRules :tiers="tiers" open @changed="loadAll" />
    <TierList :tiers="tiers" @changed="loadAll" />
  </template>

  <template v-else-if="data">
    <div class="head">
      <h2 class="h2">{{ t('clients.title') }}</h2>
      <CrmStatus :crm="data.crm" :provider="provider" :syncing="refreshing" :now="now" @sync="refresh" />
      <p class="s lead">{{ t('clients.lead') }}</p>
    </div>

    <section class="card add" :aria-label="t('clients.add.title')">
      <p class="add-title">{{ t('clients.add.title') }}</p>
      <p class="s">{{ t('clients.add.lead') }}</p>
      <input v-model="find" class="search" type="search" :placeholder="t('clients.add.search')" :aria-label="t('clients.add.search')" data-find />
      <p v-if="find.trim() && !found.length" class="s">{{ t('clients.noMatch') }}</p>
      <ClientsTable v-else-if="found.length" :rows="found" :tiers="tiers" :busy="busy" :selectable="false" @pick="pickFound" @clear="clearFound" />
    </section>

    <section v-if="suggestion?.tier && suggestion.items.length" class="card suggest" :style="toneVars(tierTone(tiers, suggestion.tier))">
      <p class="sg-title">
        <TierChip :tiers="tiers" :name="suggestion.tier" />
        {{ t('clients.suggest.title', { tier: suggestion.tier, n: suggestion.items.length, days: suggestion.days }, suggestion.items.length) }}
      </p>
      <p class="s">{{ t('clients.suggest.why', { days: suggestion.days }) }}</p>
      <div class="chips">
        <span v-for="s in suggestion.items" :key="s.id" class="chip">{{ s.name }}<span class="sg-n">{{ t('clients.suggest.counts', { threads: s.threads, contacts: s.contacts }) }}</span></span>
      </div>
      <div class="sg-btns">
        <button class="btn sm sg-apply" type="button" :disabled="busy" @click="applySuggestion">{{ t('clients.suggest.apply', { tier: suggestion.tier, n: suggestion.items.length }, suggestion.items.length) }}</button>
        <button class="btn sm" type="button" @click="selectSuggested">{{ t('clients.suggest.select') }}</button>
      </div>
    </section>

    <div class="tools">
      <div class="filters" role="radiogroup" :aria-label="t('clients.view.label')">
        <button v-for="v in views" :key="v.value" type="button" role="radio" class="flt" :class="{ on: view === v.value }" :aria-checked="view === v.value" data-tone="plain" :data-view="v.value" @click="view = v.value">
          {{ v.label }}<span class="n">{{ v.count }}</span>
        </button>
      </div>
      <input v-model="search" class="search" type="search" :placeholder="t('clients.search')" :aria-label="t('clients.search')" />
      <div v-if="tiers.length" class="filters" role="radiogroup" :aria-label="t('clients.filter.label')">
        <button
          v-for="f in filters" :key="f.value" type="button" role="radio" class="flt" :class="{ on: tierFilter === f.value }"
          :aria-checked="tierFilter === f.value" :style="f.tone ? toneVars(f.tone) : undefined" :data-tone="f.tone ?? 'plain'" @click="tierFilter = f.value"
        >
          <span v-if="f.tone" class="dot" aria-hidden="true"></span>{{ f.label }}<span v-if="f.count !== null" class="n">{{ f.count }}</span>
        </button>
      </div>
    </div>

    <p v-if="noExceptions && data.crm.companies" class="card none s" data-no-exceptions>{{ t('clients.noExceptions') }}</p>
    <p v-else-if="!data.items.length && (data.crm.companies || data.crm.lastSyncedAt)" class="card none s">{{ data.crm.companies ? t('clients.noMatch') : t('clients.noCompanies') }}</p>
    <ClientsTable
      v-else-if="data.items.length"
      :rows="data.items" :tiers="tiers" :selected="selected" :busy="busy"
      @toggle="(id) => (selected = toggleOne(selected, id))"
      @toggle-page="selected = togglePage(selected, data.items.map((r) => r.id))"
      @pick="pick" @clear="clear" @bulk-pick="bulk" @bulk-clear="bulk(null)" @deselect="selected = []"
    />

    <nav v-if="pages > 1" class="pager" :aria-label="t('clients.pager')">
      <button class="btn sm" type="button" :disabled="page <= 1" @click="page--">{{ t('clients.prev') }}</button>
      <span class="s">{{ t('clients.pageOf', { page: data.page, pages, total: data.total }) }}</span>
      <button class="btn sm" type="button" :disabled="page >= pages" @click="page++">{{ t('clients.next') }}</button>
    </nav>

    <TierList :tiers="tiers" @changed="loadAll" />
    <DomainRules :tiers="tiers" @changed="loadAll" />
  </template>
</template>

<style scoped>
.h2 { margin: 0; font-size: 18px; }
.head { display: flex; flex-direction: column; gap: 4px; margin-block-end: 14px; }
.suggest { margin-block-end: 14px; display: flex; flex-direction: column; gap: 8px; border-inline-start: 4px solid var(--t-dot); background: var(--client-bg); }
.sg-title { margin: 0; display: flex; flex-wrap: wrap; align-items: center; gap: 8px; font-weight: 600; }
.suggest .s { margin: 0; }
.sg-n { margin-inline-start: 6px; color: var(--faint); font-weight: 400; }
.sg-btns { display: flex; flex-wrap: wrap; gap: 8px; }
.sg-apply { background: var(--t-bg); color: var(--t-ink); border-color: var(--t-dot); font-weight: 600; }
.tools { display: flex; flex-wrap: wrap; align-items: center; gap: 10px 14px; margin-block-end: 12px; }
.search { flex: 1 1 220px; block-size: 36px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 12px; font: inherit; background: var(--surface); color: var(--ink); }
.filters { display: flex; flex-wrap: wrap; gap: 6px; }
.flt { display: inline-flex; align-items: center; gap: 6px; block-size: 30px; padding-inline: 10px; border-radius: 999px; border: 1px solid var(--line-2); background: var(--surface); color: var(--ink-2); font: inherit; font-size: 12.5px; font-weight: 500; cursor: pointer; }
.flt .dot { inline-size: 8px; block-size: 8px; border-radius: 999px; background: var(--t-dot); }
.flt .n { font-size: 11px; color: var(--faint); }
.flt.on { background: var(--t-bg, var(--ink)); color: var(--t-ink, #fff); border-color: var(--t-dot, var(--ink)); }
.flt.on .dot { background: currentColor; }
.flt.on .n { color: inherit; }
.flt[data-tone='plain'].on { background: var(--ink); color: #fff; border-color: var(--ink); }
.lead { margin: 4px 0 0; max-inline-size: 70ch; }
.add { margin-block-end: 14px; display: flex; flex-direction: column; gap: 8px; }
.add-title { margin: 0; font-weight: 600; }
.add .s { margin: 0; }
.add .search { flex: none; }
.add :deep(.rows) { box-shadow: none; }
.none { padding: 24px; margin: 0; }
.pager { display: flex; align-items: center; justify-content: center; gap: 12px; margin-block: 12px 4px; }
:deep(.tier-list), :deep(.rules) { margin-block-start: 16px; }
</style>
