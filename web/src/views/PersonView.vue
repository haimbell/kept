<script setup lang="ts">
import { shownTitle } from '../lib/privateTitle'
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { teamApi, type PersonHistory, type PersonWeek } from '../api/team'
import type { Block } from '../api/plan'
import { remindersApi, type PersonReminderLevel, type ReminderLevel } from '../api/reminders'
import { levelName, levelSummary } from '../lib/reminders'
import PersonPlan from '../components/team/PersonPlan.vue'
import TaskPanel from '../components/member/TaskPanel.vue'
import TaskGroupList from '../components/TaskGroupList.vue'
import AssignWork from '../components/team/AssignWork.vue'
import PriorityEditor from '../components/team/PriorityEditor.vue'
import PersonSearch from '../components/team/PersonSearch.vue'
import PersonTimeOff from '../components/team/PersonTimeOff.vue'
import WeekFilter from '../components/team/WeekFilter.vue'
import type { WeekFilterKind } from '../lib/personWeekFilter'
import PersonToday from '../components/team/PersonToday.vue'
import { isAdmin } from '../api/auth'
import { currentUser } from '../session'
import RoutineForm from '../components/routines/RoutineForm.vue'
import RoutineList from '../components/routines/RoutineList.vue'
import { routinesApi, type Routine } from '../api/routines'
import { weekNumber, percent, statusChip, workingSummary } from '../lib/load'
import { formatTime } from '../lib/time'
import { gapMinutes, gapSize, periodsOnYourClock, zoneCity } from '../lib/zones'
import { countryName, flag } from '../api/holidays'
import { useLive } from '../lib/live'

/**
 * Person (design: Person): one member's week as their manager sees it, on the shared day calendar. Their tasks show by
 * name, whatever they came from (work you gave is marked); meetings and private work are busy; constants appear only
 * as known room, never at a time of day.
 * Then load history, commitments kept or missed, moves past the window, "does it fit?" before assigning, and their
 * routines: monthly or weekly work with a due day, how each cycle went, and giving them a new one. Clicking a task opens
 * its priority (horizon and rank) to change; meetings hold other people's time and private work is theirs alone. The manager also
 * sets how persistently Kept reminds them about work waiting for their reply (never shown to them).
 * Someone in another time zone: where they are, how far ahead or behind you, their hours on both clocks, and every
 * time on the page on your clock (or theirs, with the switch).
 */
const props = defineProps<{ userId: string }>()
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()

const week = ref<PersonWeek | null>(null)
const history = ref<PersonHistory | null>(null)
const routines = ref<Routine[]>([])
const addingRoutine = ref(false)
const error = ref('')
const start = computed(() => route.query.start as string | undefined)

async function load() {
  error.value = ''
  try {
    const [w, h, r] = await Promise.all([teamApi.week(props.userId, start.value), teamApi.history(props.userId), routinesApi.ofPerson(props.userId)])
    week.value = w
    history.value = h
    routines.value = r
  } catch {
    error.value = t('person.error')
  }
}
watch(() => [props.userId, start.value], load, { immediate: true })
useLive(['plan', 'team', 'agents'], () => reloadAll(), { person: () => props.userId })

// Their reminder level: how persistently Kept reminds them about work waiting for their reply. Hidden when it isn't yours to set.
const levels = ref<ReminderLevel[]>([])
const level = ref<PersonReminderLevel | null>(null)
const levelMessage = ref('')
async function loadLevel() {
  level.value = null
  try {
    const [all, mine] = await Promise.all([remindersApi.levels(), remindersApi.person(props.userId)])
    levels.value = all
    level.value = mine
  } catch {
    level.value = null
  }
}
watch(() => props.userId, loadLevel, { immediate: true })
const defaultLevel = computed(() => levels.value.find((l) => l.isDefault))
const effectiveLevel = computed(() => levels.value.find((l) => l.id === level.value?.effectiveLevelId))
async function setLevel(value: string) {
  levelMessage.value = ''
  try {
    level.value = await remindersApi.setPerson(props.userId, value === 'default' ? null : value)
    levelMessage.value = t('person.reminders.saved')
  } catch {
    levelMessage.value = t('person.reminders.failed')
  }
}

