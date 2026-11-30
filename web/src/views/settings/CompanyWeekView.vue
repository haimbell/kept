<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { Weekday } from '../../api/member'
import { weekStartApi, type WeekStart } from '../../api/weekStart'
import { weekdayName, weekdays } from '../../lib/weekdays'

/**
 * Company week (Admin): the day weeks start on for everyone. Until an admin picks one it is the company week's first
 * working day (Sunday for Sunday to Thursday). Someone working where the week starts on another day sets their own in
 * My settings → Hours and working days.
 */
const { t, locale } = useI18n()
const start = ref<WeekStart | null>(null)
// '' is "the company week's first working day".
const day = ref<Weekday | ''>('')
const failed = ref(false)
const saving = ref(false)
const saved = ref(false)
const saveFailed = ref(false)

async function load() {
  failed.value = false
  try {
    start.value = await weekStartApi.get()
    day.value = start.value.organisation ?? ''
  } catch {
    failed.value = true
  }
}
onMounted(load)

async function save() {
  saving.value = true
  saved.value = false
  saveFailed.value = false
  try {
    start.value = await weekStartApi.setOrganisation(day.value || null)
    saved.value = true
  } catch {
    saveFailed.value = true
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <p v-if="failed" class="card error" role="alert">{{ t('settings.loadFailed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <p v-else-if="!start" class="muted">{{ t('common.loading') }}</p>
  <form v-else class="card week" @submit.prevent="save">
    <div>
      <h2 class="h2">{{ t('settings.companyWeek') }}</h2>
      <p class="s">{{ t('settings.companyWeekLead') }}</p>
    </div>
    <label class="field">{{ t('settings.weekStartsOn') }}
      <select v-model="day">
        <option value="">{{ t('settings.companyWeekAuto', { day: weekdayName(start.organisationDefault, locale) }) }}</option>
        <option v-for="d in weekdays" :key="d" :value="d">{{ weekdayName(d, locale) }}</option>
      </select>
    </label>
    <div class="acts">
      <button class="btn pri" type="submit" :disabled="saving">{{ t('settings.save') }}</button>
      <span v-if="saved" class="s ok" role="status">{{ t('settings.saved') }}</span>
      <span v-if="saveFailed" class="s error" role="alert">{{ t('settings.saveFailed') }}</span>
    </div>
  </form>
</template>

<style scoped>
.week { max-inline-size: 720px; padding: 24px; display: flex; flex-direction: column; gap: 18px; }
.h2 { margin: 0; font-size: 18px; }
.week .s { margin: 4px 0 0; }
.acts { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; }
.acts .s { margin: 0; }
.ok { color: var(--ok-ink); }
</style>
