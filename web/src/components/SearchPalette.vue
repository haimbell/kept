<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { isManager } from '../api/auth'
import { searchApi, type SearchFilter, type SearchHit, type SearchResult } from '../api/search'
import { useProviders } from '../composables/useProviders'
import { groupHits, highlight } from '../lib/search'
import { paletteQuery } from '../lib/palette'
import { currentUser } from '../session'
import Icon, { type IconName } from './Icon.vue'

/**
 * Search (design: Search), Ctrl K from anywhere: goals, tasks, plan history, linked tickets, people and (for
 * managers) policies, only what the person may see. ↑ ↓ to move, Enter to open, Esc to close.
 */
const emit = defineEmits<{ close: [] }>()
const { t, locale } = useI18n()
const router = useRouter()
const providers = useProviders()

// Starts from whatever was typed in the top bar's search box.
const q = ref(paletteQuery.value)
paletteQuery.value = ''
const filter = ref<SearchFilter>('all')
const result = ref<SearchResult | null>(null)
const loading = ref(false)
const failed = ref(false)
const selected = ref(0)
const input = ref<HTMLInputElement | null>(null)

const filters = computed<SearchFilter[]>(() => ['all', 'goals', 'tasks', 'history', 'tickets', 'people', ...(isManager(currentUser.value) ? (['policies'] as const) : [])])
const groups = computed(() => groupHits(result.value?.hits ?? []))
const flat = computed(() => groups.value.flatMap((g) => g.hits))

let timer: ReturnType<typeof setTimeout> | undefined
let seq = 0
async function run() {
  const query = q.value.trim()
  if (!query) {
    result.value = null
    return
  }
  const mine = ++seq
  loading.value = true
  try {
    const r = await searchApi.search(query, filter.value)
    if (mine === seq) {
      result.value = r
      failed.value = false
      selected.value = 0
    }
  } catch {
    if (mine === seq) failed.value = true
  } finally {
    if (mine === seq) loading.value = false
  }
}
watch(q, () => {
  clearTimeout(timer)
  timer = setTimeout(run, 160)
})
watch(filter, run)

const icon = (hit: SearchHit): IconName => {
  switch (hit.type) {
    case 'goal': return 'goal'
    case 'task': return 'task'
    case 'history': return 'history'
    case 'person': return 'person'
    case 'policy': return 'policy'
    default: return hit.provider ? providers.icon(hit.provider) : 'link'
  }
}
const fmtDate = (iso: string) => new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', month: 'short' }).format(new Date(iso))
function subtitle(hit: SearchHit): string {
  const parts: (string | null)[] =
    hit.type === 'ticket'
      ? [hit.provider ? providers.name(hit.provider) : null, hit.status, hit.detail]
      : hit.type === 'history'
        ? [hit.at ? fmtDate(hit.at) : null, hit.owner, hit.reason ? t('search.reason', { reason: hit.reason }) : null]
        : [hit.owner, hit.at ? fmtDate(hit.at) : null, hit.status ? t(`search.status.${hit.status}`, hit.status) : null, hit.detail]
  return parts.filter(Boolean).join(' · ')
}
const languageName = (code: string) => new Intl.DisplayNames([locale.value], { type: 'language' }).of(code) ?? code
const otherLanguage = (hit: SearchHit) => hit.language && !locale.value.startsWith(hit.language) && hit.language !== 'simple'

function open(hit: SearchHit | undefined) {
  if (!hit) return
  if (hit.type === 'ticket' && hit.url && !hit.taskId) {
    window.open(hit.url, '_blank', 'noopener')
    return
  }
  const to =
    hit.type === 'task' ? { name: 'today', query: { task: hit.id } }
    : (hit.type === 'history' || hit.type === 'ticket') && hit.taskId ? { name: 'today', query: { task: hit.taskId } }
    : hit.type === 'person' && isManager(currentUser.value) ? { name: 'person', params: { userId: hit.id } }
    : hit.type === 'policy' ? { name: 'settings-policies', query: { id: hit.id } }
    : hit.type === 'goal' ? { name: 'today', query: { view: 'week' } }
    : null
  if (!to) return
  emit('close')
  void router.push(to)
}