// Their zone, and the one times are shown in: yours by default (?clock=theirs for theirs).
const theirZone = computed(() => week.value?.timeZone ?? 'UTC')
const yourZone = computed(() => currentUser.value?.timeZone ?? theirZone.value)
const clock = computed<'yours' | 'theirs'>(() => (route.query.clock === 'theirs' ? 'theirs' : 'yours'))
const setClock = (c: 'yours' | 'theirs') => void router.replace({ query: { ...route.query, clock: c === 'theirs' ? 'theirs' : undefined } })
const zone = computed(() => (clock.value === 'theirs' ? theirZone.value : yourZone.value))

// Their clock now, a minute at a time.
const now = ref(new Date())
const tick = setInterval(() => (now.value = new Date()), 60_000)
onBeforeUnmount(() => clearInterval(tick))
const firstName = computed(() => week.value?.person.name.split(' ')[0] ?? '')
const gap = computed(() => gapMinutes(theirZone.value, yourZone.value, now.value))
const place = computed(() => {
  const c = week.value?.person.country
  return c ? `${flag(c)} ${countryName(c, locale.value)}` : zoneCity(theirZone.value)
})
const gapText = computed(() =>
  gap.value === 0 ? t('person.zone.same') : t(gap.value < 0 ? 'person.zone.behind' : 'person.zone.ahead', { gap: gapSize(gap.value, locale.value) }))
const clockShort = (hhmm: string) => hhmm.slice(0, 5).replace(/^0(\d)/, '$1')
const hours = computed(() => {
  const periods = week.value?.person.workingHours ?? []
  if (!periods.length || gap.value === 0) return null
  const yours = periodsOnYourClock(periods, gap.value)
  const same = yours.every((p) => p.start === yours[0]!.start && p.end === yours[0]!.end)
  return {
    theirs: workingSummary(periods, locale.value),
    yours: same ? `${clockShort(yours[0]!.start)}–${clockShort(yours[0]!.end)}` : workingSummary(yours, locale.value),
  }
})
const pct = (v: number | null) => percent(v, locale.value)
const shortDate = (date: string) => new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
const when = (iso: string) =>
  `${new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', month: 'short', timeZone: zone.value }).format(new Date(iso))} ${formatTime(iso, zone.value, locale.value)}`

const load_ = computed(() => week.value?.load)
const chip = computed(() => (load_.value ? statusChip(load_.value) : null))
const rangeText = computed(() => {
  const r = load_.value?.range
  if (!r) return t('team.noRange')
  const label = r.from === 'person' ? t('targets.level.person') : r.fromLabel
  return r.until
    ? t('team.rangeUntil', { label, min: r.minPercent, max: r.maxPercent, date: shortDate(r.until) })
    : t('team.rangeFrom', { label, min: r.minPercent, max: r.maxPercent })
})

// Kinds the manager chose to hide on the calendar (WeekFilter).
const hidden = ref<WeekFilterKind[]>([])

// The side panel: a task clicked on the calendar (or picked from a group of short tasks), or one found by search.
const planRef = ref<InstanceType<typeof PersonPlan> | null>(null)
const pickedBlock = ref<Block | null>(null)
const groupList = ref<Block[] | null>(null)
const picked = ref<{ taskId: string; title: string } | null>(null)
const selKey = ref<string | null>(null)
const planFromYou = ref<string[]>([])
const planPastWindow = ref<string[]>([])
function closePanel() {
  pickedBlock.value = null
  groupList.value = null
  picked.value = null
  selKey.value = null
}
watch(() => props.userId, closePanel)
function onTask(block: Block, key: string) {
  closePanel()
  pickedBlock.value = block
  selKey.value = key
}
function onGroup(blocks: Block[], key: string) {
  closePanel()
  groupList.value = blocks
  selKey.value = key
}
// One task's card: a block on the calendar (or in a group), or a task found by search. Its manager's view of TaskPanel.
const taskRef = ref<InstanceType<typeof TaskPanel> | null>(null)
const openTaskId = computed(() => pickedBlock.value?.task?.id ?? picked.value?.taskId ?? null)
const taskChips = computed(() => {
  const b = pickedBlock.value
  const id = openTaskId.value
  if (!id || !week.value) return []
  return [
    planFromYou.value.includes(id) && { key: 'you', cls: 'mine', text: t('person.week.legendFromYou') },
    b?.task?.waiting && { key: 'wait', cls: 'waiting', text: t('person.plan.waitingFor', { name: week.value.person.name }) },
    planPastWindow.value.includes(id) && { key: 'past', cls: 'warn', text: t('week.pastWindow') },
  ].filter((c): c is { key: string; cls: string; text: string } => !!c)
})
function pickInGroup(block: Block) {
  // Its row again folds the card back into the list.
  pickedBlock.value = pickedBlock.value?.task?.id === block.task?.id ? null : block
  picked.value = null
}
async function prioritySaved() {
  await reloadAll()
  taskRef.value?.reload()
}
async function reloadAll() {
  await Promise.all([load(), planRef.value?.reload()])
}

