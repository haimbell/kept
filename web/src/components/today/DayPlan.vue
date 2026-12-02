<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { directionOf } from '../../i18n'
import { memberApi, type TaskPanel as Panel } from '../../api/member'
import DayCalendar from '../DayCalendar.vue'
import DateHeading from '../DateHeading.vue'
import TaskGroupList from '../TaskGroupList.vue'
import { groupBlocks } from '../../lib/managerCalendar'
import type { Block } from '../../api/plan'
import Icon from '../Icon.vue'
import AddTask from '../member/AddTask.vue'
import DayAgenda from '../member/DayAgenda.vue'
import MoveDialog from '../member/MoveDialog.vue'
import TaskPanel from '../member/TaskPanel.vue'
import AllDayEvents from './AllDayEvents.vue'
import SchedulePanel from './SchedulePanel.vue'
import PlanToast from './PlanToast.vue'
import TimeEdit from './TimeEdit.vue'
import IncomingFeed from './IncomingFeed.vue'
import TodayMore from './TodayMore.vue'
import SourcesHint from './SourcesHint.vue'
import SourcesStatus from './SourcesStatus.vue'
import SetupNudge from '../setup/SetupNudge.vue'
import { currentUser } from '../../session'
import { useDay } from '../../composables/useDay'
import { useDaySelection } from '../../composables/useDaySelection'
import { createCalendarDrag, provideCalendarDrag } from '../../composables/useCalendarDrag'
import { usePlanEdits } from '../../composables/usePlanEdits'
import { useIncoming } from '../../composables/useIncoming'
import type { IncomingItem } from '../../api/incoming'
import type { FeedbackKind } from '../../lib/incoming'
import { visibleSources } from '../../lib/connections'
import { dayItems, type CalendarItem } from '../../lib/planCalendar'
import { canSpeak, daySpeech, speak } from '../../lib/readAloud'
import { addDays, formatDay, formatMinutes, formatTime, minutesFrom } from '../../lib/time'

/**
 * Today's day mode (design: Main; D · Today only). The day is a calendar, never a list; at phone width the same items
 * become an agenda (design: Mobile). Clicking a block opens its panel (design: Block) in place of the side cards;
 * ?task= keeps it linkable, so the week mode can open a task here. Everything else on the day opens SchedulePanel
 * the same way (?item=): a constant (Skip today, Edit), a free slot (Add something here, prefilled), a meeting. Work arrives from connectors: the Incoming card
 * shows each source's state in its header and what came in today and what intake did; Add is only a small fallback.
 * The header keeps the date, Add and Day/Week; Actual time, Read aloud and Ask your chatbot sit in its More menu.
 * The day is editable: drag a block or your own constant to move it, its bottom edge to resize it, or use the time
 * fields in its panel (TimeEdit); each change replans, and its toast offers Undo (composables/usePlanEdits).
 * All-day events sit above the hour grid as chips (AllDayEvents): each says whether it blocks the day and can be changed.
 * TodayView puts the Day/Week switch in the #toggle slot and the "need you" strip in #attention.
 */
const emit = defineEmits<{ changed: [] }>()
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const { date, day, failed, load, now, isToday } = useDay()

const items = computed(() => (day.value ? dayItems(day.value) : []))
// Short tasks back to back are one "N tasks" block on the calendar (as on the Person screen); a click lists them here.
const grouped = computed(() => groupBlocks(items.value))
const openGroup = computed(() => {
  const key = typeof route.query.item === 'string' && route.query.item.startsWith('g:') ? route.query.item : null
  return key ? grouped.value.groups.get(key) ?? null : null
})
/** On the calendar, a task inside a group lights its group. */
const calendarKey = computed(() => {
  if (openGroup.value) return route.query.item as string
  const id = selectedTask.value
  if (!id) return selectedKey.value
  for (const [key, blocks] of grouped.value.groups) if (blocks.some((b) => b.task?.id === id)) return key
  return selectedKey.value
})
/** The group in the side panel: the one clicked, or the one holding the open task (its card unfolds under its row). */
const shownGroup = computed(() => {
  const key = calendarKey.value
  return key?.startsWith('g:') ? { key, blocks: grouped.value.groups.get(key)! } : null
})
function pickInGroup(block: Block) {
  // Its row again folds the card back into the list.
  if (block.task && block.task.id === selectedTask.value) return backToGroup()
  const item = items.value.find((i) => i.source.type === 'block' && i.source.block === block)
  if (item) select(item)
}
function backToGroup() {
  const key = shownGroup.value?.key
  if (!key) return closePanel()
  const { task: _task, ...rest } = route.query
  void router.replace({ query: { ...rest, item: key } })
}
const fmt = (m: number) => formatMinutes(m, locale.value)
const rtl = computed(() => directionOf(locale.value) === 'rtl')

