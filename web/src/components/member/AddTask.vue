<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import type { Overlap, UndoOffer } from '../../api/plan'
import { tasksApi, type Horizon } from '../../api/tasks'
import { parseEffort } from '../../lib/duration'
import { fromLocalInput, toLocalInput } from '../../lib/moveSlots'
import { overlapWhat } from '../../lib/overlaps'
import { formatMinutes, formatTime } from '../../lib/time'

/**
 * Add a task: a title, a rough effort and when it matters. Kept places it, unless you pin it to a time.
 * Opened from a free slot ("Add something here"), it starts with that slot's length as the effort, today (or this
 * week) as the horizon, and "Pin to this time" on at the slot's start: the task gets a pinned block there for its
 * effort and the rest of the week is planned around it. Turned off, the slot's start is only a not-before, so Kept
 * places it there when it is the next thing that fits. From the Add button, "Pick a time" (a day and a start) pins
 * the same way. If the pinned stretch runs into a meeting, time off or another pinned block, the server says what,
 * and the dialog offers "Pin anyway (overlaps …)" or "Let Kept place it".
 */
const props = defineProps<{ timeZone: string; slot?: { start: string; minutes: number; today: boolean } | null }>()
const emit = defineEmits<{ close: []; added: [title: string, undo: UndoOffer | null] }>()
const { t, locale } = useI18n()

const title = ref('')
const effort = ref(props.slot ? `${Math.min(props.slot.minutes, 8 * 60)} min` : '30 min')
const horizon = ref<Horizon>(props.slot?.today ? 'today' : 'thisWeek')
const deadline = ref('')
const tags = ref('')
const busy = ref(false)
const error = ref<string | null>(null)
const titleInput = ref<HTMLInputElement | null>(null)

// ---- Pin to a time: the slot's start (or the next five minutes, when the slot is under way), else the next quarter hour ----
const nowMs = Date.now()
const slotFuture = !!props.slot && Date.parse(props.slot.start) > nowMs
const step = (props.slot ? 5 : 15) * 60_000
const firstStart = slotFuture ? props.slot!.start : new Date(Math.ceil(nowMs / step) * step).toISOString()
const [startDate, startTime] = toLocalInput(firstStart, props.timeZone).split('T')
const pin = ref(!!props.slot)
const pinDate = ref(startDate ?? '')
const pinTime = ref(startTime ?? '')
const pinAt = computed(() => (pinDate.value && pinTime.value ? fromLocalInput(`${pinDate.value}T${pinTime.value}`, props.timeZone) : null))
const time = (instant: string) => formatTime(instant, props.timeZone, locale.value)

const hint = computed(() => {
  if (pin.value && pinAt.value) return t('add.pinnedHint', { time: time(pinAt.value) })
  return props.slot ? t('add.slotHint', { time: time(props.slot.start) }) : t('add.hint')
})

/** What the pinned stretch would sit on, as the server said (409). Changing the time or effort asks again. */
const clash = ref<Overlap[] | null>(null)
watch([pin, pinDate, pinTime, effort], () => void (clash.value = null))
const clashText = computed(() => {
  const c = clash.value
  const at = pinAt.value
  const seconds = parseEffort(effort.value)
  if (!c?.length || !at || seconds === null) return null
  const duration = formatMinutes(Math.ceil(seconds / 60), locale.value)
  const first = c[0]!
  return Date.parse(first.start) > Date.parse(at)
    ? t('add.noFitBefore', { duration, what: overlapWhat([first], t), time: time(first.start) })
    : t('add.noFitAt', { duration, time: time(at), what: overlapWhat(c, t) })
})

function onKey(e: KeyboardEvent) {
  if (e.key === 'Escape') emit('close')
}
onMounted(() => {
  window.addEventListener('keydown', onKey)
  titleInput.value?.focus()
})
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))

