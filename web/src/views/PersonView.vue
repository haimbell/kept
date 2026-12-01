<script setup lang="ts">
import { shownTitle } from '../lib/privateTitle'
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { teamApi, type ManagerDay, type ManagerItem, type PersonHistory, type PersonWeek } from '../api/team'
import { remindersApi, type PersonReminderLevel, type ReminderLevel } from '../api/reminders'
import { levelName, levelSummary } from '../lib/reminders'
import DayCalendar from '../components/DayCalendar.vue'
import AssignWork from '../components/team/AssignWork.vue'
import PriorityEditor from '../components/team/PriorityEditor.vue'
import PersonSearch from '../components/team/PersonSearch.vue'
import PersonTimeOff from '../components/team/PersonTimeOff.vue'
import WeekFilter from '../components/team/WeekFilter.vue'
import { filterKindOf, type WeekFilterKind } from '../lib/personWeekFilter'
import { calendarItems, groupLabel, managerEntries, titleLines, type ManagerEntry } from '../lib/managerCalendar'
import PersonToday from '../components/team/PersonToday.vue'
import { isAdmin } from '../api/auth'
import { currentUser } from '../session'
import RoutineForm from '../components/routines/RoutineForm.vue'
import RoutineList from '../components/routines/RoutineList.vue'
import { routinesApi, type Routine } from '../api/routines'
import { weekNumber, percent, statusChip, workingSummary } from '../lib/load'
import { hourRange, type CalendarItem } from '../lib/planCalendar'
import { addDays, formatMinutes, formatTime } from '../lib/time'