// ---- Panels: a task's (TaskPanel) or anything else's (SchedulePanel) ----
const { selectedTask, selectedItem, selectedKey, select, close: closePanel } = useDaySelection(items)
const panelRef = ref<InstanceType<typeof TaskPanel> | null>(null)

// A skipped constant leaves the day, so its undo lives here until the next skip or a reload of the page.
const skipped = ref<{ id: string; name: string } | null>(null)
async function onSkipped(constant: { id: string; name: string }) {
  skipped.value = constant
  closePanel()
  await refresh()
}
async function undoSkip() {
  const c = skipped.value
  if (!c) return
  skipped.value = null
  await memberApi.unskipConstant(c.id).catch(() => undefined)
  await refresh()
}

// ---- Changing the plan by hand: drag on the calendar, or the time fields in the panel ----
const edits = usePlanEdits({ reload: () => refresh(), timeZone: () => day.value?.timeZone ?? 'UTC', dateOf: () => date.value })
provideCalendarDrag(createCalendarDrag({ check: edits.check, sameDay: edits.sameDay, limits: edits.limits, drop: edits.drop, blocked: edits.blocked }))
const selectedOnCalendar = computed(() => items.value.find((i) => i.key === selectedKey.value) ?? null)
const sourceId = (i: CalendarItem) => (i.source.type === 'block' ? i.source.block.id : i.source.type === 'constant' ? i.source.constant.id : null)
async function saveTime(item: CalendarItem, start: string, end: string, scope: 'day' | 'everyDay') {
  if (!day.value) return
  await edits.save(item, day.value.dayStart, start, end, scope)
  // A task's panel is linked by the task. A constant's or recurring block's key has its start in it: follow it.
  if (item.source.type === 'block' && item.source.block.task) return
  const id = sourceId(item)
  const moved = items.value.find((i) => i.source.type === item.source.type && sourceId(i) === id)
  if (moved) select(moved)
}
async function unpinSelected(item: CalendarItem) {
  if (item.source.type === 'block') await edits.unpin(item.source.block, item.source.block.task?.title ?? item.source.block.recurring?.title ?? '')
}

// ---- Sources (a status in the Incoming card, or a one-time hint when there are none) and the Incoming feed ----
const incoming = useIncoming()
onMounted(incoming.load)
const nowDate = computed(() => (now.value ? new Date(now.value) : new Date()))
const sources = computed(() => visibleSources(incoming.status.value?.sources ?? []))
function openTask(id: string) {
  void router.replace({ query: { ...route.query, task: id } })
}
async function afterFeedback(result: Promise<unknown>) {
  if ((await result) !== 'failed') {
    await load()
    emit('changed')
  }
}
const onFeedback = (item: IncomingItem, kind: FeedbackKind) => afterFeedback(incoming.feedback(item, kind))
const onDone = (item: IncomingItem) => afterFeedback(incoming.confirmDone(item))
const onKeepOpen = (item: IncomingItem) => void incoming.keepOpen(item)

async function refresh() {
  await Promise.all([load(), incoming.load()])
  panelRef.value?.reload()
  emit('changed')
}
/** Reloads the day without telling the strip: for when the strip itself changed something. */
async function reload() {
  await Promise.all([load(), incoming.load()])
  panelRef.value?.reload()
}
defineExpose({ reload })

// ---- Now card: Done, Not done, Move ----
const nowItem = computed(() => day.value?.now ?? null)
const nowTask = computed(() => (nowItem.value?.kind === 'block' ? day.value?.blocks.find((b) => b.id === nowItem.value?.id)?.task ?? null : null))
const nowTitle = computed(() => {
  const n = nowItem.value
  if (!n) return null
  if (n.kind === 'free') return t('today.freeNow')
  if (n.kind === 'constant') return n.title ? t('calendar.constant', { name: n.title }) : t('calendar.constantUnnamed')
  return n.title
})
const busy = ref(false)
async function nowAction(action: (id: string) => Promise<unknown>) {
  if (!nowTask.value) return
  busy.value = true
  try {
    await action(nowTask.value.id)
    await refresh()
  } finally {
    busy.value = false
  }
}

// ---- Move ----
const moving = ref<Panel | null>(null)
async function moveNow() {
  if (nowTask.value) moving.value = await memberApi.panel(nowTask.value.id)
}
async function moved() {
  moving.value = null
  await refresh()
}

