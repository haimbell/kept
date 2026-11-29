<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { tasksApi, type Horizon } from '../../api/tasks'
import { parseEffort } from '../../lib/duration'
import { fromLocalInput } from '../../lib/moveSlots'
import { formatTime } from '../../lib/time'

/**
 * Add a task: a title, a rough effort and when it matters. Kept places it; nobody picks a slot by hand here.
 * Opened from a free slot ("Add something here"), it starts with that slot's length as the effort, today (or this
 * week) as the horizon, and the slot's start as not-before, so Kept places it there when it is the next thing that fits.
 */
const props = defineProps<{ timeZone: string; slot?: { start: string; minutes: number; today: boolean } | null }>()
const emit = defineEmits<{ close: []; added: [] }>()
const { t, locale } = useI18n()

const title = ref('')
const effort = ref(props.slot ? `${Math.min(props.slot.minutes, 8 * 60)} min` : '30 min')
const horizon = ref<Horizon>(props.slot?.today ? 'today' : 'thisWeek')
const slotHint = props.slot ? t('add.slotHint', { time: formatTime(props.slot.start, props.timeZone, locale.value) }) : null
const deadline = ref('')
const tags = ref('')
const busy = ref(false)
const error = ref<string | null>(null)
const titleInput = ref<HTMLInputElement | null>(null)

function onKey(e: KeyboardEvent) {
  if (e.key === 'Escape') emit('close')
}
onMounted(() => {
  window.addEventListener('keydown', onKey)
  titleInput.value?.focus()
})
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))

async function submit() {
  const seconds = parseEffort(effort.value)
  if (!title.value.trim()) return
  if (seconds === null) {
    error.value = t('add.effortUnclear')
    return
  }
  busy.value = true
  error.value = null
  try {
    await tasksApi.create({
      title: title.value.trim(),
      effortSeconds: seconds,
      horizon: horizon.value,
      deadlineAt: deadline.value ? fromLocalInput(deadline.value, props.timeZone) : undefined,
      notBefore: props.slot && Date.parse(props.slot.start) > Date.now() ? props.slot.start : undefined,
      tags: tags.value.split(',').map((x) => x.trim()).filter(Boolean),
    })
    emit('added')
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 400 ? Object.values(e.fieldErrors)[0]?.[0] ?? t('add.failed') : t('add.failed')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="scrim" @click.self="emit('close')">
    <form class="dlg" role="dialog" aria-modal="true" aria-labelledby="add-title" @submit.prevent="submit">
      <div>
        <h2 id="add-title" class="dlg-title">{{ t('add.title') }}</h2>
        <div class="s">{{ slotHint ?? t('add.hint') }}</div>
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
      <p v-if="error" class="error s" role="alert">{{ error }}</p>
      <div class="buttons">
        <button class="btn" type="button" @click="emit('close')">{{ t('move.cancel') }}</button>
        <button class="btn pri" type="submit" :disabled="busy || !title.trim()">{{ t('add.submit') }}</button>
      </div>
    </form>
  </div>
</template>

<style scoped>
.scrim { position: fixed; inset: 0; z-index: 20; background: rgba(24, 24, 27, 0.45); display: flex; align-items: center; justify-content: center; padding: 16px; box-sizing: border-box; overflow-y: auto; }
.dlg { background: var(--surface); border-radius: 16px; inline-size: 100%; max-inline-size: 520px; padding: 28px; box-sizing: border-box; display: flex; flex-direction: column; gap: 16px; box-shadow: 0 20px 48px rgba(0, 0, 0, 0.18); }
.dlg-title { margin: 0 0 4px; font-size: 20px; letter-spacing: -0.01em; }
.buttons { display: flex; gap: 8px; justify-content: flex-end; }
</style>