/** normal: as filled in; anyway: pinned despite the overlap; place: not pinned, Kept places it. */
async function submit(how: 'normal' | 'anyway' | 'place' = 'normal') {
  const seconds = parseEffort(effort.value)
  if (!title.value.trim()) return
  if (seconds === null) {
    error.value = t('add.effortUnclear')
    return
  }
  const pinned = pin.value && how !== 'place'
  if (pinned && !pinAt.value) {
    error.value = t('add.pinUnclear')
    return
  }
  busy.value = true
  error.value = null
  try {
    const created = await tasksApi.create({
      title: title.value.trim(),
      effortSeconds: seconds,
      horizon: horizon.value,
      deadlineAt: deadline.value ? fromLocalInput(deadline.value, props.timeZone) : undefined,
      notBefore: !pinned && slotFuture ? props.slot!.start : undefined,
      pinAt: pinned ? pinAt.value! : undefined,
      pinAnyway: pinned && how === 'anyway' ? true : undefined,
      tags: tags.value.split(',').map((x) => x.trim()).filter(Boolean),
      planNow: true,
    })
    emit('added', created.title, created.undo ?? null)
  } catch (e) {
    const overlaps = e instanceof ApiError && e.status === 409 ? (e.body as { overlaps?: Overlap[] } | undefined)?.overlaps : undefined
    if (overlaps?.length) clash.value = overlaps
    else error.value = e instanceof ApiError && e.status === 400 ? Object.values(e.fieldErrors)[0]?.[0] ?? t('add.failed') : t('add.failed')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="scrim" @click.self="emit('close')">
    <form class="dlg" role="dialog" aria-modal="true" aria-labelledby="add-title" @submit.prevent="submit()">
      <div>
        <h2 id="add-title" class="dlg-title">{{ t('add.title') }}</h2>
        <div class="s">{{ hint }}</div>
      </div>
      <label class="field">{{ t('add.what') }}<input ref="titleInput" v-model="title" required maxlength="300" :placeholder="t('add.whatPlaceholder')" /></label>
      <div class="row">
        <label class="field">{{ t('add.effort') }}<input v-model="effort" required :placeholder="t('add.effortPlaceholder')" /></label>
        <label class="field">
          {{ t('add.horizon') }}
          <select v-model="horizon">
            <option value="today">{{ t('add.horizons.today') }}</option>
            <option value="thisWeek">{{ t('add.horizons.thisWeek') }}</option>
            <option value="whenThereIsRoom">{{ t('add.horizons.whenThereIsRoom') }}</option>
          </select>
        </label>
      </div>
      <div class="row">
        <label class="field">{{ t('add.deadline') }}<input v-model="deadline" type="datetime-local" /></label>
        <label class="field">{{ t('add.tags') }}<input v-model="tags" :placeholder="t('add.tagsPlaceholder')" /></label>
      </div>
      <label class="check"><input v-model="pin" type="checkbox" />{{ slot ? t('add.pinSlot') : t('add.pickTime') }}</label>
      <div v-if="pin" class="row">
        <label class="field">{{ t('add.pinDate') }}<input v-model="pinDate" type="date" required /></label>
        <label class="field">{{ t('add.pinStart') }}<input v-model="pinTime" type="time" step="300" required /></label>
      </div>
      <div v-if="clash && clashText" class="clash" role="alert">
        <p class="s">{{ clashText }}</p>
        <div class="chips">
          <button class="btn sm" type="button" :disabled="busy" @click="submit('anyway')">{{ t('add.pinAnyway', { what: overlapWhat(clash, t) }) }}</button>
          <button class="btn sm pri" type="button" :disabled="busy" @click="submit('place')">{{ t('add.letKeptPlace') }}</button>
        </div>
      </div>
      <p v-if="error" class="error s" role="alert">{{ error }}</p>
      <div class="buttons">
        <button class="btn" type="button" @click="emit('close')">{{ t('move.cancel') }}</button>
        <button v-if="!clash" class="btn pri" type="submit" :disabled="busy || !title.trim()">{{ t('add.submit') }}</button>
      </div>
    </form>
  </div>
</template>

<style scoped>
.scrim { position: fixed; inset: 0; z-index: 45; background: rgba(24, 24, 27, 0.45); display: flex; align-items: safe center; justify-content: center; padding: 16px; box-sizing: border-box; overflow-y: auto; }
.dlg { background: var(--surface); border-radius: 16px; inline-size: 100%; max-inline-size: 520px; padding: 28px; box-sizing: border-box; display: flex; flex-direction: column; gap: 16px; box-shadow: 0 20px 48px rgba(0, 0, 0, 0.18); }
.dlg-title { margin: 0 0 4px; font-size: 20px; letter-spacing: -0.01em; }
.buttons { display: flex; gap: 8px; justify-content: flex-end; }
.check { display: flex; align-items: center; gap: 8px; font-size: 13px; }
.clash { display: flex; flex-direction: column; gap: 8px; padding: 12px; border-radius: var(--radius-sm); background: var(--risk-bg); color: var(--risk-ink); }
.clash .s { margin: 0; color: inherit; }
.clash .chips { gap: 8px; }
</style>
