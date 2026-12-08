<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { connectionFeedApi, type ConnectionFeed, type FeedItem, type FeedPerson } from '../../api/connectionFeed'
import ProviderIcon from '../../components/sources/ProviderIcon.vue'
import { useProviders } from '../../composables/useProviders'
import { counts, daysFrom, feedFilters, groupRows, inFilter, personOf, rowsOf, type FeedFilter } from '../../lib/connectionFeed'
import { ago } from '../../lib/connections'
import { formatDay } from '../../lib/time'
import { currentUser } from '../../session'
import { useLive } from '../../lib/live'

/**
 * An org connection's feed (Admin → Connector apps → a source → What came in): everything it brought in over a
 * period and where each item landed: who got it, what intake did, when it is planned or held against its deadline, and
 * the person's load this week, so "pushed to next week" reads against "Maya is at 130%". Items that went to no one (a
 * client's or a group's action item) are listed too. For the CRM, the client sync as well. Titles are outside text.
 */
const props = withDefaults(defineProps<{ now?: Date }>(), { now: () => new Date() })
const { t, locale } = useI18n()
const route = useRoute()
const providers = useProviders()

const ranges = [1, 7, 30] as const
const days = ref<number>(7)
const feed = ref<ConnectionFeed | null>(null)
const error = ref(false)
const loading = ref(false)
const filter = ref<FeedFilter>('all')
const person = ref<string | null>(null)

/** Quiet: a live reload keeps the feed on screen (no loading state). */
async function load(quiet = false) {
  loading.value = !quiet
  error.value = false
  try {
    feed.value = await connectionFeedApi.get(String(route.params.id), days.value)
  } catch {
    error.value = true
  } finally {
    loading.value = false
  }
}
watch([() => route.params.id, days], () => load(), { immediate: true })
useLive(['sources', 'incoming'], () => load(true))

const zone = computed(() => currentUser.value?.timeZone ?? 'UTC')
const name = computed(() => (feed.value ? providers.name(feed.value.provider) : ''))
const rows = computed(() => (feed.value ? rowsOf(feed.value) : []))
const byPerson = computed(() => (person.value ? rows.value.filter((r) => personOf(r) === person.value) : rows.value))
const tally = computed(() => counts(byPerson.value))
const groups = computed(() => groupRows(byPerson.value.filter((r) => inFilter(r, filter.value)), feed.value?.provider ?? '', zone.value))
const people = computed(() => new Map((feed.value?.people ?? []).map((p) => [p.id, p])))
const perPerson = computed(() => {
  const n = new Map<string, number>()
  for (const r of rows.value) {
    const id = personOf(r)
    if (id) n.set(id, (n.get(id) ?? 0) + 1)
  }
  return n
})
const shownFilters = computed(() => feedFilters.filter((f) => f === 'all' || tally.value[f] > 0 || f === filter.value))

const percent = (p: number) => new Intl.NumberFormat(locale.value, { style: 'percent' }).format(p / 100)
const loadChip = (p: FeedPerson | undefined) => (!p || p.percent == null ? '' : p.status === 'over' ? 'risk' : p.status === 'under' ? 'info' : 'ok')
const loadText = (p: FeedPerson | undefined) => (p?.percent == null ? t('connectionFeed.noLoad') : t('connectionFeed.load', { percent: percent(p.percent) }))

