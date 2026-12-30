<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import type { TaskPanel as Panel } from '../../api/member'
import { isManager } from '../../api/auth'
import { tasksApi, type TaskRow } from '../../api/tasks'
import { teamApi, type Team } from '../../api/team'
import { useLive } from '../../lib/live'
import { providerName } from '../../lib/providerNames'
import {
  defaultSort, dueBucket, nextSort, presetCounts, presetNames, presetOf, presets, rowStatus, shownRows, sourceKind,
  type Filters, type Preset, type RowStatus, type Sort, type SortKey, type StatusFilter,
} from '../../lib/taskTable'
import { formatDue, formatTime, todayIn } from '../../lib/time'
import { currentUser } from '../../session'
import Icon from '../Icon.vue'
import LiveDot from '../LiveDot.vue'
import ProviderIcon from '../sources/ProviderIcon.vue'
import MoveDialog from '../member/MoveDialog.vue'
import TaskPanel from '../member/TaskPanel.vue'
import PlanToast from '../today/PlanToast.vue'
import { useUndo } from '../../composables/useUndo'
import type { UndoOffer } from '../../api/plan'

/**
 * All work (design: TasksTable; issue #145), its own page at /work in the top bar: every task you own by status, with saved
 * filters, search and sort, all in the page. A window onto the work, not a second place to manage it: a row opens the
 * same task card as on the day (?task=, so it's linkable), and order stays the planner's. On a phone the rows are cards.
 * A manager can pick whose work (design: TasksTableTeam; issue #173, ?who=): their teams', one team's or one person's,
 * with an Owner column; someone else's task opens as on their Person page.
 */
const { t, te, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const zone = computed(() => currentUser.value?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone)

// ---- Whose work: yours, or a manager's teams (the teams and people they see on Team) ----
const managing = computed(() => isManager(currentUser.value))
const teams = ref<Team[]>([])
const who = computed(() => managing.value && typeof route.query.who === 'string' ? route.query.who : 'me')
const team = computed(() => who.value !== 'me')
const myId = computed(() => currentUser.value?.id)
/** Everyone on the teams you manage but you, each once, by name. */
const teamPeople = computed(() => [...new Map(teams.value.flatMap((x) => x.members).filter((m) => m.id !== myId.value).map((m) => [m.id, m])).values()]
  .sort((a, b) => a.name.localeCompare(b.name, locale.value)))
const whoName = computed(() => teams.value.find((x) => x.id === who.value)?.name ?? teamPeople.value.find((p) => p.id === who.value)?.name ?? '')
const setWho = (w: string) => void router.replace({ query: { ...route.query, who: w === 'me' ? undefined : w, task: undefined } })
onMounted(async () => {
  if (!managing.value) return
  try {
    teams.value = await teamApi.teams()
  } catch {
    // The picker keeps You and My teams; the table says if the work can't load.
  }
})

const rows = ref<TaskRow[] | null>(null)
const failed = ref(false)
let asked = 0
async function load() {
  const ask = ++asked
  try {
    const got = await tasksApi.table(who.value)
    if (ask !== asked) return
    rows.value = got
    failed.value = false
  } catch {
    if (ask === asked) failed.value = true
  }
}
onMounted(load)
watch(who, () => {
  rows.value = null
  void load()
})
// Your own work follows your changes; a team's follows everyone's.
useLive(['plan', 'incoming', 'agents', 'attention'], load, { person: () => team.value ? null : currentUser.value?.id })
defineExpose({ reload: load })
const emit = defineEmits<{ changed: [] }>()

// The clock for due and "3 min ago", a minute at a time.
const now = ref(new Date())
const tick = setInterval(() => (now.value = new Date()), 60_000)
onBeforeUnmount(() => clearInterval(tick))

// ---- Filters: a saved one is ?filter= so a link opens it; your own changes stay on the page ----
const initial = (): Preset => (presetNames as string[]).includes(String(route.query.filter)) ? route.query.filter as Preset : 'open'
const filters = ref<Filters>({ ...presets[initial()] })
const sort = ref<Sort>(defaultSort)
const saved = computed(() => presetOf(filters.value))
function pick(p: Preset) {
  filters.value = { ...presets[p] }
  void router.replace({ query: { ...route.query, filter: p === 'open' ? undefined : p } })
}
watch(saved, (p) => {
  if (p === null && route.query.filter) void router.replace({ query: { ...route.query, filter: undefined } })
})
const counts = computed(() => rows.value ? presetCounts(rows.value, now.value, zone.value) : null)
const shown = computed(() => rows.value ? shownRows(rows.value, filters.value, sort.value, now.value, zone.value) : [])
const statusFilters: StatusFilter[] = ['notDone', 'open', 'waiting', 'agents', 'done', 'dropped', 'all']
/** The source kinds in your work, for the Source filter: only ones that are there. */
const sourceKinds = computed(() => [...new Set((rows.value ?? []).map(sourceKind))].sort())
/** A source kind as people know it: "Email", "From a person", or the app's name (GitHub, Jira…). */
const sourceName = (kind: string) => te(`allWork.source.${kind}`) ? t(`allWork.source.${kind}`) : providerName(kind)
/** The row's source chip: "Gmail", "Twenty #5698", "GitHub platform-web#84", "From Dana Levi", "Added in Kept". */
function source(r: TaskRow): string {
  const s = r.sources[0]
  if (!s) return t('allWork.source.kept')
  if (s.kind === 'person') return t('calendar.source.person', { name: s.label ?? '' })
  if (s.kind === 'link') return s.label ?? sourceName('link')
  return s.label ? `${sourceName(s.kind)} ${s.label}` : sourceName(s.kind)
}
const filtersOpen = ref(false)

// Someone else's work: Owner instead of Who's on it, which would only repeat their name; their agent shows under it.
const columns = computed<SortKey[]>(() => team.value
  ? ['title', 'owner', 'status', 'planned', 'due', 'source', 'activity']
  : ['title', 'status', 'on', 'planned', 'due', 'source', 'activity'])
const ariaSort = (key: SortKey) => sort.value.key === key ? (sort.value.dir === 1 ? 'ascending' : 'descending') : undefined
const sortBy = (key: SortKey) => (sort.value = nextSort(sort.value, key))

// ---- What each cell says ----
const statusClass: Record<RowStatus, string> = { open: '', running: 'ok', review: 'accent', waiting: 'warn', done: 'info', dropped: '' }
const time = (i: string) => formatTime(i, zone.value, locale.value)
const isToday = (i: string) => todayIn(zone.value, new Date(i)) === todayIn(zone.value, now.value)
/** "TB" for Tom Bar. */
const initials = (name: string) => name.split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0]!.toLocaleUpperCase()).join('')
const mine = (r: TaskRow) => r.owner.id === myId.value
/** "You", or their name on someone else's task. */
const owner = (r: TaskRow) => mine(r) ? t('allWork.on.you') : r.owner.name
const statusLabel = (r: TaskRow) => rowStatus(r) === 'review' && !mine(r) ? t('allWork.rowStatus.reviewOf') : t(`allWork.rowStatus.${rowStatus(r)}`)

