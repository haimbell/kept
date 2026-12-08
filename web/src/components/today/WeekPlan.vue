<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { directionOf } from '../../i18n'
import { memberApi } from '../../api/member'
import { planApi, type DayView, type WeekView } from '../../api/plan'
import DayCalendar from '../DayCalendar.vue'
import DateHeading from '../DateHeading.vue'
import LiveDot from '../LiveDot.vue'
import { blockGroupLabel, groupBlocks } from '../../lib/managerCalendar'
import AllDayEvents from './AllDayEvents.vue'
import PlanToast from './PlanToast.vue'
import RoutineForm from '../routines/RoutineForm.vue'
import RoutineList from '../routines/RoutineList.vue'
import { routinesApi, type Routine } from '../../api/routines'
import { createCalendarDrag, provideCalendarDrag } from '../../composables/useCalendarDrag'
import { usePlanEdits } from '../../composables/usePlanEdits'
import { replanMessage } from '../../lib/dragPlan'
import { dayOff } from '../../lib/allDay'
import { dayItems, hourRange, isTentative, type CalendarItem } from '../../lib/planCalendar'
import { weekNumber } from '../../lib/load'
import { addDays, formatMinutes, formatTime, todayIn } from '../../lib/time'
import { currentUser } from '../../session'
import { selectionQuery } from '../../composables/useDaySelection'
import { useLive } from '../../lib/live'

/**
 * Today's week mode (design: Week; D · Today only), at /today?view=week&start=: the working days side by side on the
 * shared calendar, each with its load against the time available, then the week's totals, recurring budgets and your
 * routines (monthly or weekly work with a due day, with how each cycle went; a manager's arrive through Needs attention).
 * Clicking anything (a block, a meeting, a constant) opens its panel on that day in day mode. Dragging moves it: a
 * task to any time on any day (pinned there), a constant within its day; the bottom edge resizes (composables/
 * usePlanEdits, with Undo). "Replan week" places the week's unpinned work afresh and says what it did.
 * Each day's header lists its all-day events as small chips (AllDayEvents); one that blocks the day says so in the line.
 * TodayView fills #toggle (Day/Week) and #attention (the strip).
 */
const emit = defineEmits<{ changed: [] }>()
defineExpose({ reload: () => load() })
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const zone = computed(() => currentUser.value?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone)
const start = computed(() => (typeof route.query.start === 'string' ? route.query.start : todayIn(zone.value)))
const week = ref<WeekView | null>(null)
const summary = ref<{ kept: number; due: number; pastWindowTaskIds: string[] } | null>(null)
const routines = ref<Routine[]>([])
const addingRoutine = ref(false)
const failed = ref(false)
const replanning = ref(false)
const rtl = computed(() => directionOf(locale.value) === 'rtl')
const fmt = (m: number) => formatMinutes(m, locale.value)

async function load() {
  try {
    const [w, s, r] = await Promise.all([planApi.week(start.value), memberApi.commitmentSummary(start.value).catch(() => null), routinesApi.mine().catch(() => null)])
    week.value = w
    summary.value = s
    if (r) routines.value = r
    failed.value = false
  } catch {
    failed.value = true
  }
}
watch(start, load, { immediate: true })
useLive(['plan'], load, { person: () => currentUser.value?.id })

async function reload() {
  await load()
  emit('changed')
}
const edits = usePlanEdits({ reload, timeZone: () => week.value?.timeZone ?? zone.value, dateOf: (dayStart) => week.value?.days.find((d) => d.dayStart === dayStart)?.date ?? start.value })
provideCalendarDrag(createCalendarDrag({ check: edits.check, sameDay: edits.sameDay, limits: edits.limits, drop: edits.drop, blocked: edits.blocked }))

async function replan() {
  replanning.value = true
  try {
    const result = await planApi.replan({ date: week.value?.start })
    await reload()
    edits.show(result.replan ? replanMessage(result.replan, t) : t('week.replanNoChange'))
  } catch {
    edits.show(t('week.replanFailed'), [], true)
  } finally {
    replanning.value = false
  }
}

