<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { directionOf } from '../../i18n'
import { teamApi, type PersonPlan } from '../../api/team'
import type { Block, DayView, WorkState } from '../../api/plan'
import DayCalendar from '../DayCalendar.vue'
import DateHeading from '../DateHeading.vue'
import Icon from '../Icon.vue'
import { shownTitle } from '../../lib/privateTitle'
import { dayItems, dueChip, hourRange, isTentative, lateTaskIds, type CalendarItem } from '../../lib/planCalendar'
import { blockGroupLabel, groupBlocks, titleLines } from '../../lib/managerCalendar'
import { filterKindOf, type WeekFilterKind } from '../../lib/personWeekFilter'
import { weekNumber } from '../../lib/load'
import { addDays, formatMinutes, formatTime, todayIn } from '../../lib/time'

/**
 * Person screen: their plan drawn like their own Today and Week (design: Week, Main), from GET /api/people/{id}/plan.
 * Day and Week share the URL (?view=day&date= or ?start=). Their tasks show as they see them, with due, "waiting for
 * {name}" and past-window chips, coloured by state (done, started, not started) with a legend; done work keeps its title
 * and a check. Meetings show their title; private work and meetings from a private calendar are "Personal · busy"; busy
 * constants and work that is gone are untitled busy time, leave has no reason, and constants are room under each day,
 * never at a time. Short tasks back to back, of one state, are one "N tasks" block. Clicking a task or a group emits it
 * for the side panel; there is no drag or Start/Done here: those are the person's.
 * With viewZone (yours, when it isn't theirs) times read on your clock, their clock beside it; their days stay their
 * days. The hours outside their working hours are striped: you can't reach them then.
 */
const props = defineProps<{ userId: string; personName: string; timeZone: string; viewZone?: string | null; hidden: WeekFilterKind[]; selectedKey: string | null }>()
const emit = defineEmits<{ task: [block: Block, key: string]; group: [blocks: Block[], key: string]; loaded: [plan: PersonPlan] }>()
defineExpose({ reload: () => load() })
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const rtl = computed(() => directionOf(locale.value) === 'rtl')
// Chips are narrow: "waiting for Brendon", not the full name.
const firstName = computed(() => props.personName.split(' ')[0] ?? props.personName)

// The clock times are read on: yours, or theirs (their own Today).
const shown = computed(() => props.viewZone ?? props.timeZone)
const dual = computed(() => shown.value !== props.timeZone)

const view = computed<'day' | 'week'>(() => (route.query.view === 'day' ? 'day' : 'week'))
const today = computed(() => todayIn(props.timeZone))
const date = computed(() => (typeof route.query.date === 'string' ? route.query.date : today.value))
const start = computed(() => (view.value === 'day' ? date.value : typeof route.query.start === 'string' ? route.query.start : undefined))

const plan = ref<PersonPlan | null>(null)
const failed = ref(false)
async function load() {
  try {
    plan.value = await teamApi.plan(props.userId, start.value)
    failed.value = false
    emit('loaded', plan.value)
  } catch {
    failed.value = true
  }
}
watch(() => [props.userId, start.value], load, { immediate: true })

const go = (query: Record<string, string | undefined>) => void router.replace({ query: { ...route.query, ...query } })
const setView = (v: 'day' | 'week') => go(v === 'day' ? { view: 'day', date: plan.value?.week.days.some((d) => d.date === today.value) ? today.value : plan.value?.week.start, start: undefined } : { view: undefined, date: undefined, start: plan.value?.week.start })
const step = (n: number) => (view.value === 'day' ? go({ date: addDays(date.value, n) }) : go({ start: addDays(plan.value?.week.start ?? today.value, 7 * n) }))
const jump = (d: string) => (view.value === 'day' ? go({ date: d || undefined }) : go({ start: d || undefined }))
const onCurrent = computed(() => (view.value === 'day' ? date.value === today.value : !!plan.value?.week.days.some((d) => d.date === today.value)))
const toCurrent = () => (view.value === 'day' ? go({ date: undefined }) : go({ start: undefined }))

// Working days, plus any day with something on it; in day mode, that day.
const days = computed(() => {
  const all = plan.value?.week.days ?? []
  if (view.value === 'day') return all.filter((d) => d.date === date.value)
  return all.filter((d) => d.summary.workingMinutes > 0 || d.events.length > 0 || d.blocks.length > 0)
})

