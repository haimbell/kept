<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { memberApi, type ConstantView, type ItemDetails, type RecurringView, type TeamConstantView } from '../../api/member'
import type { CalendarItem } from '../../lib/planCalendar'
import { daysText, hhmm } from '../../lib/constants'
import { isSampleUrl } from '../../lib/sample'
import SampleLinkChip from '../sample/SampleLinkChip.vue'
import { formatDay, formatMinutes, formatTime, minutesFrom } from '../../lib/time'
import ItemNotes from '../member/ItemNotes.vue'

/**
 * The panel for anything on the day that isn't a task (a task opens TaskPanel): a constant (its time today, room,
 * days and window, with Skip today and Edit), a free slot (Add something here), and meetings, recurring work and
 * shoulders (what and when). It takes the side cards' place, like the task panel. The page puts the time fields
 * (today/TimeEdit) in #schedule for your own constants and recurring work; meetings say where to move them.
 */
const props = defineProps<{ item: CalendarItem; timeZone: string; date: string; isToday: boolean; now: string | null }>()
const emit = defineEmits<{ close: []; add: [slot: { start: string; minutes: number }]; skipped: [constant: { id: string; name: string }] }>()
const { t, locale } = useI18n()

const time = (i: string) => formatTime(i, props.timeZone, locale.value)
const fmt = (m: number) => formatMinutes(m, locale.value)
const range = computed(() => `${time(props.item.start)}–${time(props.item.end)}`)
const minutes = computed(() => minutesFrom(props.item.start, props.item.end))
const when = computed(() => (props.isToday ? t('calendar.panel.today') : formatDay(props.date, locale.value)))

// ---- Constant: its days and window come from /api/constants (yours, or your team's known constant) ----
const room = computed(() => (props.item.source.type === 'constant' ? props.item.source.constant : null))
const mine = ref<ConstantView | null>(null)
const team = ref<TeamConstantView | null>(null)
onMounted(async () => {
  if (!room.value) return
  try {
    const all = await memberApi.constants()
    mine.value = all.mine.find((c) => c.id === room.value!.id) ?? null
    team.value = all.team.find((c) => c.id === room.value!.id) ?? null
  } catch {
    // The panel still shows what the day knows; days and window just stay out.
  }
})
const details = computed(() => mine.value ?? team.value)
const constantTitle = computed(() => (room.value?.name ? t('calendar.constant', { name: room.value.name }) : t('calendar.constantUnnamed')))
const windowText = computed(() => {
  const c = details.value
  if (!c) return null
  return c.windowStart && c.windowEnd ? `${hhmm(c.windowStart)}–${hhmm(c.windowEnd)}` : t('calendar.panel.anyTime')
})
const skipping = ref(false)
const error = ref<string | null>(null)
async function skip() {
  if (!room.value) return
  skipping.value = true
  error.value = null
  try {
    await memberApi.skipConstant(room.value.id, props.date)
    emit('skipped', { id: room.value.id, name: room.value.name ?? mine.value?.name ?? '' })
  } catch {
    error.value = t('calendar.panel.skipFailed')
  } finally {
    skipping.value = false
  }
}

// ---- Free: what's left of it from now (now is null on other days, so use the clock: a past day's slots are gone) ----
const freeFrom = computed(() => {
  const at = props.now ?? new Date().toISOString()
  return Date.parse(at) > Date.parse(props.item.start) ? at : props.item.start
})
const freeLeft = computed(() => Math.floor(minutesFrom(freeFrom.value, props.item.end)))
function addHere() {
  emit('add', { start: freeFrom.value, minutes: freeLeft.value })
}

// ---- Anything else: a meeting, recurring work, a shoulder ----
const other = computed(() => {
  const s = props.item.source
  switch (s.type) {
    case 'event':
      return {
        title: s.event.title || t(`calendar.${s.event.kind}`),
        kind: s.event.kind === 'meeting' ? t(s.event.audience === 'client' ? 'calendar.legend.client' : 'calendar.legend.internal') : t(`calendar.${s.event.kind}`),
        note: null,
        url: s.event.url,
      }
    case 'block':
      return {
        title: s.block.task?.title ?? s.block.recurring?.title ?? t('calendar.focus'),
        kind: s.block.recurring ? t('calendar.legend.recurring') : t('calendar.focus'),
        note: s.block.recurring ? t('calendar.recurringBudget', { planned: s.block.recurring.plannedMinutes, min: s.block.recurring.minMinutes, max: s.block.recurring.maxMinutes }) : null,
        url: null,
      }
    case 'shoulder': {
      const sh = s.shoulder
      const title = sh.kind === 'switch'
        ? sh.context ? t('calendar.switchTo', { context: sh.context, minutes: sh.minutes }) : t('calendar.switch', { minutes: sh.minutes })
        : t(sh.kind === 'prep' ? 'calendar.prep' : 'calendar.wrapUp', { minutes: sh.minutes })
      return { title, kind: t('calendar.legend.shoulder'), note: t('calendar.panel.shoulderNote'), url: null }
    }
    default:
      return null
  }
})

// ---- What it's for: the note and link on a constant or recurring work ----
async function saveConstantNotes(body: ItemDetails) {
  if (!mine.value) return
  mine.value = await memberApi.setConstantDetails(mine.value.id, body)
}
const recurringId = computed(() => (props.item.source.type === 'block' ? (props.item.source.block.recurring?.id ?? null) : null))
const recurring = ref<RecurringView | null>(null)
onMounted(async () => {
  if (!recurringId.value) return
  try {
    recurring.value = (await memberApi.recurring()).find((r) => r.id === recurringId.value) ?? null
  } catch {
    // Without it the panel shows what the day knows.
  }
})
async function saveRecurringNotes(body: ItemDetails) {
  if (!recurring.value) return
  recurring.value = await memberApi.setRecurringDetails(recurring.value.id, body)
}
async function removeRecurring() {
  const r = recurring.value
  if (!r || (typeof window !== 'undefined' && !window.confirm(t('itemNotes.removeConfirm', { title: r.title })))) return
  try {
    await memberApi.removeRecurring(r.id)
    emit('close')
  } catch {
    error.value = t('itemNotes.failed')
  }
}
</script>