const kept = computed(() => {
  const c = history.value?.commitments
  if (!c) return null
  const total = c.kept + c.missed + c.renegotiated
  return { total, kept: c.kept, renegotiated: c.renegotiated, missed: c.missed }
})
const accuracy = computed(() => {
  const r = history.value?.estimateRatio
  if (r === null || r === undefined) return null
  const diff = Math.round((r - 1) * 100)
  return {
    value: `${new Intl.NumberFormat(locale.value, { maximumFractionDigits: 1 }).format(r)}×`,
    sub: Math.abs(diff) < 5 ? t('person.stats.accuracyOn') : diff > 0 ? t('person.stats.accuracyLonger', { n: diff }) : t('person.stats.accuracyShorter', { n: -diff }),
  }
})
const clientShare = computed(() => {
  const c = history.value?.clientEmails
  if (!c) return null
  return {
    value: pct(Math.round((c.withinDeadline / c.total) * 100)),
    sub: c.tiers.map((x) => t('team.tierShare', { tier: x.tier, percent: pct(Math.round((x.withinDeadline / x.total) * 100)) })).join(' · '),
  }
})
const historyMax = computed(() => Math.max(100, ...(history.value?.weeks.map((w) => w.percent ?? 0) ?? [])))
</script>

<template>
  <div class="crumb"><RouterLink :to="{ name: 'team' }">{{ t('person.crumb') }}</RouterLink> / {{ week?.person.name ?? '' }}</div>
  <p v-if="error" class="error" role="alert">{{ error }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <p v-else-if="!week" class="muted">{{ t('common.loading') }}</p>

  <template v-if="week">
    <div class="top">
      <h1 class="h1">{{ week.person.name }}</h1>
      <span class="muted">{{ [week.person.jobRole, gap === 0 ? workingSummary(week.person.workingHours, locale) : ''].filter(Boolean).join(' · ') }}</span>
      <span v-if="!week.person.connected.mailbox" class="chip warn">{{ t('person.mailboxNotConnected') }}</span>
      <span v-if="!week.person.connected.calendar" class="chip warn">{{ t('person.calendarNotConnected') }}</span>
      <PersonToday v-if="isAdmin(currentUser)" class="setup" :user-id="userId" :person-name="week.person.name" />
    </div>




    <div class="zone" :aria-label="t('person.zone.label')">
      <span class="where">{{ place }}</span>
      <span>{{ gapText }}</span>
      <span v-if="gap !== 0">{{ t('person.zone.now', { time: formatTime(now, theirZone, locale), name: firstName }) }}</span>
      <span v-if="hours" class="hrs">{{ t('person.zone.hours', { theirs: hours.theirs, yours: hours.yours, name: firstName }) }}</span>
      <div v-if="gap !== 0" class="seg" role="group" :aria-label="t('person.zone.clock')">
        <button type="button" :class="{ on: clock === 'yours' }" :aria-pressed="clock === 'yours'" @click="setClock('yours')">{{ t('person.zone.yourTime') }}</button>
        <button type="button" :class="{ on: clock === 'theirs' }" :aria-pressed="clock === 'theirs'" @click="setClock('theirs')">{{ t('person.zone.theirTime', { name: firstName }) }}</button>
      </div>
    </div>

    <div class="cols">
      <PersonPlan ref="planRef" class="wide" :user-id="userId" :person-name="week.person.name" :time-zone="theirZone" :view-zone="zone" :hidden="hidden" :selected-key="selKey"
        @task="onTask" @group="onGroup" @loaded="(p) => { planFromYou = p.fromYou; planPastWindow = p.pastWindow }">
        <template #filter><WeekFilter v-model="hidden" class="week-filter" /></template>
      </PersonPlan>

      <div v-if="groupList || pickedBlock?.task || picked" class="side">
        <TaskGroupList v-if="groupList" :blocks="groupList" :time-zone="zone" :selected-id="openTaskId" :marked="planFromYou" :hint="t('person.group.hint')"
          @pick="pickInGroup" @close="closePanel">
          <template v-if="openTaskId" #open>
            <TaskPanel ref="taskRef" embedded :task-id="openTaskId" :time-zone="zone" :now="null" :person-name="week.person.name" @close="pickedBlock = null">
              <template #chips><span v-for="c in taskChips" :key="c.key" class="chip" :class="c.cls">{{ c.text }}</span></template>
              <template #schedule><PriorityEditor headless :user-id="userId" :task-id="openTaskId" :title="''" :person-name="week.person.name" @saved="prioritySaved" @close="() => {}" /></template>
            </TaskPanel>
          </template>
        </TaskGroupList>
        <TaskPanel v-else-if="openTaskId" ref="taskRef" :task-id="openTaskId" :time-zone="zone" :now="null" :person-name="week.person.name" @close="closePanel">
          <template #chips><span v-for="c in taskChips" :key="c.key" class="chip" :class="c.cls">{{ c.text }}</span></template>
          <template #schedule><PriorityEditor headless :user-id="userId" :task-id="openTaskId" :title="''" :person-name="week.person.name" @saved="prioritySaved" @close="() => {}" /></template>
        </TaskPanel>
      </div>
    </div>

    <div class="more">
        <section class="card" :aria-label="t('personFind.search.title')">
          <p class="ch">{{ t('personFind.search.title') }}</p>
          <p class="s hint">{{ t('personFind.search.hint', { name: week.person.name }) }}</p>
          <PersonSearch :user-id="userId" :person-name="week.person.name" :time-zone="zone" :picked-id="picked?.taskId" @pick="picked = $event; pickedBlock = null; groupList = null" />
        </section>

        <section class="card" :aria-label="t('personFind.timeOff.title')">
          <p class="ch">{{ t('personFind.timeOff.title') }}</p>
          <p class="s hint">{{ t('personFind.timeOff.hint') }}</p>
          <PersonTimeOff :user-id="userId" :person-name="week.person.name" :view-zone="zone" />
        </section>

        <section class="card" :aria-label="t('person.fit.title')">
          <p class="ch">{{ t('person.fit.title') }}</p>
          <p class="s hint">{{ t('person.fit.hint') }}</p>
          <AssignWork :user-id="userId" :person-name="week.person.name" :time-zone="zone" @assigned="load" @close="() => {}" />
        </section>

        <section class="card" :aria-label="t('routines.title')">
          <p class="ch">{{ t('routines.title') }}</p>
          <p class="s hint">{{ t('routines.personHint', { name: week.person.name }) }}</p>
          <RoutineList v-if="routines.length" :routines="routines" :person-name="week.person.name" @changed="load" />
          <p v-else class="s">{{ t('routines.noneFor', { name: week.person.name }) }}</p>
          <RoutineForm v-if="addingRoutine" class="add-routine" :user-id="userId" :person-name="week.person.name" @saved="load" @close="addingRoutine = false" />
          <button v-else class="btn sm add-routine" type="button" @click="addingRoutine = true">{{ t('routines.addFor', { name: week.person.name }) }}</button>
        </section>

        <section v-if="history" class="card" :aria-label="t('person.history.title')">
          <p class="ch">{{ t('person.history.title') }}</p>
          <div class="hist">
            <div v-for="w in history.weeks" :key="w.weekStart" class="hw" :title="t('person.history.point', { n: weekNumber(w.weekStart), percent: pct(w.percent) })">
              <div class="hb" role="img" :aria-label="t('person.history.point', { n: weekNumber(w.weekStart), percent: pct(w.percent) })">
                <div v-if="w.minPercent !== null && w.maxPercent !== null" class="hband" :style="{ insetBlockEnd: `${(w.minPercent / historyMax) * 100}%`, blockSize: `${((w.maxPercent - w.minPercent) / historyMax) * 100}%` }"></div>
                <span :class="{ hot: w.status === 'over', cool: w.status === 'under' }" :style="{ blockSize: `${((w.percent ?? 0) / historyMax) * 100}%` }"></span>
              </div>
              <span class="s">{{ t('person.history.week', { n: weekNumber(w.weekStart) }) }}</span>
            </div>
          </div>
        </section>
    </div>

    <div v-if="week.load.flagged" class="note" role="note">
      <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
        <path d="M12 3 2 20h20z"></path><path d="M12 10v4M12 17h.01"></path>
      </svg>
      <span>{{ week.load.status === 'over' ? t('person.noteOver', { n: week.load.weeks }) : t('person.noteUnder', { n: week.load.weeks }) }}</span>
    </div>
    <div class="stats">
      <div class="card stat">
        <span class="s">{{ t('person.stats.load') }}</span>
        <span class="v">{{ pct(week.load.percent) }}</span>
        <div class="bar"><span :class="{ cool: week.load.status !== 'over' }" :style="{ inlineSize: `${Math.min(100, week.load.percent ?? 0)}%` }"></span></div>
        <span class="s">{{ chip && chip.cls !== 'ok' && week.load.status !== 'unknown' ? t('person.stats.loadSubWeeks', { range: rangeText, status: t(chip.key, { n: chip.weeks }) }) : t('person.stats.loadSub', { range: rangeText }) }}</span>
      </div>
      <div class="card stat">
        <span class="s">{{ t('person.stats.kept') }}</span>
        <template v-if="kept && kept.total > 0">
          <span class="v">{{ t('person.stats.keptValue', { kept: kept.kept, total: kept.total }) }}</span>
          <span class="s">{{ [kept.renegotiated ? t('person.stats.keptSub', { n: kept.renegotiated }) : '', kept.missed ? t('person.stats.missedSub', { n: kept.missed }) : ''].filter(Boolean).join(' · ') }}</span>
        </template>
        <span v-else class="s">{{ t('person.stats.keptNone') }}</span>
      </div>
      <div class="card stat">
        <span class="s">{{ t('person.stats.accuracy') }}</span>
        <template v-if="accuracy"><span class="v">{{ accuracy.value }}</span><span class="s">{{ accuracy.sub }}</span></template>
        <span v-else class="s">{{ t('person.stats.accuracyNone') }}</span>
      </div>
      <div v-if="clientShare" class="card stat">
        <span class="s">{{ t('person.stats.clientEmails') }}</span><span class="v">{{ clientShare.value }}</span><span class="s">{{ clientShare.sub }}</span>
      </div>
    </div>
    <div v-if="level" class="card reminders">
      <label class="rl">
        <span class="t">{{ t('person.reminders.label') }}</span>
        <select :value="level.levelId ?? 'default'" @change="setLevel(($event.target as HTMLSelectElement).value)">
          <option value="default">{{ t('person.reminders.default', { level: defaultLevel ? levelName(defaultLevel, t) : '' }) }}</option>
          <option v-for="l in levels" :key="l.id" :value="l.id">{{ levelName(l, t) }}</option>
        </select>
      </label>
      <span v-if="effectiveLevel" class="s">{{ levelSummary(effectiveLevel, t, locale) }}</span>
      <span class="s hint">{{ t('person.reminders.hint', { name: week.person.name }) }}</span>
      <span v-if="levelMessage" class="s" role="status">{{ levelMessage }}</span>
    </div>

    <div class="cols">
      <section class="card half" :aria-label="t('person.moved.title')">
        <p class="ch">{{ t('person.moved.title') }}</p>
        <p v-if="!history?.moved.length" class="s">{{ t('person.moved.none') }}</p>
        <div v-else class="scroll">
          <table class="tbl">
            <thead><tr><th>{{ t('team.moved.task') }}</th><th>{{ t('team.moved.fromTo') }}</th><th>{{ t('team.moved.reason') }}</th></tr></thead>
            <tbody>
              <tr v-for="(x, i) in history.moved" :key="i">
                <td>{{ shownTitle(x.title, t) }}</td>
                <td>{{ t('team.moved.span', { from: x.from ? when(x.from) : '–', to: x.to ? when(x.to) : '–' }) }}</td>
                <td :class="{ muted: !x.reason }">{{ x.reason ?? t('team.moved.noReason') }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>
      <section class="card half" :aria-label="t('person.commitments.title')">
        <p class="ch">{{ t('person.commitments.title') }}</p>
        <p v-if="!history?.commitments.recent.length" class="s">{{ t('person.commitments.none') }}</p>
        <ul v-else class="list">
          <li v-for="c in history.commitments.recent" :key="c.taskId + c.dueAt">
            <span class="t">{{ shownTitle(c.title, t) }}</span>
            <span class="s">{{ t('person.commitments.due', { when: when(c.dueAt) }) }}</span>
            <span class="chip" :class="{ ok: c.state === 'kept', warn: c.state === 'missed' }">{{ t(`person.commitments.state.${c.state}`) }}</span>
          </li>
        </ul>
      </section>
    </div>
  </template>
</template>

<style scoped>
.reminders { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 16px; padding: 12px 16px; margin-block-end: 16px; }
.rl { display: inline-flex; align-items: center; gap: 8px; }
.rl select { block-size: 32px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 8px; font: inherit; font-size: 13px; background: var(--surface); }
.reminders .hint { flex-basis: 100%; color: var(--faint); }
:global([dir='rtl']) .arr { display: inline-block; transform: scaleX(-1); }
.zone { display: flex; flex-wrap: wrap; align-items: center; gap: 6px 14px; margin: -4px 0 16px; font-size: 13px; color: var(--muted); }
.zone .where { font-weight: 600; color: var(--ink-2); }
.zone .hrs { color: var(--ink-2); }
.zone .seg { margin-inline-start: auto; }
.crumb { font-size: 13px; color: var(--muted); margin-block-end: 8px; }
.crumb a { color: var(--muted); }
.note { display: flex; gap: 12px; align-items: flex-start; padding: 14px 16px; border-radius: var(--radius); background: #fff7ed; border: 1px solid #fed7aa; color: #7c2d12; margin-block-end: 16px; }
.note svg { flex: none; margin-block-start: 2px; }
.stats { display: flex; flex-wrap: wrap; gap: 16px; margin-block-end: 16px; }
.stat { flex: 1 1 200px; display: flex; flex-direction: column; gap: 4px; }
.stat .v { font-size: 24px; font-weight: 700; letter-spacing: -0.02em; }
.bar { block-size: 8px; border-radius: 4px; background: var(--line-soft); overflow: hidden; }
.bar span { display: block; block-size: 100%; background: var(--risk); }
.bar span.cool { background: var(--muted); }
.chip.ok { background: #dcfce7; color: #14532d; }
.cols { display: flex; flex-wrap: wrap; gap: 16px; align-items: flex-start; margin-block-end: 16px; }
.wide { flex: 3 1 520px; min-inline-size: 0; }
.side { flex: 1 1 320px; max-inline-size: 400px; min-inline-size: 0; display: flex; flex-direction: column; gap: 16px; position: sticky; inset-block-start: 72px; }
/* On a phone the side panel opens as a sheet from the bottom, over the plan, as on Today, instead of below the week. */
@media (max-width: 720px) {
  .side {
    position: fixed; inset-inline: 0; inset-block: auto 0; z-index: 45; max-inline-size: none; max-block-size: 85dvh; overflow-y: auto; overscroll-behavior: contain;
    gap: 0; border-radius: 16px 16px 0 0; box-shadow: 0 0 0 100vmax rgb(24 24 27 / 0.45), 0 -8px 24px rgb(0 0 0 / 0.15);
  }
  .side > :deep(.card) { border-radius: 16px 16px 0 0; border-block-end: 0; padding-block-end: calc(20px + env(safe-area-inset-bottom)); }
}
/* Everything but the calendar: below it, in columns that fill the width. */
.more { display: grid; grid-template-columns: repeat(auto-fill, minmax(300px, 1fr)); gap: 16px; align-items: start; margin-block-end: 16px; }

.half { flex: 1 1 400px; min-inline-size: 0; }
.hint { margin: -4px 0 12px; }
.add-routine { margin-block-start: 12px; }
.hist { display: flex; gap: 8px; align-items: flex-end; overflow-x: auto; }
.hw { display: flex; flex-direction: column; align-items: center; gap: 4px; }
.hb { position: relative; inline-size: 22px; block-size: 72px; border-radius: 4px; background: var(--line-soft); overflow: hidden; }
.hband { position: absolute; inset-inline: 0; background: #bbf7d0; }
.hb span { position: absolute; inset-inline: 5px; inset-block-end: 0; background: var(--muted); border-radius: 2px 2px 0 0; }
.hb span.hot { background: var(--risk); }
.hb span.cool { background: #6366f1; }
.scroll { position: relative; overflow-x: auto; }
.tbl { inline-size: 100%; border-collapse: collapse; min-inline-size: 480px; }
.tbl th { text-align: start; font-size: 12px; font-weight: 600; color: var(--muted); padding: 8px 10px; border-block-end: 1px solid var(--line); }
.tbl td { padding: 10px; border-block-end: 1px solid var(--line-soft); font-size: 13px; }
.list { list-style: none; margin: 0; padding: 0; }
.list li { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; padding: 8px 0; border-block-start: 1px solid var(--grid); }
.list li .t { flex: 1 1 160px; font-size: 13px; }
</style>