/**
 * Person (design: Person): one member's week as their manager sees it, on the shared day calendar. Their tasks show by
 * name, whatever they came from (work you gave is marked); meetings and private work are busy; constants appear only
 * as known room, never at a time of day.
 * Then load history, commitments kept or missed, moves past the window, "does it fit?" before assigning, and their
 * routines: monthly or weekly work with a due day, how each cycle went, and giving them a new one. Clicking a task opens
 * its priority (horizon and rank) to change; meetings hold other people's time and private work is theirs alone. The manager also
 * sets how persistently Kept reminds them about work waiting for their reply (never shown to them).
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

const go = (s: string | undefined) => void router.replace({ query: { ...route.query, start: s } })
// "This week" is lit only when the week shown is the current one; any date jumps to the week that holds it.
const thisWeek = computed(() => !start.value)
const jump = (date: string) => go(date || undefined)
const zone = computed(() => week.value?.timeZone ?? 'UTC')
const pct = (v: number | null) => percent(v, locale.value)
const minutes = (m: number) => formatMinutes(m, locale.value)
const shortDate = (date: string) => new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
const dayHead = (date: string) => new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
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

// Days to draw: the ones they work, or Monday to Friday if none.
const days = computed<ManagerDay[]>(() => {
  const all = week.value?.days ?? []
  const working = all.filter((d) => d.workingHours.length > 0 || d.items.some((i) => i.kind !== 'free'))
  return working.length ? working : all.slice(0, 5)
})

const byKey = new Map<string, ManagerEntry>()
// Kinds the manager chose to hide on the week (WeekFilter).
const hidden = ref<WeekFilterKind[]>([])
function items(day: ManagerDay): CalendarItem[] {
  const entries = managerEntries({ ...day, items: day.items.filter((i) => !hidden.value.includes(filterKindOf(i))) })
  for (const [key, e] of entries) byKey.set(`${day.date}|${key}`, e)
  return calendarItems(entries).map((c) => ({ ...c, key: `${day.date}|${c.key}` }))
}
// The task whose priority is open, from a click on its block or a pick from a group of short tasks.
const picked = ref<{ taskId: string; title: string } | null>(null)
const group = ref<ManagerItem[] | null>(null)
watch(() => props.userId, () => {
  picked.value = null
  group.value = null
})
const entry = (key: string) => {
  const e = byKey.get(key)
  return e && (e.group || (e.item.kind === 'task' && e.item.taskId)) ? e : null
}
function pick(key: string) {
  const e = entry(key)
  if (e?.group) {
    group.value = e.group
    picked.value = null
  } else if (e?.item.taskId) {
    group.value = null
    picked.value = { taskId: e.item.taskId, title: e.item.title ?? '' }
  }
}
const isOpen = (key: string) => {
  const e = entry(key)
  return !!e && (e.group ? e.group === group.value : picked.value?.taskId === e.item.taskId)
}
const tasksCount = (n: number) => t('person.group.count', { n }, n)
const label = (key: string) => {
  const e = byKey.get(key)
  const i = e?.item
  if (e?.group) return groupLabel(e.group, tasksCount)
  return i?.kind === 'task' ? (i.title ?? '') : i?.kind === 'busy' ? t('person.week.busy') : i?.kind === 'off' ? t('person.week.off') : ''
}
const span = (i: ManagerItem) => `${formatTime(i.start, zone.value, locale.value)}–${formatTime(i.end, zone.value, locale.value)}`

// One hour range for every column, so the days line up.
const hours = computed<[number, number]>(() => {
  const ranges = days.value.map((d) => hourRange(d.dayStart, [...d.workingHours, ...d.items]))
  return ranges.length ? [Math.min(...ranges.map((r) => r[0])), Math.max(...ranges.map((r) => r[1]))] : [8, 18]
})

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
      <span class="muted">{{ [week.person.jobRole, workingSummary(week.person.workingHours, locale)].filter(Boolean).join(' · ') }}</span>
      <span class="chip" :class="{ ok: week.person.connected.mailbox }">{{ week.person.connected.mailbox ? t('person.mailboxConnected') : t('person.mailboxNotConnected') }}</span>
      <span class="chip" :class="{ ok: week.person.connected.calendar }">{{ week.person.connected.calendar ? t('person.calendarConnected') : t('person.calendarNotConnected') }}</span>
    </div>

    <PersonToday v-if="isAdmin(currentUser)" :user-id="userId" :person-name="week.person.name" />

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

    <div class="cols">
      <section class="card wide" :aria-label="t('person.week.label', { name: week.person.name })">
        <div class="wtop">
          <p class="ch">{{ t('person.week.title') }} · {{ t('team.week', { n: weekNumber(week.weekStart), range: `${shortDate(week.weekStart)} – ${shortDate(addDays(week.weekStart, 6))}` }) }}</p>
          <div class="seg" role="group">
            <button type="button" :aria-label="t('team.prevWeek')" @click="go(addDays(week.weekStart, -7))"><span class="arr">‹</span></button>
            <button type="button" :class="{ on: thisWeek }" :aria-pressed="thisWeek" @click="go(undefined)">{{ t('team.thisWeek') }}</button>
            <button type="button" :aria-label="t('team.nextWeek')" @click="go(addDays(week.weekStart, 7))"><span class="arr">›</span></button>
          </div>
          <label class="jump">
            <span class="sr-only">{{ t('person.week.jump') }}</span>
            <input type="date" :value="start ?? ''" :aria-label="t('person.week.jump')" @change="jump(($event.target as HTMLInputElement).value)" />
          </label>
        </div>
        <WeekFilter v-model="hidden" class="week-filter" />
        <div class="grid" :style="{ '--n': days.length }">
          <div v-for="d in days" :key="d.date" class="col">
            <div class="dh"><span class="dn">{{ dayHead(d.date) }}</span><span class="s">{{ d.load.off ? t('person.week.off') : pct(d.load.percent) }}</span></div>
            <DayCalendar :day-start="d.dayStart" :time-zone="zone" :items="items(d)" :range="hours" :hour-height="40" :working-hours="d.workingHours" compact :legend="false" :label="dayHead(d.date)">
              <template #block="{ item, height }">
                <button
                  v-if="entry(item.key)"
                  class="pick"
                  :class="{ on: isOpen(item.key), mine: entry(item.key)?.item.fromYou, group: !!entry(item.key)?.group }"
                  type="button"
                  :title="label(item.key)"
                  :aria-label="entry(item.key)?.group ? t('person.group.open', { what: label(item.key) }) : t('person.priority.open', { title: label(item.key) })"
                  :aria-pressed="isOpen(item.key)"
                  @click="pick(item.key)"
                ><span class="t clamp" :style="{ '-webkit-line-clamp': titleLines(height) }">{{ label(item.key) }}</span></button>
                <span v-else class="t clamp" :style="{ '-webkit-line-clamp': titleLines(height) }">{{ label(item.key) }}</span>
              </template>
            </DayCalendar>
            <div class="room">
              <span v-for="(c, i) in d.constants" :key="i" class="const">
                {{ c.name ? t('person.week.constantNamed', { name: c.name, minutes: minutes(c.minutes) }) : t('person.week.constant', { minutes: minutes(c.minutes) }) }}
              </span>
            </div>
          </div>
        </div>
        <div class="legend">
          <span><span class="sq deadline"></span>{{ t('person.week.legendTask') }}</span>
          <span><span class="sq deadline mine"></span>{{ t('person.week.legendFromYou') }}</span>
          <span><span class="sq internal"></span>{{ t('person.week.legendBusy') }}</span>
          <span><span class="sq constant"></span>{{ t('person.week.legendConstant') }}</span>
          <span><span class="sq free"></span>{{ t('person.week.legendFree') }}</span>
          <span><span class="sq off"></span>{{ t('person.week.legendOff') }}</span>
        </div>
        <p class="s foot">{{ t('person.week.footer', { name: week.person.name, room: minutes(week.knownRoomMinutes) }) }}</p>
      </section>

      <div class="side">
        <section v-if="group" class="card" :aria-label="t('person.group.title')">
          <div class="gtop">
            <p class="ch">{{ groupLabel(group, tasksCount) }}</p>
            <button class="btn sm" type="button" :aria-label="t('person.priority.close')" @click="group = null; picked = null">✕</button>
          </div>
          <p class="s hint">{{ t('person.group.hint') }}</p>
          <ul class="glist">
            <li v-for="i in group" :key="i.taskId ?? i.start">
              <button class="gitem" :class="{ on: picked?.taskId === i.taskId, mine: i.fromYou }" type="button" :aria-pressed="picked?.taskId === i.taskId"
                @click="picked = { taskId: i.taskId!, title: i.title ?? '' }">
                <span class="t" dir="auto">{{ i.title }}</span><span class="s">{{ span(i) }}</span>
              </button>
            </li>
          </ul>
        </section>

        <section v-if="picked" class="card" :aria-label="t('person.priority.title')">
          <p class="ch">{{ t('person.priority.title') }}</p>
          <p class="s hint">{{ t('person.priority.hint', { name: week.person.name }) }}</p>
          <PriorityEditor :user-id="userId" :task-id="picked.taskId" :title="picked.title" :person-name="week.person.name" @saved="load" @close="picked = null" />
        </section>

        <section class="card" :aria-label="t('personFind.search.title')">
          <p class="ch">{{ t('personFind.search.title') }}</p>
          <p class="s hint">{{ t('personFind.search.hint', { name: week.person.name }) }}</p>
          <PersonSearch :user-id="userId" :person-name="week.person.name" :time-zone="zone" :picked-id="picked?.taskId" @pick="picked = $event" />
        </section>

        <section class="card" :aria-label="t('personFind.timeOff.title')">
          <p class="ch">{{ t('personFind.timeOff.title') }}</p>
          <p class="s hint">{{ t('personFind.timeOff.hint') }}</p>
          <PersonTimeOff :user-id="userId" :person-name="week.person.name" />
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
.side { flex: 1 1 300px; min-inline-size: 0; display: flex; flex-direction: column; gap: 16px; }
.half { flex: 1 1 400px; min-inline-size: 0; }
.wtop { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 8px; margin-block-end: 8px; }
.wtop .ch { margin: 0; }
.grid { display: grid; grid-template-columns: repeat(var(--n), minmax(110px, 1fr)); gap: 6px; overflow-x: auto; }
.col { min-inline-size: 0; }
.dh { display: flex; justify-content: space-between; gap: 4px; font-size: 13px; padding-inline: 4px; }
.dn { font-weight: 600; }
.room { display: flex; flex-direction: column; gap: 4px; padding-inline: 4px; }
.const { display: block; font-size: 11.5px; padding: 3px 6px; border-radius: 6px; background: var(--constant-bg); border: 1px dashed var(--constant-line); color: var(--constant-ink); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.legend { padding-inline-start: 0; }
.sq.off { background: repeating-linear-gradient(135deg, var(--off-a) 0 3px, var(--off-b) 3px 6px); border: 1px solid var(--line); }
.foot { margin: 8px 0 0; }
.week-filter { margin-block-end: 8px; }
.jump input { block-size: 32px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 8px; font: inherit; font-size: 13px; background: var(--surface); color: var(--ink); }
.pick { all: unset; box-sizing: border-box; display: block; inline-size: 100%; block-size: 100%; cursor: pointer; border-radius: inherit; }
.pick:focus-visible { outline: 2px solid var(--accent, currentColor); outline-offset: 1px; }
.pick.on .t { text-decoration: underline; }
.clamp { display: -webkit-box; -webkit-box-orient: vertical; overflow: hidden; overflow-wrap: anywhere; }
/* Work you gave them: a thick start edge on the block itself (not over its text), the same mark as in the legend. */
.grid :deep(.blk:has(> .pick.mine)) { border-inline-start: 4px solid var(--accent); }
/* A group of short tasks: stacked edges, so it doesn't read as one long task. */
.grid :deep(.blk:has(> .pick.group)) { box-shadow: 3px 3px 0 -1px var(--surface), 3px 3px 0 0 var(--line-2); }
.sq.mine { border-inline-start: 4px solid var(--accent); }
.gtop { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.gtop .ch { margin: 0; }
.glist { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; max-block-size: 320px; overflow-y: auto; }
.gitem { all: unset; box-sizing: border-box; display: flex; justify-content: space-between; gap: 8px; inline-size: 100%; padding: 6px 8px; border-radius: var(--radius-sm); cursor: pointer; font-size: 13px; }
.gitem:hover, .gitem.on { background: var(--line-soft); }
.gitem.mine { border-inline-start: 3px solid var(--accent); }
.gitem:focus-visible { outline: 2px solid var(--accent); }
.gitem .s { flex: none; }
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