function onKey(e: KeyboardEvent) {
  if (e.key === 'Escape') {
    e.preventDefault()
    emit('close')
  } else if (e.key === 'ArrowDown') {
    e.preventDefault()
    selected.value = Math.min(selected.value + 1, Math.max(flat.value.length - 1, 0))
  } else if (e.key === 'ArrowUp') {
    e.preventDefault()
    selected.value = Math.max(selected.value - 1, 0)
  } else if (e.key === 'Enter') {
    e.preventDefault()
    open(flat.value[selected.value])
  }
}
watch(selected, async () => {
  await nextTick()
  document.querySelector('.pal .res.sel')?.scrollIntoView?.({ block: 'nearest' })
})
onMounted(() => {
  input.value?.focus()
  if (q.value.trim()) void run()
})
onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <div class="scrim" @click.self="emit('close')">
    <div class="pal" role="dialog" aria-modal="true" :aria-label="t('search.title')" @keydown="onKey">
      <div class="inp">
        <Icon name="search" />
        <label for="kept-search" class="sr-only">{{ t('search.label') }}</label>
        <input id="kept-search" ref="input" v-model="q" type="search" autocomplete="off" :placeholder="t('search.placeholder')"
          role="combobox" aria-controls="kept-search-results" :aria-expanded="flat.length > 0" :aria-activedescendant="flat.length ? `hit-${selected}` : undefined" />
        <button class="kbd" type="button" @click="emit('close')">{{ t('search.esc') }}</button>
      </div>
      <div class="tabs" role="group" :aria-label="t('search.filter')">
        <button v-for="f in filters" :key="f" class="tab" :class="{ on: filter === f }" type="button" :aria-pressed="filter === f" @click="filter = f">{{ t(`search.filters.${f}`) }}</button>
      </div>
      <div id="kept-search-results" class="results" role="listbox">
        <p v-if="!q.trim()" class="hint s">{{ t('search.hint') }}</p>
        <p v-else-if="failed" class="hint s error">{{ t('search.failed') }}</p>
        <p v-else-if="result && !flat.length && !loading" class="hint s">{{ t('search.none', { q: q.trim() }) }}</p>
        <div v-for="g in groups" :key="g.type" class="grp">
          <div class="gh">{{ t(`search.groups.${g.type}`) }}</div>
          <a v-for="hit in g.hits" :id="`hit-${flat.indexOf(hit)}`" :key="`${hit.type}:${hit.id}`" class="res" :class="{ sel: flat.indexOf(hit) === selected }"
            role="option" :aria-selected="flat.indexOf(hit) === selected" href="#" @click.prevent="open(hit)" @mousemove="selected = flat.indexOf(hit)">
            <span class="ic"><Icon :name="icon(hit)" /></span>
            <span class="body">
              <span class="t"><template v-for="(part, i) in highlight(hit.title, q)" :key="i"><mark v-if="part.mark">{{ part.text }}</mark><template v-else>{{ part.text }}</template></template></span>
              <span v-if="subtitle(hit)" class="s">{{ subtitle(hit) }}</span>
            </span>
            <span v-if="hit.type === 'ticket' && hit.provider" class="chip">{{ providers.name(hit.provider) }}</span>
            <span v-else-if="otherLanguage(hit)" class="chip">{{ languageName(hit.language) }}</span>
          </a>
        </div>
      </div>
      <div class="foot">
        <span>{{ t('search.move') }}</span><span>{{ t('search.enter') }}</span><span>{{ t('search.allowed') }}</span>
        <span v-if="result?.semantic">{{ t('search.semantic') }}</span>
      </div>
    </div>
  </div>
</template>

<style scoped>
.scrim { position: fixed; inset: 0; z-index: 30; background: rgba(24, 24, 27, 0.4); display: flex; justify-content: center; align-items: flex-start; padding: 96px 24px 24px; box-sizing: border-box; overflow-y: auto; }
.pal { background: var(--surface); border-radius: 14px; inline-size: 100%; max-inline-size: 720px; box-shadow: 0 24px 56px rgba(0, 0, 0, 0.2); overflow: hidden; }
.inp { display: flex; align-items: center; gap: 12px; padding-inline: 20px; block-size: 60px; border-block-end: 1px solid var(--grid); }
.inp input { flex: 1 1 0; border: 0; outline: 0; font: inherit; font-size: 18px; color: var(--ink); background: transparent; min-inline-size: 0; }
.inp :deep(svg) { inline-size: 20px; block-size: 20px; color: var(--muted); flex: none; }
.kbd { background: none; cursor: pointer; font: inherit; font-size: 12px; }
.sr-only { position: absolute; inline-size: 1px; block-size: 1px; overflow: hidden; clip-path: inset(50%); }
.tabs { display: flex; flex-wrap: wrap; gap: 6px; padding: 12px 20px; border-block-end: 1px solid var(--grid); }
.tab { block-size: 28px; padding-inline: 10px; border-radius: 999px; border: 1px solid var(--line); background: var(--surface); font: inherit; font-size: 13px; color: var(--ink-2); cursor: pointer; }
.tab.on { background: var(--accent); color: var(--on-accent); border-color: var(--accent); }
.results { max-block-size: 56vh; overflow-y: auto; }
.hint { padding: 16px 20px; margin: 0; }
.grp { padding: 8px 8px 4px; }
.gh { font-size: 12px; font-weight: 600; color: var(--muted); text-transform: uppercase; letter-spacing: 0.04em; padding: 8px 12px 4px; }
.res { display: flex; align-items: center; gap: 12px; padding: 10px 12px; border-radius: var(--radius-sm); text-decoration: none; color: var(--ink); }
.res:hover, .res.sel { background: var(--hover); color: var(--ink); }
.ic { inline-size: 32px; block-size: 32px; border-radius: var(--radius-sm); background: var(--line-soft); display: flex; align-items: center; justify-content: center; flex: none; color: var(--ink-2); }
.res.sel .ic { background: var(--surface); }
.ic :deep(svg) { inline-size: 16px; block-size: 16px; }
.body { display: flex; flex-direction: column; min-inline-size: 0; }
.body .t { overflow: hidden; text-overflow: ellipsis; }
mark { background: #fef08a; color: inherit; border-radius: 2px; }
.res .chip { margin-inline-start: auto; block-size: 20px; padding-inline: 6px; font-size: 11px; }
.foot { display: flex; flex-wrap: wrap; gap: 16px; padding: 12px 20px; border-block-start: 1px solid var(--grid); font-size: 12px; color: var(--muted); }
@media (max-width: 720px) {
  .scrim { padding: 0; }
  .pal { border-radius: 0; min-block-size: 100%; }
  .results { max-block-size: none; }
}
</style>