const fmt = (m: number) => formatMinutes(m, locale.value)
const dayLabel = (d: string) => new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', timeZone: 'UTC' }).format(new Date(`${d}T00:00:00Z`))
const longDate = (d: string) => new Intl.DateTimeFormat(locale.value, { weekday: 'long', day: 'numeric', month: 'long', timeZone: 'UTC' }).format(new Date(`${d}T00:00:00Z`))
const heading = computed(() => {
  if (!plan.value) return ''
  if (view.value === 'day') return date.value === today.value ? t('person.plan.today', { date: longDate(date.value) }) : longDate(date.value)
  const d = days.value
  const f = new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', timeZone: 'UTC' })
  const range = d.length ? f.formatRange(new Date(`${d[0]!.date}T00:00:00Z`), new Date(`${d[d.length - 1]!.date}T00:00:00Z`)) : ''
  return onCurrent.value ? t('week.thisWeekRange', { range }) : t('week.numberRange', { n: weekNumber(plan.value.week.start), range })
})

const fromYou = (b: Block) => !!b.task && !!plan.value?.fromYou.includes(b.task.id)
const pastWindow = (b: Block) => !!b.task && !!plan.value?.pastWindow.includes(b.task.id)

/** What the filter calls each item: work you gave, their other tasks, busy, free or off. */
function kindOf(item: CalendarItem): WeekFilterKind | null {
  const s = item.source
  if (s.type === 'block') return filterKindOf({ kind: 'task', fromYou: fromYou(s.block) })
  if (s.type === 'event') return s.event.kind === 'meeting' ? 'busy' : 'off'
  if (s.type === 'free') return 'free'
  return null
}

const groups = new Map<string, Block[]>()
function items(d: DayView): CalendarItem[] {
  const shown = dayItems(d, { free: view.value === 'day' }).filter((i) => { const k = kindOf(i); return !k || !props.hidden.includes(k) })
  const grouped = groupBlocks(shown, { done: true })
  for (const [k, v] of grouped.groups) groups.set(`${d.date}|${k}`, v)
  return grouped.items.map((i) => (i.key.startsWith('g:') ? { ...i, key: `${d.date}|${i.key}` } : i))
}
const group = (key: string) => groups.get(key) ?? null
const tasksCount = (n: number) => t('person.group.count', { n }, n)

// One hour range for every column, so the days line up.
const range = computed<[number, number]>(() => {
  const first = days.value[0]
  if (!first) return [8, 18]
  const shift = (d: DayView, iso: string) => new Date(Date.parse(iso) - (Date.parse(d.dayStart) - Date.parse(first.dayStart))).toISOString()
  return hourRange(first.dayStart, days.value.flatMap((d) => [...d.workingHours, ...d.events.filter((e) => !e.allDay), ...d.blocks].map((s) => ({ start: shift(d, s.start), end: shift(d, s.end) }))))
})
const hourHeight = computed(() => (view.value === 'day' ? 64 : 48))
const hours = computed(() => Array.from({ length: range.value[1] - range.value[0] + 1 }, (_, i) => range.value[0] + i))
/** Hour h of their day on a clock: "10:00" on yours for their 9:00 in Malta; "14:30" for 9:00 in India. */
const hourLabel = (h: number, zone: string) => {
  const first = days.value[0]
  return first ? formatTime(new Date(Date.parse(first.dayStart) + h * 3_600_000), zone, locale.value).replace(/^0(\d)/, '$1') : `${h}:00`
}

const load01 = (d: DayView) => (d.summary.availableMinutes > 0 ? d.summary.plannedMinutes / d.summary.availableMinutes : 0)
function dayLine(d: DayView) {
  const out = d.events.find((e) => e.kind !== 'meeting')
  const parts = [t('week.ofAvailable', { planned: fmt(d.summary.plannedMinutes), available: fmt(d.summary.workingMinutes) })]
  if (out?.allDay) parts.push(t('person.week.off'))
  else if (out) parts.push(t('week.outFrom', { time: formatTime(out.start, shown.value, locale.value) }))
  else if (load01(d) >= 0.85) parts.push(t('week.tight'))
  return parts.join(' · ')
}
const rooms = (d: DayView) => plan.value?.rooms[d.date] ?? []

