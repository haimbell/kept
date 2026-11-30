<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { Weekday } from '../../api/member'
import { weekStartApi, type WeekStart } from '../../api/weekStart'
import { useMyWeek } from '../../composables/useMyWeek'
import { weekdayName, weekdays } from '../../lib/weekdays'

/**
 * Hours and working days (design: D · Today only, My settings): the days and hours Kept plans inside, and the time
 * zone they're in. The same fields as the wizard's "Your week", editable any time. Also the day your week starts on:
 * the company's unless you work where the week starts on another day.
 */
const { t, locale } = useI18n()
const week = useMyWeek()
const { form, errors } = week
const start = ref<WeekStart | null>(null)
// '' is "as the company".
const startsOn = ref<Weekday | ''>('')
onMounted(async () => {
  await week.load()
  try {
    start.value = await weekStartApi.get()
    startsOn.value = start.value.mine ?? ''
  } catch {
    // The field stays hidden; hours still save.
  }
})

async function save() {
  if (!(await week.save()) || !start.value || (startsOn.value || null) === start.value.mine) return
  try {
    start.value = await weekStartApi.setMine(startsOn.value || null)
  } catch {
    week.saved.value = false
    week.saveFailed.value = true
  }
}

const order: Weekday[] = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday']
// 2026-11-29 is a Sunday: weekday names come from it.
const dayName = (d: Weekday, style: 'short' | 'long' = 'short') =>
  new Intl.DateTimeFormat(locale.value, { weekday: style, timeZone: 'UTC' }).format(new Date(Date.UTC(2026, 10, 29 + order.indexOf(d))))
function toggle(day: Weekday) {
  form.days = form.days.includes(day) ? form.days.filter((d) => d !== day) : order.filter((d) => d === day || form.days.includes(d))
}
const timeZones = computed(() => {
  const all = Intl.supportedValuesOf('timeZone')
  return !form.timeZone || all.includes(form.timeZone) ? all : [form.timeZone, ...all]
})
</script>

<template>
  <p v-if="week.failed.value" class="card error" role="alert">{{ t('settings.loadFailed') }} <button class="link" type="button" @click="week.load">{{ t('common.retry') }}</button></p>
  <p v-else-if="!week.loaded.value" class="muted">{{ t('common.loading') }}</p>
  <form v-else class="card mine" @submit.prevent="save">
    <div>
      <h2 class="h2">{{ t('settings.hours') }}</h2>
      <p class="s">{{ t('settings.hoursLead') }}</p>
    </div>
    <fieldset class="field">
      <legend>{{ t('setup.wizard.week.days') }}</legend>
      <div class="days">
        <button v-for="d in order" :key="d" type="button" class="day" :class="{ on: form.days.includes(d) }" :aria-pressed="form.days.includes(d)" :aria-label="dayName(d, 'long')" @click="toggle(d)">{{ dayName(d) }}</button>
      </div>
      <small v-if="errors.days" class="error">{{ errors.days[0] }}</small>
    </fieldset>
    <div class="row">
      <label class="field">{{ t('setup.wizard.week.start') }}<input v-model="form.start" type="time" required dir="ltr" /></label>
      <label class="field">{{ t('setup.wizard.week.end') }}<input v-model="form.end" type="time" required dir="ltr" /></label>
      <label class="field">{{ t('setup.wizard.week.timeZone') }}
        <select v-model="form.timeZone" dir="ltr"><option v-for="z in timeZones" :key="z" :value="z">{{ z }}</option></select>
      </label>
    </div>
    <small v-if="errors.start" class="error">{{ errors.start[0] }}</small>
    <small v-if="errors.timeZone" class="error">{{ errors.timeZone[0] }}</small>
    <label v-if="start" class="field">{{ t('settings.weekStartsOn') }}
      <select v-model="startsOn">
        <option value="">{{ t('settings.weekStartsOnCompany', { day: weekdayName(start.organisationInUse, locale) }) }}</option>
        <option v-for="d in weekdays" :key="d" :value="d">{{ weekdayName(d, locale) }}</option>
      </select>
      <small class="s">{{ t('settings.weekStartsOnHint') }}</small>
    </label>
    <div class="acts">
      <button class="btn pri" type="submit" :disabled="week.saving.value">{{ t('settings.save') }}</button>
      <span v-if="week.saved.value" class="s ok" role="status">{{ t('settings.saved') }}</span>
      <span v-if="week.saveFailed.value" class="s error" role="alert">{{ t('settings.saveFailed') }}</span>
    </div>
  </form>
</template>

<style scoped>
.mine { max-inline-size: 720px; padding: 24px; display: flex; flex-direction: column; gap: 18px; }
.h2 { margin: 0; font-size: 18px; }
.mine .s { margin: 4px 0 0; }
.days { display: flex; flex-wrap: wrap; gap: 6px; }
.day { display: inline-flex; align-items: center; justify-content: center; min-inline-size: 52px; block-size: 36px; border-radius: var(--radius-sm); border: 1px solid var(--line-2); font: inherit; font-size: 13px; cursor: pointer; background: var(--surface); color: var(--ink); }
.day.on { background: var(--accent); color: var(--on-accent); border-color: var(--accent); }
.acts { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; }
.acts .s { margin: 0; }
.ok { color: var(--ok-ink); }
</style>
