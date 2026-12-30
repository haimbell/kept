<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { memberApi, moveReasonCodes, type MoveReasonCode, type TaskPanel } from '../../api/member'
import { planApi, type DayView, type UndoOffer } from '../../api/plan'
import { formatSlot, fromLocalInput, moveSlots, type MoveSlot } from '../../lib/moveSlots'
import { addDays, formatTime, todayIn } from '../../lib/time'

/**
 * Move a task (design: MoveReason). Inside the company's window it moves anywhere, no reason asked. Past it the
 * move still happens, but a one-tap reason comes first and the manager sees it with the new time.
 */
const props = defineProps<{ panel: TaskPanel; timeZone: string }>()
const emit = defineEmits<{ close: []; moved: [title: string, undo: UndoOffer | null] }>()
const { t, locale } = useI18n()

const slots = ref<MoveSlot[]>([])
const choice = ref<string>('')
const custom = ref('')
const reason = ref<MoveReasonCode>('outOfOffice')
const note = ref('')
const busy = ref(false)
const error = ref<string | null>(null)
const nowIso = new Date().toISOString()

onMounted(async () => {
  window.addEventListener('keydown', onKey)
  const today = todayIn(props.timeZone)
  const weeks = await Promise.all([planApi.week(today), planApi.week(addDays(today, 7))].map((p) => p.catch(() => null)))
  const days: DayView[] = weeks.flatMap((w) => w?.days ?? [])
  slots.value = moveSlots(days, {
    now: nowIso,
    minutes: props.panel.remainingMinutes,
    minBlockMinutes: props.panel.minBlockMinutes,
    windowEnd: props.panel.windowEnd,
    exclude: props.panel.planned,
    limit: 10,
  })
  choice.value = slots.value[0]?.start ?? 'custom'
})
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
function onKey(e: KeyboardEvent) {
  if (e.key === 'Escape') emit('close')
}

const selected = computed<{ start: string; minutes: number } | null>(() => {
  if (choice.value === 'custom') {
    if (!custom.value) return null
    return { start: fromLocalInput(custom.value, props.timeZone), minutes: props.panel.remainingMinutes }
  }
  const slot = slots.value.find((s) => s.start === choice.value)
  return slot ? { start: slot.start, minutes: slot.minutes } : null
})

const windowEnd = computed(() => (props.panel.windowEnd ? Date.parse(props.panel.windowEnd) : null))
const pastWindow = computed(() => {
  if (!selected.value || windowEnd.value === null) return false
  return Date.parse(selected.value.start) + selected.value.minutes * 60_000 > windowEnd.value
})

const time = (i: string) => formatTime(i, props.timeZone, locale.value)
const when = (i: string) => (todayIn(props.timeZone, new Date(i)) === todayIn(props.timeZone) ? t('task.todayAt', { time: time(i) }) : formatSlot(i, props.timeZone, locale.value))

const subtitle = computed(() => {
  const p = props.panel
  if (!p.windowEnd) return t('move.noWindow')
  const who = p.policy?.name ?? (p.commitment ? t('move.yourCommitment') : null)
  return [who, t('move.windowEnds', { when: when(p.windowEnd) })].filter(Boolean).join(' · ')
})

// The track: now on the start edge, the window's end and the new time in proportion.
const track = computed(() => {
  if (windowEnd.value === null || !selected.value) return null
  const now = Date.parse(nowIso)
  const target = Date.parse(selected.value.start)
  const span = Math.max(windowEnd.value, target) - now
  if (span <= 0) return null
  const pct = (x: number) => Math.min(100, Math.max(0, ((x - now) / span) * 100))
  return { window: pct(windowEnd.value), pin: Math.min(98, pct(target)) }
})