const when = (instant: string) =>
  new Intl.DateTimeFormat(locale.value, { timeZone: zone.value, weekday: 'short', day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', hourCycle: 'h23' })
    .format(new Date(instant))
const shortDay = (instant: string) => new Intl.DateTimeFormat(locale.value, { timeZone: zone.value, weekday: 'short', day: 'numeric', month: 'short' }).format(new Date(instant))
function away(instant: string) {
  const n = daysFrom(instant, zone.value, props.now)
  return n <= 0 ? t('connectionFeed.today') : n === 1 ? t('connectionFeed.tomorrow') : t('connectionFeed.inDays', { n })
}

const landingChip: Record<FeedItem['landing'], string> = {
  pending: '', planned: 'ok', waiting: 'waiting', notPlaced: 'warn', done: 'ok', dropped: '', ignored: '', calendar: 'info',
}
function to(item: FeedItem) {
  if (!item.personId) return item.work ? t('connectionFeed.toTeam') : null
  return t('connectionFeed.to', { name: people.value.get(item.personId)?.name ?? '?' })
}
function plan(item: FeedItem) {
  const w = item.work
  if (!w || w.status !== 'open') return null
  if (!w.plannedAt) return t('connectionFeed.noTime')
  return t(w.awaitsAccept ? 'connectionFeed.heldAt' : 'connectionFeed.plannedAt', { when: `${when(w.plannedAt)} · ${away(w.plannedAt)}` })
}
function lateLine(item: FeedItem) {
  const w = item.work
  if (!w?.late) return null
  return w.deadlineAt ? t('connectionFeed.late', { when: shortDay(w.deadlineAt) }) : t('connectionFeed.lateTarget', { when: shortDay(w.targetAt!) })
}
</script>

<template>
  <div class="feedv">
    <RouterLink class="back s" :to="{ name: 'settings-connector-apps' }">← {{ t('connectionFeed.back') }}</RouterLink>

    <header v-if="feed" class="head">
      <ProviderIcon :provider="feed.provider" :icon="providers.info(feed.provider) ? providers.icon(feed.provider) : undefined" size="lg" />
      <div class="head-text">
        <h2 class="title">{{ t('connectionFeed.title') }} · {{ name }}</h2>
        <div class="s">
          {{ t('connectionFeed.subtitle', { name }) }}
          · {{ feed.lastSyncedAt ? t('connectionFeed.lastSync', { when: ago(feed.lastSyncedAt, now, locale) }) : t('connectionFeed.never') }}
        </div>
      </div>
      <label class="field range">
        <span class="s">{{ t('connectionFeed.range') }}</span>
        <select v-model.number="days" data-testid="feed-range">
          <option v-for="n in ranges" :key="n" :value="n">{{ n === 1 ? t('connectionFeed.day') : t('connectionFeed.days', { n }) }}</option>
        </select>
      </label>
    </header>

    <p v-if="error" class="banner bad" role="alert">{{ t('connectionFeed.error') }}</p>
    <p v-if="feed?.lastError" class="banner bad">{{ t('connectionFeed.syncError', { error: feed.lastError }) }}</p>

    <template v-if="feed">
      <section v-if="feed.crm" class="card crm" data-testid="feed-crm">
        <h3 class="ch">{{ t('connectionFeed.crm.title') }}</h3>
        <p class="crm-line">
          <span class="t">{{ t('connectionFeed.crm.summary', { companies: feed.crm.companies, people: feed.crm.people }) }}</span>
          <span v-if="feed.crm.untiered" class="chip">{{ t('connectionFeed.crm.untiered', { n: feed.crm.untiered }) }}</span>
          <span v-if="feed.crm.withoutOwner" class="chip warn">{{ t('connectionFeed.crm.withoutOwner', { n: feed.crm.withoutOwner }) }}</span>
        </p>
        <ul v-if="feed.crm.owners.length" class="owners">
          <li v-for="o in feed.crm.owners" :key="o.userId">
            <span class="t">{{ o.name }}</span>
            <span class="s">{{ t('connectionFeed.crm.owner', { companies: o.companies, people: o.people }) }}</span>
            <span v-if="people.get(o.userId)" class="chip" :class="loadChip(people.get(o.userId))">{{ loadText(people.get(o.userId)) }}</span>
          </li>
        </ul>
      </section>

      <section v-if="feed.people.length && rows.length" class="card who" :aria-label="t('connectionFeed.people')">
        <h3 class="ch">{{ t('connectionFeed.people') }}</h3>
        <div class="who-list" role="group">
          <button class="pchip" type="button" :aria-pressed="person === null" @click="person = null">{{ t('connectionFeed.everyone') }}</button>
          <button v-for="p in feed.people.filter((x) => perPerson.get(x.id))" :key="p.id" class="pchip" type="button" :aria-pressed="person === p.id"
            @click="person = person === p.id ? null : p.id">
            <span class="t">{{ p.name }}</span>
            <span class="s">{{ t('connectionFeed.personItems', { n: perPerson.get(p.id) }, perPerson.get(p.id) ?? 0) }}</span>
            <span class="chip" :class="loadChip(p)">{{ loadText(p) }}</span>
          </button>
        </div>
      </section>

      <div class="filters" role="group" :aria-label="t('connectionFeed.show')">
        <button v-for="f in shownFilters" :key="f" class="fchip" type="button" :data-filter="f" :aria-pressed="filter === f" @click="filter = f">
          {{ t(`connectionFeed.filters.${f}`) }} <span class="n">{{ tally[f] }}</span>
        </button>
      </div>

      <p v-if="feed.truncated" class="s">{{ t('connectionFeed.truncated') }}</p>
      <p v-if="!rows.length" class="card s empty">{{ t('connectionFeed.empty') }}</p>
      <p v-else-if="!groups.length" class="card s empty">{{ t('connectionFeed.emptyFilter') }}</p>

      <section v-for="g in groups" :key="g.key" class="card group">
        <header class="g-head">
          <span class="t g-title">{{ g.title ?? formatDay(g.date, locale) }}</span>
          <span class="s">{{ g.title ? `${formatDay(g.date, locale)} · ` : '' }}{{ t('connectionFeed.group', { n: g.rows.length }, g.rows.length) }}</span>
        </header>
        <ul class="rows">
          <li v-for="r in g.rows" :key="r.id" class="row" :data-type="r.type" :data-landing="r.type === 'item' ? r.item.landing : 'skipped'">
            <template v-if="r.type === 'item'">
              <div class="r-top">
                <a v-if="r.item.url" class="r-title t" :href="r.item.url" target="_blank" rel="noopener noreferrer" :title="t('connectionFeed.openSource')">{{ r.item.title }}</a>
                <span v-else class="r-title t">{{ r.item.title }}</span>
                <span class="chip" :class="landingChip[r.item.landing]">{{ t(`connectionFeed.landing.${r.item.landing}`) }}</span>
              </div>
              <div class="r-where">
                <span v-if="to(r.item)" class="to">{{ to(r.item) }}</span>
                <span v-if="r.item.personId && people.get(r.item.personId)" class="chip" :class="loadChip(people.get(r.item.personId))">{{ loadText(people.get(r.item.personId)) }}</span>
                <span v-if="plan(r.item)" class="s">{{ plan(r.item) }}</span>
                <span v-if="lateLine(r.item)" class="chip risk">{{ lateLine(r.item) }}</span>
                <span v-else-if="r.item.work?.deadlineAt && r.item.work.status === 'open'" class="s">{{ t('connectionFeed.deadline', { when: shortDay(r.item.work.deadlineAt) }) }}</span>
                <span v-if="r.item.resolvedInSource" class="chip">{{ t('connectionFeed.resolved') }}</span>
              </div>
              <div v-if="r.item.reason" class="s reason">{{ r.item.reason }}</div>
            </template>
            <template v-else>
              <div class="r-top">
                <a v-if="r.skipped.url" class="r-title t" :href="r.skipped.url" target="_blank" rel="noopener noreferrer" :title="t('connectionFeed.openSource')">{{ r.skipped.title }}</a>
                <span v-else class="r-title t">{{ r.skipped.title }}</span>
                <span class="chip">{{ t('connectionFeed.toNobody') }}</span>
              </div>
              <div class="s reason">
                <template v-if="r.skipped.for">{{ t('connectionFeed.skippedFor', { who: r.skipped.for }) }} · </template>{{ r.skipped.reason }}
              </div>
            </template>
          </li>
        </ul>
      </section>
    </template>
  </div>
</template>

<style scoped>
.feedv { display: flex; flex-direction: column; gap: 16px; min-inline-size: 0; }
.back { text-decoration: none; align-self: flex-start; }
.head { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
.head-text { flex: 1 1 260px; min-inline-size: 0; }
.title { margin: 0; font-size: 18px; font-weight: 700; }
.range { flex: none; }
.banner { margin: 0; }
.crm-line { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin: 0; }
.owners { list-style: none; margin: 12px 0 0; padding: 0; display: flex; flex-direction: column; gap: 6px; }
.owners li { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.who .ch { margin-block-end: 10px; }
.who-list { display: flex; flex-wrap: wrap; gap: 8px; }
.pchip, .fchip {
  display: inline-flex; align-items: center; gap: 8px; min-block-size: 32px; padding: 4px 10px; border-radius: var(--radius-sm);
  border: 1px solid var(--line); background: var(--surface); color: var(--ink); font: inherit; font-size: 13px; cursor: pointer; max-inline-size: 100%;
}
.pchip[aria-pressed='true'], .fchip[aria-pressed='true'] { border-color: var(--accent); background: var(--accent-soft); color: var(--accent-ink); }
.filters { display: flex; flex-wrap: wrap; gap: 6px; }
.fchip .n { font-weight: 600; color: var(--muted); }
.fchip[data-filter='late'] .n { color: var(--risk-ink); }
.empty { margin: 0; }
.group { padding: 0; overflow: hidden; }
.g-head { display: flex; flex-wrap: wrap; align-items: baseline; gap: 4px 10px; padding: 12px 16px; border-block-end: 1px solid var(--line); background: var(--surface-2, var(--surface)); }
.g-title { overflow-wrap: anywhere; }
.rows { list-style: none; margin: 0; padding: 0; }
.row { padding: 10px 16px; border-block-start: 1px solid var(--grid, var(--line)); display: flex; flex-direction: column; gap: 4px; min-inline-size: 0; }
.row:first-child { border-block-start: 0; }
.row[data-type='skipped'] { border-inline-start: 3px dashed var(--line-2, var(--line)); }
.row[data-type='skipped'] .r-title { color: var(--ink-2); }
.r-top { display: flex; align-items: flex-start; gap: 8px; }
.r-title { flex: 1 1 auto; min-inline-size: 0; overflow-wrap: anywhere; color: var(--ink); text-decoration: none; }
a.r-title:hover { text-decoration: underline; }
.r-where { display: flex; flex-wrap: wrap; align-items: center; gap: 6px 10px; font-size: 13px; }
.to { font-weight: 500; }
.reason { overflow-wrap: anywhere; }
</style>