function title(item: CalendarItem): string {
  const g = group(item.key)
  if (g) return blockGroupLabel(g, tasksCount)
  const s = item.source
  if (s.type === 'block') return s.block.task?.title ?? s.block.recurring?.title ?? t('calendar.focus')
  if (s.type === 'event') return s.event.kind !== 'meeting' ? t('person.week.off') : s.event.title ? shownTitle(s.event.title, t) : t('person.week.busy')
  if (s.type === 'free') return t('calendar.free', { duration: fmt((Date.parse(item.end) - Date.parse(item.start)) / 60_000) })
  return ''
}
function chips(item: CalendarItem): { label: string; cls: string }[] {
  const g = group(item.key)
  if (g) {
    const waiting = g.filter((b) => b.task?.waiting).length
    return waiting ? [{ label: t('person.plan.waitingCount', { n: waiting, name: firstName.value }), cls: 'waiting' }] : []
  }
  if (item.source.type !== 'block') return []
  const b = item.source.block
  const out: { label: string; cls: string }[] = []
  if (pastWindow(b)) out.push({ label: t('week.pastWindow'), cls: 'warn' })
  if (isTentative(item)) out.push({ label: t('person.plan.waitingFor', { name: firstName.value }), cls: 'waiting' })
  const due = dueChip(b, item.start, new Date(), shown.value, locale.value, late.value)
  if (due) out.push({ label: t(`calendar.${due.kind}`, { time: due.time }), cls: due.kind === 'due' ? 'due' : `due ${due.kind}` })
  return out
}
/** Their tasks the plan finishes past the target: "late". */
const late = computed(() => lateTaskIds(plan.value?.week.report.atRisk))
function sub(item: CalendarItem): string | null {
  if (item.source.type !== 'block' || group(item.key)) return null
  const b = item.source.block
  if (b.recurring) return t('calendar.legend.recurring')
  // Past time is what happened, not how it may move.
  if (Date.parse(b.end) <= Date.now()) return null
  if (b.task?.horizon === 'whenThereIsRoom') return t('week.whenThereIsRoom')
  return b.blockType === 'deadline' ? null : t('week.flexible', { duration: fmt((Date.parse(b.end) - Date.parse(b.start)) / 60_000) })
}
/** Lines for the title once the chip row and the subtitle (shown only when a line is left for it) are counted. */
function lines(item: CalendarItem, height: number) {
  const all = titleLines(height)
  const chipRow = chips(item).length ? 1 : 0
  return Math.max(1, all - chipRow - (showSub(item, height) ? 1 : 0))
}
const showSub = (item: CalendarItem, height: number) => !!sub(item) && titleLines(height) - (chips(item).length ? 1 : 0) >= 3
/** How far along a block's task is (a group's blocks share one state); null for anything else. */
const stateOf = (item: CalendarItem): WorkState | null =>
  (group(item.key)?.[0]?.state ?? (item.source.type === 'block' ? item.source.block.state : null)) ?? null
const states: WorkState[] = ['done', 'started', 'notStarted']
const mine = (item: CalendarItem) => (group(item.key)?.some(fromYou) ?? (item.source.type === 'block' && fromYou(item.source.block)))

function select(item: CalendarItem) {
  const g = group(item.key)
  if (g) emit('group', g, item.key)
  else if (item.source.type === 'block' && item.source.block.task) emit('task', item.source.block, item.key)
}
</script>