const today = computed(() => todayIn(zone.value))
// Working days, plus any other day with something on it.
const days = computed(() => (week.value?.days ?? []).filter((d) => d.summary.workingMinutes > 0 || d.events.length > 0 || d.blocks.length > 0))
const range = computed<[number, number]>(() => {
  const spans = days.value.flatMap((d) => [...d.workingHours, ...d.events.filter((e) => !e.allDay), ...d.blocks].map((s) => ({ start: shift(d, s.start), end: shift(d, s.end) })))
  return hourRange(days.value[0]?.dayStart ?? '', spans)
})
// Spans of every day measured from the first day's midnight, so one hour range fits all columns.
function shift(d: DayView, instant: string) {
  const first = days.value[0]
  return first ? new Date(Date.parse(instant) - (Date.parse(d.dayStart) - Date.parse(first.dayStart))).toISOString() : instant
}
const hourHeight = 48
const hours = computed(() => Array.from({ length: range.value[1] - range.value[0] + 1 }, (_, i) => range.value[0] + i))

// Short tasks back to back are one "N tasks" block (as on Day); a click opens that day with them listed.
const items = (d: DayView) => groupBlocks(dayItems(d, { free: false })).items

const dayLabel = (date: string) => new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
const rangeLabel = computed(() => {
  const d = days.value
  if (!d.length) return ''
  const f = new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', timeZone: 'UTC' })
  return f.formatRange(new Date(`${d[0]!.date}T00:00:00Z`), new Date(`${d[d.length - 1]!.date}T00:00:00Z`))
})
// "This week · 29 Nov – 3 Dec" while today is in it, else "Week 50 · 6–10 Dec".
const heading = computed(() => {
  if (!week.value) return t('week.title')
  const all = week.value.days.map((d) => d.date)
  if (all.includes(today.value)) return rangeLabel.value ? t('week.thisWeekRange', { range: rangeLabel.value }) : t('week.thisWeek')
  const n = weekNumber(week.value.start)
  return rangeLabel.value ? t('week.numberRange', { n, range: rangeLabel.value }) : t('week.number', { n })
})

function load01(d: DayView) {
  return d.summary.availableMinutes > 0 ? d.summary.plannedMinutes / d.summary.availableMinutes : 0
}
function dayLine(d: DayView) {
  const off = dayOff(d)
  const out = d.events.find((e) => e.kind === 'leave' && !e.allDay)
  const parts = [t('week.ofAvailable', { planned: fmt(d.summary.plannedMinutes), available: fmt(d.summary.workingMinutes) })]
  if (off) parts.push(t('week.offAllDay', { title: off.title }))
  else if (out) parts.push(t('week.outFrom', { time: formatTime(out.start, d.timeZone, locale.value) }))
  else if (load01(d) >= 0.85) parts.push(t('week.tight'))
  return parts.join(' · ')
}

function blockSub(item: CalendarItem): string | null {
  const s = item.source
  if (s.type === 'event') return s.event.kind === 'meeting' ? t('week.fixed') : t('week.nothingPlanned')
  if (s.type !== 'block') return null
  const b = s.block
  if (b.recurring) return t('calendar.legend.recurring')
  if (b.partCount > 1) return t('calendar.part', { part: b.part, count: b.partCount })
  if (b.task?.horizon === 'whenThereIsRoom') return t('week.whenThereIsRoom')
  if (b.blockType === 'deadline') return null
  return t('week.flexible', { duration: fmt((Date.parse(b.end) - Date.parse(b.start)) / 60_000) })
}
const pastWindow = (item: CalendarItem) => item.source.type === 'block' && !!item.source.block.task && !!summary.value?.pastWindowTaskIds.includes(item.source.block.task.id)
function itemTitle(item: CalendarItem) {
  const s = item.source
  if (s.type === 'event') return s.event.title
  if (s.type === 'block') return s.block.task?.title ?? s.block.recurring?.title ?? t('calendar.focus')
  if (s.type === 'constant') return s.constant.name ? t('calendar.constant', { name: s.constant.name }) : t('calendar.constantUnnamed')
  if (s.type === 'group') return blockGroupLabel(s.blocks, (n) => t('person.group.count', { n }, n))
  return ''
}

