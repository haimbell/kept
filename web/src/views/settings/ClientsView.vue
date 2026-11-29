<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { clientsApi, type ClientSuggestion, type ClientsPage, type Tier, type TierColour } from '../../api/clients'
import { toggleOne, togglePage, toneVars, tierTone } from '../../lib/clients'
import { ago } from '../../lib/connections'
import ClientsTable from '../../components/clients/ClientsTable.vue'
import DomainRules from '../../components/clients/DomainRules.vue'
import TierChip from '../../components/clients/TierChip.vue'
import TierList from '../../components/clients/TierList.vue'

/**
 * Settings → Clients (admins): the companies fetched from the CRM, each with a tier picked here or taken from the
 * CRM's field or a domain rule, and where it came from. Search, filter by tier, untiered first, set many at once, and
 * a suggestion to start from. Without a CRM: connect Twenty, and the domain rules meanwhile.
 */
const { t, locale } = useI18n()

const tiers = ref<Tier[]>([])
const data = ref<ClientsPage | null>(null)
const suggestion = ref<ClientSuggestion | null>(null)
const search = ref('')
const tierFilter = ref('')
const untieredFirst = ref(true)
const page = ref(1)
const selected = ref<string[]>([])
const busy = ref(false)
const refreshing = ref(false)
const message = ref<{ text: string; bad: boolean } | null>(null)
const loaded = ref(false)

const connected = computed(() => data.value?.crm.connected ?? false)
const pages = computed(() => (data.value ? Math.max(1, Math.ceil(data.value.total / data.value.pageSize)) : 1))
const synced = computed(() => (data.value?.crm.lastSyncedAt ? ago(data.value.crm.lastSyncedAt, new Date(), locale.value) : null))
const provider = computed(() => (data.value?.crm.provider === 'twenty' || !data.value?.crm.provider ? 'Twenty' : data.value.crm.provider))

async function loadList() {
  data.value = await clientsApi.list({ search: search.value.trim(), tier: tierFilter.value, page: page.value, untieredFirst: untieredFirst.value })
}
async function loadAll() {
  const [tr, list] = await Promise.all([clientsApi.tiers(), clientsApi.list({ search: search.value.trim(), tier: tierFilter.value, page: page.value, untieredFirst: untieredFirst.value })])
  tiers.value = tr
  data.value = list
  suggestion.value = list.crm.connected && list.crm.companies > 0 ? await clientsApi.suggestion() : null
}
onMounted(async () => {
  await loadAll().catch(() => (message.value = { text: t('clients.loadFailed'), bad: true }))
  loaded.value = true
})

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
watch([tierFilter, untieredFirst], firstPage)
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
  { value: 'none', label: t('clients.filter.untiered'), count: data.value?.untiered ?? 0, tone: null },
])
</script>

<template>
  <p v-if="message" class="banner" :class="{ bad: message.bad }" role="status">{{ message.text }}</p>

  <template v-if="loaded && !connected">
    <section class="card empty-crm">
      <p class="ch">{{ t('clients.title') }}</p>
      <h2 class="h2">{{ t('clients.empty.title') }}</h2>
      <p class="s">{{ t('clients.empty.body') }}</p>
      <RouterLink class="btn lg cta" :to="{ name: 'settings-connections' }">{{ t('clients.empty.cta') }}</RouterLink>
      <p class="s">{{ t('clients.empty.meanwhile') }}</p>
    </section>
    <DomainRules :tiers="tiers" open @changed="loadAll" />
    <TierList :tiers="tiers" @changed="loadAll" />
  </template>

  <template v-else-if="data">
    <div class="head">
      <div>
        <h2 class="h2">{{ t('clients.title') }}</h2>
        <p class="s">
          {{ t('clients.fromCrm', { n: data.crm.companies, provider }, data.crm.companies) }}
          <template v-if="data.crm.tierField"> · {{ t('clients.tierField', { field: data.crm.tierField }) }}</template>
          <template v-if="synced"> · {{ t('clients.synced', { when: synced }) }}</template>
        </p>
      </div>
      <span class="spacer"></span>
      <button class="btn refresh" type="button" :disabled="refreshing" @click="refresh">{{ refreshing ? t('clients.refreshing') : t('clients.refresh') }}</button>
    </div>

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
      <input v-model="search" class="search" type="search" :placeholder="t('clients.search')" :aria-label="t('clients.search')" />
      <div class="filters" role="radiogroup" :aria-label="t('clients.filter.label')">
        <button
          v-for="f in filters" :key="f.value" type="button" role="radio" class="flt" :class="{ on: tierFilter === f.value }"
          :aria-checked="tierFilter === f.value" :style="f.tone ? toneVars(f.tone) : undefined" :data-tone="f.tone ?? 'plain'" @click="tierFilter = f.value"
        >
          <span v-if="f.tone" class="dot" aria-hidden="true"></span>{{ f.label }}<span v-if="f.count !== null" class="n">{{ f.count }}</span>
        </button>
      </div>
      <label class="tog"><input v-model="untieredFirst" type="checkbox" />{{ t('clients.untieredFirst') }}</label>
    </div>

    <p v-if="!data.items.length" class="card none s">{{ data.crm.companies ? t('clients.noMatch') : t('clients.noCompanies') }}</p>
    <ClientsTable
      v-else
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
.head { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 12px; margin-block-end: 14px; }
.head .s { margin: 4px 0 0; }
.refresh { border-color: var(--accent); color: var(--accent); }
.refresh:hover { background: var(--deadline-bg); color: var(--accent); }
.empty-crm { display: flex; flex-direction: column; align-items: flex-start; gap: 10px; padding: 28px; margin-block-end: 16px; background: var(--deadline-bg); border-color: var(--focus); }
.empty-crm .ch { margin: 0; color: var(--due-ink); }
.empty-crm .s { margin: 0; max-inline-size: 560px; }
.cta { background: var(--accent); border-color: var(--accent); color: #fff; text-decoration: none; display: inline-flex; align-items: center; }
.cta:hover { background: var(--link-hover); border-color: var(--link-hover); color: #fff; }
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
.tog { display: inline-flex; align-items: center; gap: 8px; font-size: 13px; }
.tog input { inline-size: 16px; block-size: 16px; margin: 0; }
.none { padding: 24px; margin: 0; }
.pager { display: flex; align-items: center; justify-content: center; gap: 12px; margin-block: 12px 4px; }
:deep(.tier-list), :deep(.rules) { margin-block-start: 16px; }
</style>