<template>
  <section class="card pp" :aria-label="t('person.week.label', { name: personName })">
    <div class="pp-top">
      <DateHeading class="pp-h" :level="2" :text="heading" :value="view === 'day' ? date : (plan?.week.start ?? '')" @pick="jump" />
      <div class="chips">
        <button class="btn sm" type="button" :aria-label="t(view === 'day' ? 'person.plan.previousDay' : 'team.prevWeek')" @click="step(-1)">{{ rtl ? '›' : '‹' }}</button>
        <button class="btn sm" type="button" :aria-label="t(view === 'day' ? 'person.plan.nextDay' : 'team.nextWeek')" @click="step(1)">{{ rtl ? '‹' : '›' }}</button>
        <button v-if="!onCurrent" class="btn sm" type="button" @click="toCurrent">{{ t(view === 'day' ? 'person.plan.backToToday' : 'person.plan.backToThisWeek') }}</button>
      </div>
      <div class="spacer"></div>
      <div class="seg" role="group" :aria-label="t('person.plan.viewLabel')">
        <button type="button" :class="{ on: view === 'day' }" :aria-pressed="view === 'day'" @click="setView('day')">{{ t('person.plan.day') }}</button>
        <button type="button" :class="{ on: view === 'week' }" :aria-pressed="view === 'week'" @click="setView('week')">{{ t('person.plan.week') }}</button>
      </div>
    </div>
    <p class="s pp-note">{{ t('person.plan.asYouSee', { name: personName }) }} {{ t(dual ? 'person.plan.yourClock' : 'person.plan.theirClock', { name: firstName }) }}</p>
    <slot name="filter" />
    <div class="pp-legend" role="list" :aria-label="t('person.plan.stateLabel')">
      <span v-for="s in states" :key="s" role="listitem"><span class="sq" :class="`st-${s}`"></span>{{ t(`person.plan.state.${s}`) }}</span>
    </div>

    <p v-if="failed" class="error" role="alert">{{ t('person.error') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!plan" class="muted">{{ t('common.loading') }}</p>
    <div v-else class="pp-scroll">
      <div class="pp-grid" :class="view" :style="{ gridTemplateColumns: `${dual ? 112 : 48}px repeat(${days.length}, minmax(${view === 'day' ? 280 : 150}px, 1fr))` }">
        <div class="zh">
          <template v-if="dual"><span>{{ t('person.plan.you') }}</span><span class="z2">{{ firstName }}</span></template>
        </div>
        <div v-for="d in days" :key="`h${d.date}`" class="dh" :class="{ today: d.date === today }">
          <span class="d">{{ d.date === today ? t('week.today', { day: dayLabel(d.date) }) : dayLabel(d.date) }}</span>
          <div class="bar" role="img" :aria-label="dayLine(d)"><span :class="{ tight: load01(d) >= 0.85 }" :style="{ inlineSize: `${Math.min(100, Math.round(load01(d) * 100))}%` }"></span></div>
          <span class="s">{{ dayLine(d) }}</span>
          <span v-for="(c, i) in rooms(d)" :key="i" class="room">{{ c.name ? t('person.week.constantNamed', { name: c.name, minutes: fmt(c.minutes) }) : t('person.week.constant', { minutes: fmt(c.minutes) }) }}</span>
        </div>
        <div class="hrs" :style="{ blockSize: `${(range[1] - range[0]) * hourHeight}px` }">
          <div v-for="h in hours" :key="h" class="hl" :style="{ insetBlockStart: `${(h - range[0]) * hourHeight}px` }">
            <span>{{ hourLabel(h, shown) }}</span><span v-if="dual" class="z2">{{ hourLabel(h, timeZone) }}</span>
          </div>
        </div>
        <div v-for="d in days" :key="d.date" class="col" :class="{ today: d.date === today }">
          <DayCalendar :day-start="d.dayStart" :time-zone="shown" shade-off-hours :items="items(d)" :now="d.date === today ? new Date().toISOString() : null" :hour-height="hourHeight"
            :range="range" compact :legend="false" selectable :selected-key="selectedKey" :working-hours="d.workingHours" :label="dayLabel(d.date)" @select="select">
            <template #block="{ item, height, oneline }">
              <span class="pp-b" :class="[stateOf(item) && `st-${stateOf(item)}`, { mine: mine(item), grp: !!group(item.key) }]" :title="title(item)">
                <span class="t pp-clamp" dir="auto" :style="{ '-webkit-line-clamp': oneline ? 1 : lines(item, height) }"><template v-if="stateOf(item) === 'done'"><Icon name="check" class="done-ic" :stroke="2.4" /><span class="sr-only">{{ t('calendar.doneLabel') }} </span></template>{{ title(item) }}</span>
                <span v-if="chips(item).length && !oneline" class="pp-chips"><span v-for="c in chips(item)" :key="c.label" class="chip mini" :class="c.cls">{{ c.label }}</span></span>
                <span v-if="!oneline && showSub(item, height)" class="s pp-sub">{{ sub(item) }}</span>
              </span>
            </template>
          </DayCalendar>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.pp { padding: 20px 16px; min-inline-size: 0; }
.pp-top { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; }
.pp-h { font-size: 20px; letter-spacing: -0.01em; }
.spacer { flex: 1 1 0; }
.pp-note { margin: 6px 0 10px; color: var(--faint); }
.pp-scroll { position: relative; overflow-x: auto; margin-block-start: 12px; }
.pp-grid { display: grid; column-gap: 8px; }
.pp-grid.week { min-inline-size: 820px; }
.dh { padding: 0 4px 12px; display: flex; flex-direction: column; gap: 6px; min-inline-size: 0; }
.dh .d { font-weight: 600; }
.dh.today .d { color: var(--link); }
.bar { block-size: 6px; border-radius: 3px; background: var(--line-soft); overflow: hidden; }
.bar span { display: block; block-size: 100%; background: var(--muted); border-radius: 3px; }
.bar span.tight { background: var(--risk); }
.room { align-self: flex-start; font-size: 11.5px; padding: 2px 6px; border-radius: 6px; background: var(--constant-bg); border: 1px dashed var(--constant-line); color: var(--constant-ink); }
.hrs { position: relative; }
.hrs .hl { inset-inline-start: auto; inset-inline-end: 4px; inline-size: auto; margin-block-start: -8px; display: flex; gap: 8px; }
.hrs .hl span { min-inline-size: 38px; text-align: end; }
/* Their clock beside yours: quieter, so yours reads first. */
.z2 { color: var(--faint); font-style: italic; }
.hrs .hl .z2 { font-size: 11px; }
.zh { display: flex; align-items: flex-end; justify-content: flex-end; gap: 8px; padding: 0 4px 12px; font-size: 11px; font-weight: 600; color: var(--muted); }
.zh span { min-inline-size: 38px; text-align: end; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.zh .z2 { max-inline-size: 58px; }
.col { position: relative; border-inline-start: 1px solid var(--grid); }
.col.today { background: color-mix(in srgb, var(--accent-soft) 50%, var(--surface)); }
.col :deep(.cal) { margin-block: 0; }
.pp-b { display: flex; flex-direction: column; gap: 2px; min-inline-size: 0; }
.pp-clamp { display: -webkit-box; -webkit-box-orient: vertical; overflow: hidden; overflow-wrap: anywhere; }
.pp-chips { display: flex; flex-wrap: wrap; gap: 4px; }
.chip.mini { block-size: 18px; padding-inline: 6px; font-size: 11px; max-inline-size: 100%; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; display: inline-block; line-height: 18px; }
.pp-chips { min-inline-size: 0; overflow: hidden; }
.pp-sub { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.pp-legend { display: flex; flex-wrap: wrap; gap: 6px 14px; margin-block-start: 10px; font-size: 12px; color: var(--muted); }
.sq.st-done { background: var(--state-done-bg); border: 1px solid var(--focus-line); }
.sq.st-started { background: var(--state-started-bg); border: 1px solid var(--focus-line); }
.sq.st-notStarted { background: var(--state-not-started-bg); border: 1px solid var(--focus-line); }
/* Their work by how far along it is: the fill is the state, the border still the type (deadline or focus). */
.col :deep(.blk:has(.pp-b.st-notStarted)) { background: var(--state-not-started-bg); }
.col :deep(.blk:has(.pp-b.st-started)) { background: var(--state-started-bg); }
.col :deep(.blk:has(.pp-b.st-done)) { background: var(--state-done-bg); }
.col :deep(.blk.done) { border-color: var(--focus-line); }
.col :deep(.blk.deadline.done) { border-color: var(--deadline-line); border-width: 2px; }
.col :deep(.blk.deadline.done.oneline) { border-width: 1px; border-inline-start-width: 3px; }
/* Work you gave them: the block's start edge; a group of short tasks: stacked edges. */
.col :deep(.blk:has(.pp-b.mine)) { border-inline-start: 4px solid var(--accent); }
.col :deep(.blk:has(.pp-b.grp)) { box-shadow: 3px 3px 0 -1px var(--surface), 3px 3px 0 0 var(--line-2); }
</style>