/** "Running now" on the chip; who's on it says the rest. */
function on(r: TaskRow): { who: string; what: string | null } {
  const a = r.agent
  if (!a || r.status !== 'open') return { who: owner(r), what: r.awaitingReply ? t('allWork.on.notAccepted') : null }
  const who = a.client ?? t('allWork.on.agent')
  if (a.state === 'working') return { who, what: t('allWork.on.working', { ago: ago(a.lastSeenAt) }) }
  if (a.state === 'idle') return { who, what: t('allWork.on.idle', { time: when(a.lastSeenAt) }) }
  return { who, what: t(mine(r) ? 'allWork.on.finished' : 'allWork.on.finishedOf') }
}

/** Under the owner on a team's work: their agent and what it's doing, or that they haven't accepted it yet. */
function ownerNote(r: TaskRow): string | null {
  const o = on(r)
  return r.agent && r.status === 'open' ? `${o.who} · ${o.what}` : o.what
}

/** "Today 15:00", "Wed 10:40" within a week, "9 Dec" further off. */
function when(i: string): string {
  return isToday(i) ? t('allWork.todayAt', { time: time(i) }) : formatDue(i, now.value.toISOString(), zone.value, locale.value)
}

function planned(r: TaskRow): string {
  if (r.plannedAt) return when(r.plannedAt)
  if (r.status === 'done' || r.status === 'dropped') return '—'
  if (r.status === 'waiting') return r.waitingUntil ? t('allWork.planned.waitingUntil', { date: when(r.waitingUntil) }) : t('allWork.planned.waiting')
  return r.agent && r.agent.state !== 'idle' ? t(mine(r) ? 'allWork.planned.agent' : 'allWork.planned.agentOf') : t('allWork.planned.none')
}

