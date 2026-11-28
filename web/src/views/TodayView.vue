<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { directionOf } from '../i18n'
import { memberApi, type AttentionList, type TaskPanel as Panel } from '../api/member'
import DayCalendar from '../components/DayCalendar.vue'
import Icon from '../components/Icon.vue'
import AddTask from '../components/member/AddTask.vue'
import DayAgenda from '../components/member/DayAgenda.vue'
import MoveDialog from '../components/member/MoveDialog.vue'
import NeedsAttentionCard from '../components/member/NeedsAttentionCard.vue'
import TaskPanel from '../components/member/TaskPanel.vue'
import { useDay } from '../composables/useDay'
import { dayItems, type CalendarItem } from '../lib/planCalendar'
import { canSpeak, daySpeech, speak } from '../lib/readAloud'
import { addDays, formatDay, formatMinutes, formatTime, minutesFrom } from '../lib/time'

/**
 * Today (design: Main). The day is a calendar, never a list; at phone width the same items become an agenda
 * (design: Mobile). Clicking a block opens its panel (design: Block) in place of the side cards; ?task= keeps it
 * linkable, so Week and Needs attention can open a task here.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const { date, day, failed, load, now } = useDay()

const items = computed(() => (day.value ? dayItems(day.value) : []))
const fmt = (m: number) => formatMinutes(m, locale.value)
const rtl = computed(() => directionOf(locale.value) === 'rtl')

// ---- Task panel ----
const selectedTask = computed(() => (typeof route.query.task === 'string' ? route.query.task : null))
const selectedKey = computed(() => items.value.find((i) => i.source.type === 'block' && i.source.block.task?.id === selectedTask.value)?.key ?? null)
const panelRef = ref<InstanceType<typeof TaskPanel> | null>(null)

function select(item: CalendarItem) {
  if (item.source.type !== 'block' || !item.source.block.task) return
  void router.replace({ query: { ...route.query, task: item.source.block.task.id } })
}
function closePanel() {
  const rest = { ...route.query }
  delete rest.task
  void router.replace({ query: rest })
}

// ---- Needs attention ----
const attention = ref<AttentionList | null>(null)
async function loadAttention() {
  attention.value = await memberApi.attention().catch(() => null)
}
onMounted(loadAttention)

async function refresh() {
  await Promise.all([load(), loadAttention()])
  panelRef.value?.reload()
}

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

// ---- Add, read aloud ----
const adding = ref(false)
async function added() {
  adding.value = false
  await refresh()
}
const speaking = ref(false)
function readAloud() {
  if (!day.value) return
  speaking.value = speak(daySpeech(day.value, t, locale.value, now.value), locale.value) === 'started'
}
</script>

<template>
  <div class="top today-top">
    <h1 class="h1">{{ t('today.title') }}</h1>
    <span class="muted">{{ formatDay(date, locale) }}</span>
    <div class="chips day-nav">
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, -1) } }" :aria-label="t('today.previousDay')">{{ rtl ? '›' : '‹' }}</RouterLink>
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, 1) } }" :aria-label="t('today.nextDay')">{{ rtl ? '‹' : '›' }}</RouterLink>
    </div>
    <div class="seg" role="group" :aria-label="t('today.view')">
      <RouterLink :to="{ name: 'today', query: { date: route.query.date } }" class="on" aria-current="page">{{ t('today.planned') }}</RouterLink>
      <RouterLink :to="{ name: 'today-actual', query: { date: route.query.date } }">{{ t('today.actual') }}</RouterLink>
    </div>
    <div class="spacer"></div>
    <RouterLink class="search" :to="{ name: 'search' }"><Icon name="search" />{{ t('common.search') }}<span class="kbd">{{ t('common.searchKey') }}</span></RouterLink>
    <button v-if="canSpeak()" class="btn read" type="button" :aria-label="t('today.readAloudLabel')" :aria-pressed="speaking" @click="readAloud">
      <Icon name="speaker" /><span class="label">{{ t('today.readAloud') }}</span>
    </button>
    <button class="btn pri add" type="button" :aria-label="t('today.add')" @click="adding = true"><Icon name="plus" :stroke="2" /><span class="label">{{ t('today.add') }}</span></button>
  </div>

  <p v-if="failed" class="card error" role="alert">{{ t('today.failed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <div v-else-if="day" class="layout">
    <section class="card primary cal-card" :aria-label="t('calendar.label')">
      <div class="wide">
        <DayCalendar :day-start="day.dayStart" :time-zone="day.timeZone" :items="items" :now="now" :working-hours="day.workingHours" selectable
          :selected-key="selectedKey" @select="select">
          <template #legend>
            <span class="legend-note">{{ t('today.shouldersHidden') }} · <RouterLink :to="{ name: 'today-actual', query: { date: route.query.date } }">{{ t('today.seeActual') }}</RouterLink></span>
          </template>
        </DayCalendar>
      </div>
      <div class="phone">
        <DayAgenda :items="items" :time-zone="day.timeZone" :now="now" @select="select" />
      </div>
    </section>

    <TaskPanel v-if="selectedTask" ref="panelRef" :task-id="selectedTask" :time-zone="day.timeZone" :now="now" @close="closePanel" @changed="refresh" @move="moving = $event" />
    <aside v-else class="aside">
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
      <NeedsAttentionCard v-if="attention" :list="attention" :time-zone="day.timeZone" :now="now ?? new Date().toISOString()" />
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

  <MoveDialog v-if="moving && day" :panel="moving" :time-zone="day.timeZone" @close="moving = null" @moved="moved" />
  <AddTask v-if="adding && day" :time-zone="day.timeZone" @close="adding = false" @added="added" />
</template>

<style scoped>
.cal-card { padding-block: 24px 16px; padding-inline: 12px 20px; }
.legend-note { color: var(--ink-2); }
.now-title { font-size: 16px; }
.now-until { margin-block-end: 12px; }
.now-actions { gap: 8px; }
.phone { display: none; }

@media (max-width: 720px) {
  .wide { display: none; }
  .phone { display: block; }
  .cal-card { padding: 0 4px; border: 0; background: transparent; }
  .today-top .search { min-inline-size: 0; flex: 1 1 100%; order: 10; }
  .today-top .label { display: none; }
  .today-top .read, .today-top .add { inline-size: 44px; block-size: 44px; padding: 0; }
}
</style>
