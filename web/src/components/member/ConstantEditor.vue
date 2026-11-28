<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { weekdays, type ConstantVisibility, type Weekday } from '../../api/member'

export interface ConstantForm {
  name: string
  days: Weekday[]
  durationMinutes: number
  windowed: boolean
  windowStart: string
  windowEnd: string
  managerSees: ConstantVisibility
}

/** Add or change one of your constants: when it applies, how much room to keep, and what your manager sees. */
defineProps<{ form: ConstantForm; error: string | null; removable?: boolean }>()
const emit = defineEmits<{ save: []; cancel: []; remove: [] }>()
const { t, locale } = useI18n()
const dayIndex: Record<Weekday, number> = { sunday: 0, monday: 1, tuesday: 2, wednesday: 3, thursday: 4, friday: 5, saturday: 6 }
const dayName = (d: Weekday) => new Intl.DateTimeFormat(locale.value, { weekday: 'short', timeZone: 'UTC' }).format(new Date(Date.UTC(2026, 10, 29 + dayIndex[d])))
</script>

<template>
  <form class="editor" @submit.prevent="emit('save')">
    <div class="row">
      <label class="field">{{ t('constants.name') }}<input v-model="form.name" required maxlength="80" :placeholder="t('constants.namePlaceholder')" /></label>
      <label class="field">{{ t('constants.room') }}<input v-model.number="form.durationMinutes" type="number" min="5" max="480" step="5" required /></label>
    </div>
    <fieldset class="field">
      <legend>{{ t('constants.days') }}</legend>
      <div class="pills">
        <label v-for="d in weekdays" :key="d" class="pill" :class="{ on: form.days.includes(d) }">
          <input v-model="form.days" type="checkbox" :value="d" />{{ dayName(d) }}
        </label>
      </div>
    </fieldset>
    <label class="check"><input v-model="form.windowed" type="checkbox" />{{ t('constants.windowed') }}</label>
    <div v-if="form.windowed" class="row">
      <label class="field">{{ t('constants.from') }}<input v-model="form.windowStart" type="time" required /></label>
      <label class="field">{{ t('constants.to') }}<input v-model="form.windowEnd" type="time" required /></label>
    </div>
    <label class="field">
      {{ t('constants.managerSees') }}
      <select v-model="form.managerSees">
        <option value="name">{{ form.name ? t('calendar.constant', { name: form.name }) : t('constants.sees.name') }}</option>
        <option value="unnamed">{{ t('constants.sees.unnamed') }}</option>
        <option value="busy">{{ t('constants.sees.busy') }}</option>
      </select>
    </label>
    <p v-if="error" class="error s" role="alert">{{ error }}</p>
    <div class="buttons">
      <button v-if="removable" class="btn" type="button" @click="emit('remove')">{{ t('constants.remove') }}</button>
      <span class="spacer"></span>
      <button class="btn" type="button" @click="emit('cancel')">{{ t('move.cancel') }}</button>
      <button class="btn pri" type="submit" :disabled="!form.name.trim() || form.days.length === 0">{{ t('constants.save') }}</button>
    </div>
  </form>
</template>

<style scoped>
.editor { display: flex; flex-direction: column; gap: 14px; padding: 16px 20px; border-block-start: 1px solid var(--line-soft); }
.editor:first-child { border-block-start: 0; }
.pill { block-size: 34px; padding-inline: 10px; font-size: 13px; }
.pill input { margin: 0; }
.check { display: flex; align-items: center; gap: 8px; font-size: 13px; }
.buttons { display: flex; gap: 8px; align-items: center; }
.field select { block-size: 40px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 12px; font: inherit; background: var(--surface); }
</style>