function due(r: TaskRow): string {
  return r.deadlineAt ? when(r.deadlineAt) : t('allWork.due.none')
}

function ago(i: string): string {
  const minutes = Math.round((now.value.getTime() - Date.parse(i)) / 60_000)
  const rtf = new Intl.RelativeTimeFormat(locale.value, { numeric: 'auto', style: 'short' })
  if (minutes < 1) return t('allWork.justNow')
  if (minutes < 60) return rtf.format(-minutes, 'minute')
  if (isToday(i)) return rtf.format(-Math.round(minutes / 60), 'hour')
  const days = Math.max(1, Math.round((Date.parse(`${todayIn(zone.value, now.value)}T00:00:00Z`) - Date.parse(`${todayIn(zone.value, new Date(i))}T00:00:00Z`)) / 86_400_000))
  return days < 7 ? rtf.format(-days, 'day') : new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', timeZone: zone.value }).format(new Date(i))
}

/** "You: marked it done", "Dana Levi: added it", "Kept: missed it", "Claude Code: still working". */
function activity(r: TaskRow): string {
  const a = r.activity
  const who = a.by === 'you' ? t('allWork.on.you') : a.by === 'kept' ? t('allWork.kept') : a.name ?? (a.by === 'agent' ? t('allWork.on.agent') : t('allWork.someone'))
  const what = a.kind === 'agent' ? t(`allWork.did.${r.agent?.state === 'finished' ? 'agentFinished' : r.agent?.state === 'idle' ? 'agentIdle' : 'agentWorking'}`) : (te(`allWork.did.${a.kind}`) ? t(`allWork.did.${a.kind}`) : t('allWork.did.updated'))
  return `${who}: ${what}`
}

// ---- The task card, as on the day ----
const selected = computed(() => typeof route.query.task === 'string' ? route.query.task : null)
/** Whose the open card is when it isn't yours: the card then reads as on their Person page. */
const selectedOf = computed(() => {
  const r = rows.value?.find((x) => x.id === selected.value)
  return r && !mine(r) ? r.owner.name : null
})
const open = (id: string) => void router.replace({ query: { ...route.query, task: id } })
const close = () => void router.replace({ query: { ...route.query, task: undefined } })
const moving = ref<Panel | null>(null)
async function reload() {
  await load()
  emit('changed')
}
const undo = useUndo({ reload })
async function moved(title: string, offer: UndoOffer | null) {
  moving.value = null
  await reload()
  undo.moved(title, offer)
}
</script>