function open(d: DayView, item: CalendarItem) {
  void router.push({ name: 'today', query: { date: d.date, ...selectionQuery(item) } })
}

const totals = computed(() => {
  const d = week.value?.days ?? []
  const sum = (f: (x: DayView) => number) => d.reduce((a, x) => a + f(x), 0)
  return {
    planned: sum((x) => x.summary.plannedMinutes),
    available: sum((x) => x.summary.availableMinutes),
    switches: sum((x) => x.summary.switchCount),
    switchMinutes: sum((x) => x.summary.switchMinutes),
  }
})
const budgets = computed(() => {
  const seen = new Map<string, { title: string; planned: number; min: number; max: number }>()
  for (const b of (week.value?.days ?? []).flatMap((d) => d.blocks)) {
    if (b.recurring && !seen.has(b.recurring.id)) seen.set(b.recurring.id, { title: b.recurring.title, planned: b.recurring.plannedMinutes, min: b.recurring.minMinutes, max: b.recurring.maxMinutes })
  }
  return [...seen.values()]
})
</script>

<template>
  <div class="top">
    <DateHeading class="h1" :text="heading" :value="week?.start ?? start" @pick="(d) => router.replace({ query: { ...route.query, view: 'week', start: d } })" />
    <LiveDot />
    <div class="chips">
      <RouterLink class="btn sm" :to="{ query: { view: 'week', start: addDays(week?.start ?? start, -7) } }" :aria-label="t('week.previous')">{{ rtl ? '›' : '‹' }}</RouterLink>
      <RouterLink class="btn sm" :to="{ query: { view: 'week', start: addDays(week?.start ?? start, 7) } }" :aria-label="t('week.next')">{{ rtl ? '‹' : '›' }}</RouterLink>
    </div>
    <div class="spacer"></div>
    <button class="btn" type="button" :disabled="replanning" @click="replan">{{ t('week.replan') }}</button>
    <slot name="toggle" />
  </div>

  <slot name="attention" />

  <p v-if="failed" class="card error" role="alert">{{ t('week.failed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <template v-else-if="week">
    <section class="card scroll" :aria-label="t('week.label')">
      <div class="wk" :style="{ gridTemplateColumns: `48px repeat(${days.length}, minmax(150px, 1fr))` }">
        <div></div>
        <div v-for="d in days" :key="`h${d.date}`" class="dh" :class="{ today: d.date === today }">
          <span class="d">{{ d.date === today ? t('week.today', { day: dayLabel(d.date) }) : dayLabel(d.date) }}</span>
          <div class="bar" role="img" :aria-label="dayLine(d)"><span :class="{ tight: load01(d) >= 0.85 }" :style="{ inlineSize: `${Math.min(100, Math.round(load01(d) * 100))}%` }"></span></div>
          <span class="s">{{ dayLine(d) }}</span>
          <AllDayEvents :day="d" compact @changed="reload" />
        </div>
        <div class="hrs" :style="{ blockSize: `${(range[1] - range[0]) * hourHeight}px` }">
          <div v-for="h in hours" :key="h" class="hl" :style="{ insetBlockStart: `${(h - range[0]) * hourHeight}px` }">{{ h }}:00</div>
        </div>
        <div v-for="d in days" :key="d.date" class="col" :class="{ today: d.date === today }">
          <DayCalendar :day-start="d.dayStart" :time-zone="d.timeZone" :items="items(d)" :now="d.date === today ? new Date().toISOString() : null" :hour-height="hourHeight"
            :range="range" compact :legend="false" selectable editable :label="dayLabel(d.date)" @select="open(d, $event)">
            <template #block="{ item, oneline }">
              <span class="t">{{ itemTitle(item) }}</span>
              <span v-if="pastWindow(item)" class="s"><span class="chip warn mini">{{ t('week.pastWindow') }}</span></span>
              <span v-else-if="isTentative(item)" class="s"><span class="chip waiting mini">{{ t('calendar.waitingForYou') }}</span></span>
              <span v-else-if="!oneline && blockSub(item)" class="s">{{ blockSub(item) }}</span>
            </template>
          </DayCalendar>
        </div>
      </div>
    </section>
    <div class="cards">
      <div class="card">
        <p class="ch">{{ t('week.thisWeek') }}</p>
        <div class="kv"><span class="muted">{{ t('week.planned') }}</span><span>{{ t('week.plannedOf', { planned: fmt(totals.planned), available: fmt(totals.available) }) }}</span></div>
        <div v-if="summary && summary.due > 0" class="kv"><span class="muted">{{ t('week.commitmentsKept') }}</span><span>{{ t('week.keptOf', { kept: summary.kept, due: summary.due }) }}</span></div>
        <div class="kv"><span class="muted">{{ t('today.contextSwitches') }}</span><span>{{ t('today.switchesValue', { count: totals.switches, duration: fmt(totals.switchMinutes) }) }}</span></div>
      </div>
      <div v-if="budgets.length" class="card">
        <p class="ch">{{ t('week.recurringBudgets') }}</p>
        <div v-for="b in budgets" :key="b.title" class="kv"><span class="muted">{{ b.title }}</span><span>{{ t('week.budget', { planned: fmt(b.planned), min: fmt(b.min), max: fmt(b.max) }) }}</span></div>
      </div>
      <div class="card" :aria-label="t('routines.title')">
        <p class="ch">{{ t('routines.title') }}</p>
        <RoutineList v-if="routines.length" :routines="routines" @changed="reload" />
        <p v-else class="s">{{ t('routines.mineHint') }}</p>
        <RoutineForm v-if="addingRoutine" class="add-routine" @saved="reload" @close="addingRoutine = false" />
        <button v-else class="btn sm add-routine" type="button" @click="addingRoutine = true">{{ t('routines.add') }}</button>
      </div>
    </div>
  </template>
  <p v-else class="muted">{{ t('common.loading') }}</p>
  <PlanToast :toast="edits.toast.value" @close="edits.dismiss" />
</template>

<style scoped>
.add-routine { margin-block-start: 12px; }
.scroll { position: relative; overflow-x: auto; padding: 20px 16px; }
.wk { display: grid; column-gap: 8px; min-inline-size: 820px; }
.dh { padding: 0 4px 12px; display: flex; flex-direction: column; gap: 6px; min-inline-size: 0; }
.dh .d { font-weight: 600; }
.dh.today .d { color: var(--link); }
.bar { block-size: 6px; border-radius: 3px; background: var(--line-soft); overflow: hidden; }
.bar span { display: block; block-size: 100%; background: var(--muted); border-radius: 3px; }
.bar span.tight { background: var(--risk); }
.hrs { position: relative; }
.hrs .hl { inset-inline-start: auto; inset-inline-end: 4px; inline-size: auto; margin-block-start: -8px; }
.col { position: relative; border-inline-start: 1px solid var(--grid); }
.col.today { background: color-mix(in srgb, var(--accent-soft) 50%, var(--surface)); }
.col :deep(.cal) { margin-block: 0; }
.chip.mini { block-size: 18px; padding-inline: 6px; font-size: 11px; }
.cards { display: flex; flex-wrap: wrap; gap: 16px; margin-block-start: 16px; }
.cards .card { flex: 1 1 260px; }
.cards .kv + .kv, .cards .kv { border-block-start: 1px solid var(--line-soft); }
</style>