async function submit() {
  if (!selected.value) return
  busy.value = true
  error.value = null
  try {
    const result = await memberApi.move(props.panel.id, {
      start: selected.value.start,
      minutes: selected.value.minutes,
      reasonCode: pastWindow.value ? reason.value : undefined,
      note: pastWindow.value && note.value.trim() ? note.value.trim() : undefined,
    })
    emit('moved', props.panel.title, result.undo ?? null)
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 400 ? Object.values(e.fieldErrors)[0]?.[0] ?? t('move.failed') : t('move.failed')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="scrim" @click.self="emit('close')">
    <div class="dlg" role="dialog" aria-modal="true" aria-labelledby="mv-title">
      <div>
        <h2 id="mv-title" class="dlg-title">{{ t('move.title', { title: panel.title }) }}</h2>
        <div class="s">{{ subtitle }}</div>
      </div>

      <label class="field">
        {{ t('move.newTime') }}
        <select v-model="choice">
          <option v-for="slot in slots" :key="slot.start" :value="slot.start">
            {{ when(slot.start) }}{{ slot.insideWindow && panel.windowEnd ? ` ${t('move.insideWindow')}` : '' }}
          </option>
          <option value="custom">{{ t('move.pickTime') }}</option>
        </select>
      </label>
      <label v-if="choice === 'custom'" class="field">
        {{ t('move.pickTime') }}
        <input v-model="custom" type="datetime-local" />
      </label>

      <div v-if="track" class="win" :aria-label="t('move.window')">
        <div class="track"><div class="in" :style="{ inlineSize: `${track.window}%` }"></div><div class="pin" :style="{ insetInlineStart: `${track.pin}%` }"></div></div>
        <div class="legend-row s">
          <span>{{ t('move.now') }}</span>
          <span class="win-end">{{ t('move.windowEndsShort', { time: time(panel.windowEnd!) }) }}</span>
          <span v-if="selected" :class="{ late: pastWindow }">{{ when(selected.start) }}</span>
        </div>
      </div>

      <template v-if="pastWindow">
        <div class="warn" role="note">{{ t('move.pastWarning') }}</div>
        <fieldset class="field">
          <legend>{{ t('move.reason') }}</legend>
          <div class="pills">
            <label v-for="code in moveReasonCodes" :key="code" class="pill" :class="{ on: reason === code }">
              <input v-model="reason" type="radio" name="move-reason" :value="code" />{{ t(`task.reasons.${code}`) }}
            </label>
          </div>
        </fieldset>
        <label class="field">
          {{ reason === 'other' ? t('move.noteRequired') : t('move.note') }}
          <input v-model="note" type="text" maxlength="300" :placeholder="t('move.notePlaceholder')" :required="reason === 'other'" />
        </label>
      </template>

      <p v-if="error" class="error s" role="alert">{{ error }}</p>
      <div class="buttons">
        <button class="btn" type="button" @click="emit('close')">{{ t('move.cancel') }}</button>
        <button class="btn pri" type="button" :disabled="busy || !selected || (pastWindow && reason === 'other' && !note.trim())" @click="submit">
          {{ pastWindow ? t('move.moveWithReason') : t('move.move') }}
        </button>
      </div>
      <div class="s foot">{{ t('move.insideHint') }}</div>
    </div>
  </div>
</template>

<style scoped>
.scrim { position: fixed; inset: 0; z-index: 45; background: rgba(24, 24, 27, 0.45); display: flex; align-items: safe center; justify-content: center; padding: 16px; box-sizing: border-box; overflow-y: auto; }
.dlg { background: var(--surface); border-radius: 16px; inline-size: 100%; max-inline-size: 520px; padding: 28px; box-sizing: border-box; display: flex; flex-direction: column; gap: 18px; box-shadow: 0 20px 48px rgba(0, 0, 0, 0.18); }
.dlg-title { margin: 0 0 4px; font-size: 20px; letter-spacing: -0.01em; }
.dlg .s { font-size: 13px; }
.field select, .field input[type='text'], .field input[type='datetime-local'] { block-size: 40px; }
.win { display: flex; flex-direction: column; gap: 8px; padding: 14px; border-radius: 10px; background: #fafafa; border: 1px solid var(--grid); }
.track { position: relative; block-size: 8px; border-radius: 4px; background: var(--line); }
.track .in { position: absolute; inset-inline-start: 0; inset-block: 0; background: var(--accent); border-radius: 4px; }
.track .pin { position: absolute; inset-block-start: -5px; inline-size: 4px; block-size: 18px; border-radius: 2px; background: var(--risk); }
.legend-row { display: flex; justify-content: space-between; gap: 8px; }
.win-end { color: var(--link); font-weight: 500; }
.late { color: var(--risk-ink); font-weight: 500; }
.warn { padding: 12px; border-radius: 10px; background: #fff7ed; border: 1px solid #fed7aa; color: #7c2d12; font-size: 13px; }
.pill { block-size: 36px; padding-inline: 12px; font-size: 13px; }
.pill input { margin: 0; }
.buttons { display: flex; gap: 8px; justify-content: flex-end; }
.buttons .btn { block-size: 40px; padding-inline: 16px; }
.foot { border-block-start: 1px solid var(--grid); padding-block-start: 12px; }
</style>