// ---- Add (from the header, or from a free slot with its time), and Read aloud (in the More menu) ----
const adding = ref(false)
const addSlot = ref<{ start: string; minutes: number; today: boolean } | null>(null)
function addInSlot(slot: { start: string; minutes: number }) {
  addSlot.value = { ...slot, today: isToday.value }
  adding.value = true
}
function closeAdd() {
  adding.value = false
  addSlot.value = null
}
async function added() {
  closeAdd()
  closePanel()
  await refresh()
}
function readAloud() {
  if (day.value) speak(daySpeech(day.value, t, locale.value, now.value), locale.value)
}
</script>

<template>
  <div class="top today-top">
    <DateHeading class="h1" :text="isToday ? t('today.heading', { date: formatDay(date, locale) }) : formatDay(date, locale)" :value="date" @pick="(d) => router.replace({ query: { ...route.query, date: d } })" />
    <div class="chips day-nav">
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, -1) } }" :aria-label="t('today.previousDay')">{{ rtl ? '›' : '‹' }}</RouterLink>
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, 1) } }" :aria-label="t('today.nextDay')">{{ rtl ? '‹' : '›' }}</RouterLink>
      <RouterLink v-if="!isToday" class="btn sm" :to="{ query: {} }" :aria-label="t('today.goToday')">{{ t('today.title') }}</RouterLink>
    </div>
    <div class="spacer"></div>
    <div class="actions">
      <button class="btn sm pri add" type="button" :aria-label="t('today.addLabel')" :title="t('today.addLabel')" @click="adding = true"><Icon name="plus" :stroke="2" /><span class="label">{{ t('today.add') }}</span></button>
      <TodayMore :actual="false" :date="typeof route.query.date === 'string' ? route.query.date : undefined" :can-read="canSpeak()" @read="readAloud" />
      <slot name="toggle" />
    </div>
  </div>

  <slot name="attention" />

  <SetupNudge :user="currentUser" />
  <SourcesHint v-if="incoming.status.value && !sources.length" />

  <p v-if="failed" class="card error" role="alert">{{ t('today.failed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <div v-else-if="day" class="layout">
    <section class="card primary cal-card" :aria-label="t('calendar.label')">
      <AllDayEvents :day="day" @changed="refresh" />
      <div class="wide">
        <DayCalendar :day-start="day.dayStart" :time-zone="day.timeZone" :items="grouped.items" :now="now" :working-hours="day.workingHours" selectable editable
          :selected-key="calendarKey" @select="select">
          <template #legend>
            <span class="legend-note">{{ t('today.shouldersHidden') }} · <RouterLink :to="{ name: 'today-actual', query: { date: route.query.date } }">{{ t('today.seeActual') }}</RouterLink></span>
          </template>
        </DayCalendar>
      </div>
      <div class="phone">
        <DayAgenda :items="items" :time-zone="day.timeZone" :now="now" :selected-key="selectedKey" @select="select" />
      </div>
    </section>

    <TaskGroupList v-if="shownGroup" class="group-panel" :blocks="shownGroup.blocks" :time-zone="day.timeZone" :hint="t('today.groupHint')" :selected-id="selectedTask"
      @pick="pickInGroup" @close="closePanel">
      <template v-if="selectedTask" #open>
        <TaskPanel ref="panelRef" embedded :task-id="selectedTask" :time-zone="day.timeZone" :now="now" @close="backToGroup" @changed="refresh" @move="moving = $event">
          <template v-if="selectedOnCalendar?.source.type === 'block'" #schedule>
            <TimeEdit :item="selectedOnCalendar" :day-start="day.dayStart" :now="now" @save="(s, e, scope) => saveTime(selectedOnCalendar!, s, e, scope)" @unpin="unpinSelected(selectedOnCalendar!)" />
          </template>
        </TaskPanel>
      </template>
    </TaskGroupList>
    <TaskPanel v-else-if="selectedTask" ref="panelRef" :task-id="selectedTask" :time-zone="day.timeZone" :now="now" @close="closePanel" @changed="refresh" @move="moving = $event">
      <template v-if="selectedOnCalendar?.source.type === 'block'" #schedule>
        <TimeEdit :item="selectedOnCalendar" :day-start="day.dayStart" :now="now" @save="(s, e, scope) => saveTime(selectedOnCalendar!, s, e, scope)" @unpin="unpinSelected(selectedOnCalendar!)" />
      </template>
    </TaskPanel>
    <SchedulePanel v-else-if="selectedItem" :key="selectedItem.key" :item="selectedItem" :time-zone="day.timeZone" :date="date" :is-today="isToday" :now="now"
      @close="closePanel" @add="addInSlot" @skipped="onSkipped">
      <template v-if="selectedItem.source.type === 'constant' || (selectedItem.source.type === 'block' && selectedItem.source.block.id)" #schedule>
        <TimeEdit :item="selectedItem" :day-start="day.dayStart" :now="now" @save="(s, e, scope) => saveTime(selectedItem!, s, e, scope)" @unpin="unpinSelected(selectedItem!)" />
      </template>
    </SchedulePanel>
    <aside v-else class="aside">
      <p v-if="skipped" class="card skipped" role="status">
        {{ isToday ? t('calendar.panel.skippedToday', { name: skipped.name }) : t('calendar.panel.skippedDay', { name: skipped.name }) }}
        <button class="link" type="button" @click="undoSkip">{{ t('calendar.panel.undo') }}</button>
      </p>
      <div v-if="nowItem && nowTitle" class="card">
        <p class="ch">{{ t('today.nowCard') }}</p>
        <div class="t now-title">{{ nowTitle }}</div>
        <div class="s now-until">
          {{ t('today.until', { time: formatTime(nowItem.end, day.timeZone, locale), left: fmt(minutesFrom(now ?? nowItem.start, nowItem.end)) }) }}
        </div>
        <div v-if="nowTask" class="chips now-actions">
          <button class="btn sm pri" type="button" :disabled="busy" @click="nowAction(memberApi.done)">{{ t('today.done') }}</button>
          <button class="btn sm" type="button" :disabled="busy" @click="nowAction(memberApi.notDone)">{{ t('today.notDone') }}</button>
          <button class="btn sm" type="button" :disabled="busy" @click="moveNow">{{ t('task.move') }}</button>
        </div>
      </div>
      <IncomingFeed :items="incoming.items.value" :time-zone="day.timeZone" :now="nowDate" :busy="incoming.busy.value" :effects="incoming.effects.value"
        @feedback="onFeedback" @done="onDone" @keep-open="onKeepOpen" @open="openTask">
        <template v-if="sources.length" #status><SourcesStatus :sources="sources" :now="nowDate" /></template>
      </IncomingFeed>
      <div class="card">
        <p class="ch">{{ t('today.summary') }}</p>
        <div class="kv"><span class="muted">{{ t('today.plannedTotal') }}</span><span>{{ fmt(day.summary.plannedMinutes) }}</span></div>
        <div class="kv"><span class="muted">{{ t('today.actualTotal') }}</span><span>{{ fmt(day.summary.actualMinutes) }}</span></div>
        <div class="kv"><span class="muted">{{ t('today.freeTotal') }}</span><span>{{ fmt(day.summary.freeMinutes) }}</span></div>
        <div v-if="day.summary.constantMinutes > 0" class="kv"><span class="muted">{{ t('today.constantsTotal') }}</span><span>{{ t('today.roomKept') }}</span></div>
      </div>
    </aside>
  </div>
  <p v-else class="muted">{{ t('common.loading') }}</p>

  <PlanToast :toast="edits.toast.value" @close="edits.dismiss" />
  <MoveDialog v-if="moving && day" :panel="moving" :time-zone="day.timeZone" @close="moving = null" @moved="moved" />
  <AddTask v-if="adding && day" :time-zone="day.timeZone" :slot="addSlot" @close="closeAdd" @added="added" />
</template>

<style scoped>
.cal-card { padding-block: 24px 16px; padding-inline: 12px 20px; }
.legend-note { color: var(--ink-2); }
.skipped { margin: 0; font-size: 13px; display: flex; flex-wrap: wrap; gap: 8px; align-items: baseline; }
.skipped .link { margin: 0; }
.now-title { font-size: 16px; }
.now-until { margin-block-end: 12px; }
.now-actions { gap: 8px; }
.phone { display: none; }
.actions { display: flex; align-items: center; gap: 8px; }

@media (max-width: 720px) {
  .wide { display: none; }
  .phone { display: block; }
  .cal-card { padding: 0 4px; border: 0; background: transparent; }
  .today-top { gap: 8px; }
  .today-top .actions { gap: 6px; }
  .today-top .h1 { flex: 1 1 100%; font-size: 22px; }
  .today-top .add .label { display: none; }
  .today-top .add { inline-size: 44px; block-size: 44px; padding: 0; justify-content: center; }
  .today-top .day-nav .btn { min-inline-size: 44px; block-size: 44px; justify-content: center; }
}
</style>