<template>
  <div class="top">
    <h1 class="h1">{{ who === 'me' ? t('allWork.title') : who === 'all' ? t('allWork.titleTeams') : t('allWork.titleOf', { name: whoName }) }}</h1>
    <label v-if="managing" class="whose">{{ t('allWork.whose') }}
      <select :value="who" :aria-label="t('allWork.whoseLabel')" @change="setWho(($event.target as HTMLSelectElement).value)">
        <option value="me">{{ t('allWork.who.me') }}</option>
        <option value="all">{{ t('allWork.who.all') }}</option>
        <optgroup v-if="teams.length > 1" :label="t('allWork.who.teams')">
          <option v-for="x in teams" :key="x.id" :value="x.id">{{ x.name }}</option>
        </optgroup>
        <optgroup v-if="teamPeople.length" :label="t('allWork.who.people')">
          <option v-for="p in teamPeople" :key="p.id" :value="p.id">{{ p.name }}</option>
        </optgroup>
      </select>
    </label>
    <LiveDot />
    <p class="lede">{{ who === 'me' ? t('allWork.lede') : who === 'all' ? t('allWork.ledeTeams') : t('allWork.ledeOf') }}</p>
  </div>

  <p v-if="failed" class="card error" role="alert">{{ team ? t('allWork.failedTeam') : t('allWork.failed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <p v-else-if="!rows" class="muted">{{ t('common.loading') }}</p>
  <div v-else class="layout">
    <section class="primary aw" :aria-label="t('allWork.title')">
      <nav class="saved" :aria-label="t('allWork.saved')">
        <button v-for="p in presetNames" :key="p" type="button" class="pill" :aria-pressed="saved === p" @click="pick(p)">
          {{ t(`allWork.preset.${p}`) }}<span class="n" :class="{ hot: p === 'overdue' && counts?.overdue }">{{ counts?.[p] }}</span>
        </button>
      </nav>

      <div class="bar">
        <label class="search">
          <Icon name="search" />
          <input v-model="filters.q" type="search" :placeholder="team ? t('allWork.searchTeam') : t('allWork.search')" :aria-label="t('allWork.searchLabel')" />
        </label>
        <button type="button" class="btn more" :aria-expanded="filtersOpen" @click="filtersOpen = !filtersOpen"><Icon name="filter" />{{ t('allWork.filters') }}</button>
      </div>

      <div class="card filters" :class="{ open: filtersOpen }">
        <div class="seg" role="group" :aria-label="t('allWork.status')">
          <button v-for="s in statusFilters" :key="s" type="button" :aria-pressed="filters.status === s" @click="filters.status = s">{{ t(`allWork.statusFilter.${s}`) }}</button>
        </div>
        <label class="fl">{{ t('allWork.dueLabel') }}
          <select v-model="filters.due">
            <option value="any">{{ t('allWork.dueFilter.any') }}</option>
            <option value="overdue">{{ t('allWork.dueFilter.overdue') }}</option>
            <option value="today">{{ t('allWork.dueFilter.today') }}</option>
            <option value="week">{{ t('allWork.dueFilter.week') }}</option>
          </select>
        </label>
        <label class="fl">{{ t('allWork.sourceLabel') }}
          <select v-model="filters.source">
            <option value="any">{{ t('allWork.source.any') }}</option>
            <option v-for="k in sourceKinds" :key="k" :value="k">{{ sourceName(k) }}</option>
          </select>
        </label>
        <label class="fl check"><input v-model="filters.agentOnly" type="checkbox" />{{ t('allWork.agentOnly') }}</label>
        <label class="fl phone-sort">{{ t('allWork.sortLabel') }}
          <select :value="sort.key" @change="sort = { key: ($event.target as HTMLSelectElement).value as SortKey, dir: 1 }">
            <option v-for="c in columns" :key="c" :value="c">{{ t(`allWork.col.${c}`) }}</option>
          </select>
        </label>
        <button v-if="saved !== 'open'" type="button" class="link" @click="pick('open')">{{ t('allWork.clear') }}</button>
      </div>

      <div class="card table-card" :class="{ narrow: !!selected }">
        <table class="tt">
          <thead>
            <tr>
              <th v-for="c in columns" :key="c" scope="col" :class="`c-${c}`" :aria-sort="ariaSort(c)">
                <button type="button" class="sortb" @click="sortBy(c)">{{ t(`allWork.col.${c}`) }}<span v-if="sort.key === c" aria-hidden="true">{{ sort.dir === 1 ? '↑' : '↓' }}</span></button>
              </th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="r in shown" :key="r.id" :class="{ sel: r.id === selected }" @click="open(r.id)">
              <th scope="row" class="c-title">
                <button type="button" class="ttl" :class="{ dropped: r.status === 'dropped' }" dir="auto" @click.stop="open(r.id)">{{ r.title }}</button>
              </th>
              <td v-if="team" class="c-owner"><span class="own" :class="{ me: mine(r) }"><span class="av" aria-hidden="true">{{ initials(r.owner.name) }}</span>{{ owner(r) }}</span><span v-if="ownerNote(r)" class="s">{{ ownerNote(r) }}</span></td>
              <td class="c-status"><span class="chip" :class="statusClass[rowStatus(r)]">{{ statusLabel(r) }}</span></td>
              <td v-if="!team" class="c-on"><span class="who">{{ on(r).who }}</span><span v-if="on(r).what" class="s">{{ on(r).what }}</span></td>
              <td class="c-planned" :class="{ muted: !r.plannedAt }">{{ planned(r) }}</td>
              <td class="c-due" :class="`due-${dueBucket(r, now, zone)}`">{{ due(r) }}</td>
              <td class="c-source"><a v-if="r.sources[0]?.url" class="sr" :href="r.sources[0].url" target="_blank" rel="noopener noreferrer" :title="source(r)" @click.stop><ProviderIcon :provider="r.sources[0].kind" :icon="r.sources[0].kind === 'person' ? 'person' : 'link'" size="xs" /><span class="st">{{ source(r) }}</span></a><span v-else class="sr" :title="source(r)"><ProviderIcon v-if="r.sources[0]" :provider="r.sources[0].kind" :icon="r.sources[0].kind === 'person' ? 'person' : 'link'" size="xs" /><span class="st">{{ source(r) }}</span></span></td>
              <td class="c-activity"><span>{{ ago(r.activity.at) }}</span><span class="s">{{ activity(r) }}</span></td>
            </tr>
          </tbody>
        </table>
        <ul class="cards" :aria-label="t('allWork.title')">
          <li v-for="r in shown" :key="r.id">
            <button type="button" class="rc" :class="{ sel: r.id === selected }" @click="open(r.id)">
              <span class="rc-top">
                <span class="ttl" :class="{ dropped: r.status === 'dropped' }" dir="auto">{{ r.title }}</span>
                <span class="chip" :class="statusClass[rowStatus(r)]">{{ statusLabel(r) }}</span>
              </span>
              <span class="s">
                <b v-if="team" class="own-s">{{ owner(r) }} · </b>
                <span v-if="r.deadlineAt" :class="`due-${dueBucket(r, now, zone)}`">{{ t('allWork.dueShort', { due: due(r) }) }} · </span>
                <template v-if="r.agent && r.status === 'open'">{{ on(r).who }} · {{ on(r).what }}</template>
                <template v-else>{{ planned(r) }}</template>
                · {{ source(r) }}
              </span>
            </button>
          </li>
        </ul>
        <p v-if="!shown.length" class="none">{{ rows.length ? t('allWork.noMatch') : t('allWork.empty') }}
          <button v-if="rows.length" type="button" class="link" @click="pick('open')">{{ t('allWork.clear') }}</button>
        </p>
      </div>

      <p class="foot"><span>{{ t('allWork.count', { shown: shown.length, total: rows.length }) }}</span><span>{{ team ? t('allWork.windowTeam') : t('allWork.window') }}</span></p>
    </section>

    <TaskPanel v-if="selected" :key="selected" :task-id="selected" :time-zone="zone" :now="selectedOf ? null : now.toISOString()" :person-name="selectedOf" @close="close" @changed="load(); emit('changed')" @move="moving = $event" />
  </div>

  <MoveDialog v-if="moving" :panel="moving" :time-zone="zone" @close="moving = null" @moved="moved" />
  <PlanToast :toast="undo.toast.value" @close="undo.dismiss" />
</template>

<style scoped>
.lede { margin: 0; color: var(--muted); font-size: 13.5px; }
.aw { display: flex; flex-direction: column; gap: 14px; }
.saved { display: flex; flex-wrap: wrap; gap: 8px; }
.pill {
  display: inline-flex; align-items: center; gap: 8px; block-size: 36px; padding-inline: 12px; border-radius: 999px; border: 1px solid var(--line-2);
  background: var(--surface); color: var(--ink-2); font: inherit; font-size: 13px; font-weight: 500; cursor: pointer; white-space: nowrap;
}
.pill:hover { border-color: var(--accent-line); }
.pill[aria-pressed='true'] { background: var(--accent); border-color: var(--accent); color: var(--on-accent); }
.n { min-inline-size: 20px; padding-inline: 6px; border-radius: 999px; font-size: 12px; font-weight: 600; background: var(--line-soft); color: var(--ink-2); text-align: center; }
.n.hot { background: var(--danger-bg); color: var(--danger-ink); }
.pill[aria-pressed='true'] .n { background: rgb(255 255 255 / 22%); color: var(--on-accent); }
.bar { display: flex; gap: 8px; }
.bar .search { flex: 1 1 auto; block-size: 40px; background: var(--surface); }
.bar .search input { flex: 1; min-inline-size: 0; border: 0; outline: none; background: transparent; font: inherit; color: var(--ink); }
.more { display: none; block-size: 40px; }
.filters { display: flex; flex-wrap: wrap; align-items: center; gap: 10px 14px; padding: 10px 12px; }
.filters .seg { flex-wrap: wrap; }
.fl { display: inline-flex; align-items: center; gap: 6px; font-size: 13px; color: var(--muted); }
.fl select { block-size: 36px; padding-inline: 8px; border-radius: var(--radius-sm); border: 1px solid var(--line-2); background: var(--surface); font: inherit; font-size: 13px; color: var(--ink); }
.fl.check { color: var(--ink-2); font-weight: 500; cursor: pointer; }
.fl.check input { inline-size: 16px; block-size: 16px; margin: 0; }
.phone-sort { display: none; }
.table-card { padding: 0; overflow-x: auto; }
.tt { inline-size: 100%; min-inline-size: 980px; border-collapse: separate; border-spacing: 0; font-size: 13.5px; }
.tt th, .tt td { padding: 10px 12px; text-align: start; vertical-align: top; border-block-end: 1px solid var(--line-soft); }
.tt thead th { padding: 0; background: var(--line-soft); border-block-end: 1px solid var(--line); white-space: nowrap; }
.tt tbody tr { cursor: pointer; }
.tt tbody tr:hover > *, .tt tbody tr.sel > * { background: var(--accent-soft); }
.tt tbody tr:last-child > * { border-block-end: 0; }
.tt td > .s, .tt td > .who { display: block; }
.tt .s { margin-block-start: 2px; }
.c-title { inline-size: 27%; font-weight: 400; }
/* A source label can be a whole Slack message: one line, cut short, the rest on hover. */
.c-title { min-inline-size: 240px; }
.c-owner { min-inline-size: 150px; }
.c-owner > .s { display: block; margin-block-start: 4px; padding-inline-start: 32px; }
.own { display: inline-flex; white-space: nowrap; align-items: center; gap: 8px; font-weight: 500; }
.own.me { color: var(--muted); font-weight: 400; }
.av { display: inline-grid; place-items: center; inline-size: 24px; block-size: 24px; border-radius: 999px; background: var(--accent-soft); color: var(--accent-ink); font-size: 10.5px; font-weight: 600; }
.own-s { font-weight: 600; color: var(--ink); }
.whose { display: inline-flex; align-items: center; gap: 8px; font-size: 13px; color: var(--muted); }
.whose select { block-size: 36px; padding-inline: 10px; border-radius: var(--radius-sm); border: 1px solid var(--accent-line); background: var(--accent-soft); font: inherit; font-size: 13.5px; font-weight: 600; color: var(--ink); }
.c-source { max-inline-size: 220px; }
.c-source .sr { max-inline-size: 100%; }
.st { min-inline-size: 0; overflow: hidden; text-overflow: ellipsis; }
.c-planned, .c-due { white-space: nowrap; }
.c-activity { min-inline-size: 170px; }
/* A task card open beside it: only what tells the rows apart, so nothing is cut off. */
.narrow .tt { min-inline-size: 0; }
.narrow :is(.c-on, .c-planned, .c-source, .c-activity) { display: none; }
.narrow .c-title { inline-size: auto; }
.sortb { display: flex; align-items: center; gap: 4px; inline-size: 100%; block-size: 40px; padding-inline: 12px; border: 0; background: none; font: inherit; font-size: 12.5px; font-weight: 600; color: var(--muted); cursor: pointer; }
.sortb:hover { color: var(--ink); }
.ttl { all: unset; font-weight: 600; color: var(--ink); cursor: pointer; overflow-wrap: anywhere; }
.ttl:hover { color: var(--link); text-decoration: underline; }
.ttl:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; border-radius: 2px; }
.ttl.dropped { text-decoration: line-through; color: var(--muted); }
.who { font-weight: 500; }
.due-overdue { color: var(--danger); font-weight: 600; }
.due-today { font-weight: 600; }
.due-none { color: var(--muted); }
.cards { display: none; }
.none { margin: 0; padding: 32px; text-align: center; color: var(--muted); }
.foot { margin: 0; display: flex; flex-wrap: wrap; justify-content: space-between; gap: 8px; font-size: 13px; color: var(--muted); }

@media (max-width: 720px) {
  .lede { display: none; }
  .saved { flex-wrap: nowrap; overflow-x: auto; margin-inline: -16px; padding-inline: 16px; scrollbar-width: none; }
  .more { display: inline-flex; }
  .filters { display: none; }
  .filters.open { display: flex; }
  .phone-sort { display: inline-flex; }
  .table-card { background: none; border: 0; box-shadow: none; overflow: visible; }
  .tt { display: none; }
  .cards { display: flex; flex-direction: column; gap: 8px; list-style: none; margin: 0; padding: 0; }
  .rc { all: unset; box-sizing: border-box; inline-size: 100%; display: flex; flex-direction: column; gap: 6px; padding: 12px 14px; border-radius: 12px; background: var(--surface); border: 1px solid var(--line); cursor: pointer; }
  .rc.sel { border-color: var(--accent-mid); }
  .rc:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
  .rc-top { display: flex; align-items: flex-start; justify-content: space-between; gap: 10px; }
  .rc .chip { flex: none; }
}
</style>