<template>
  <aside class="card panel" :aria-label="t('calendar.panel.label')">
    <!-- Constant -->
    <template v-if="room">
      <div class="head">
        <div class="grow">
          <div class="chips"><span class="chip constant">{{ room.setByManager ? t('calendar.constantTeam') : t('calendar.panel.yours') }}</span></div>
          <h2 class="title" dir="auto">{{ constantTitle }}</h2>
          <div class="s">{{ room.setByManager ? t('calendar.panel.teamHint') : t('calendar.constantHint') }}</div>
        </div>
        <button class="btn sm" type="button" :aria-label="t('task.close')" @click="emit('close')">✕</button>
      </div>
      <div class="chips actions">
        <button v-if="!room.setByManager" class="btn sm" type="button" :disabled="skipping" @click="skip">{{ isToday ? t('calendar.panel.skipToday') : t('calendar.panel.skipDay') }}</button>
        <RouterLink class="btn sm" :to="{ name: 'settings-constants', query: mine ? { edit: mine.id } : {} }">{{ room.setByManager ? t('calendar.panel.seeConstants') : t('calendar.panel.edit') }}</RouterLink>
      </div>
      <p v-if="error" class="error s" role="alert">{{ error }}</p>
      <slot v-if="!room.setByManager" name="schedule" />
      <div class="kvs">
        <div class="kv"><span class="muted">{{ when }}</span><span>{{ range }}</span></div>
        <div class="kv"><span class="muted">{{ t('calendar.panel.room') }}</span><span>{{ fmt(room.minutes) }}</span></div>
        <div v-if="details" class="kv"><span class="muted">{{ t('constants.days') }}</span><span>{{ daysText(details.days, t, locale) }}</span></div>
        <div v-if="windowText" class="kv"><span class="muted">{{ t('calendar.panel.window') }}</span><span>{{ windowText }}</span></div>
        <div v-if="team?.setBy" class="kv"><span class="muted">{{ t('calendar.panel.setBy') }}</span><span>{{ team.setBy }}</span></div>
      </div>
      <ItemNotes v-if="details" kind="constant" :note="details.note" :link="details.link" :can-edit="!!mine" :save="saveConstantNotes" />
    </template>

    <!-- Free slot -->
    <template v-else-if="item.source.type === 'free'">
      <div class="head">
        <div class="grow">
          <h2 class="title">{{ t('calendar.free', { duration: fmt(minutes) }) }}</h2>
          <div class="s">{{ when }} · {{ range }}</div>
        </div>
        <button class="btn sm" type="button" :aria-label="t('task.close')" @click="emit('close')">✕</button>
      </div>
      <template v-if="freeLeft >= 5">
        <div class="chips actions"><button class="btn sm pri" type="button" @click="addHere">{{ t('calendar.panel.addHere') }}</button></div>
        <p class="s">{{ t('calendar.panel.addHint', { time: time(freeFrom) }) }}</p>
      </template>
      <p v-else class="s">{{ t('calendar.panel.freePast') }}</p>
    </template>

    <!-- Meeting, recurring work, shoulder -->
    <template v-else-if="other">
      <div class="head">
        <div class="grow">
          <div class="chips"><span class="chip">{{ other.kind }}</span></div>
          <h2 class="title" dir="auto">{{ other.title }}</h2>
          <div class="s">{{ when }} · {{ range }} · {{ fmt(minutes) }}</div>
        </div>
        <button class="btn sm" type="button" :aria-label="t('task.close')" @click="emit('close')">✕</button>
      </div>
      <div v-if="other.url" class="chips actions">
        <SampleLinkChip v-if="isSampleUrl(other.url)" />
        <a v-else class="btn sm" :href="other.url" target="_blank" rel="noopener noreferrer">{{ t('calendar.panel.openCalendar') }} ↗</a>
      </div>
      <p v-if="other.note" class="s">{{ other.note }}</p>
      <p v-if="item.source.type === 'event' && item.source.event.kind === 'meeting'" class="s">{{ t('planEdit.meeting') }}</p>
      <slot v-if="item.source.type === 'block'" name="schedule" />
      <template v-if="recurring">
        <p v-if="error" class="error s" role="alert">{{ error }}</p>
        <ItemNotes kind="recurring" :note="recurring.note" :link="recurring.link" :save="saveRecurringNotes" :remove="removeRecurring" />
      </template>
    </template>
  </aside>
</template>

<style scoped>
.panel { flex: 2 1 380px; min-inline-size: 0; padding: 20px; display: flex; flex-direction: column; gap: 18px; box-sizing: border-box; }
.panel p { margin: 0; }
.head { display: flex; align-items: flex-start; gap: 12px; }
.grow { flex: 1 1 0; display: flex; flex-direction: column; gap: 8px; min-inline-size: 0; }
.title { margin: 0; font-size: 20px; letter-spacing: -0.01em; }
.actions { gap: 8px; }
.kvs .kv { border-block-start: 1px solid var(--line-soft); }
.kvs .kv > span:last-child { text-align: end; }
.chip.constant { background: var(--constant-bg); border: 1px dashed var(--constant-line); color: var(--constant-ink); }
</style>
