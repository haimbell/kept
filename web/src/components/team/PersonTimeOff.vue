<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { teamApi, type PersonTimeOff, type TimeOff } from '../../api/team'
import { formatTime, todayIn } from '../../lib/time'

/**
 * Person screen: their leave and holidays, upcoming first, then the past few months. Dates only: the server never
 * sends the reason, and back-to-back entries arrive as one stretch.
 */
const props = defineProps<{ userId: string; personName: string }>()
const { t, locale } = useI18n()

const data = ref<PersonTimeOff | null>(null)
const error = ref('')
async function load() {
  error.value = ''
  data.value = null
  try {
    data.value = await teamApi.timeOff(props.userId)
  } catch {
    error.value = t('personFind.timeOff.failed')
  }
}
watch(() => props.userId, load, { immediate: true })

const zone = computed(() => data.value?.timeZone ?? 'UTC')
const today = computed(() => todayIn(zone.value))
const upcoming = computed(() => data.value?.periods.filter((p) => p.to >= today.value) ?? [])
const past = computed(() => (data.value?.periods.filter((p) => p.to < today.value) ?? []).reverse())

const date = (d: string) => new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(`${d}T00:00:00Z`))
const time = (iso: string) => formatTime(iso, zone.value, locale.value)
function range(p: TimeOff) {
  if (!p.wholeDays && p.from === p.to) return t('personFind.timeOff.hours', { date: date(p.from), from: time(p.start), to: time(p.end) })
  return p.from === p.to ? date(p.from) : t('personFind.timeOff.range', { from: date(p.from), to: date(p.to) })
}
const days = (p: TimeOff) => Math.round((Date.parse(`${p.to}T00:00:00Z`) - Date.parse(`${p.from}T00:00:00Z`)) / 86_400_000) + 1
const now = (p: TimeOff) => p.from <= today.value && p.to >= today.value
</script>

<template>
  <div class="pto">
    <p v-if="error" class="error" role="alert">{{ error }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!data" class="s">{{ t('common.loading') }}</p>
    <template v-else>
      <p v-if="!data.periods.length" class="s">{{ t('personFind.timeOff.none', { name: personName, from: date(data.from), to: date(data.to) }) }}</p>
      <template v-else>
        <p class="s pto-head">{{ t('personFind.timeOff.upcoming') }}</p>
        <p v-if="!upcoming.length" class="s">{{ t('personFind.timeOff.noneUpcoming') }}</p>
        <ul v-else class="pto-list">
          <li v-for="p in upcoming" :key="p.start">
            <span class="pto-when">{{ range(p) }}</span>
            <span v-if="now(p)" class="chip accent">{{ t('personFind.timeOff.now') }}</span>
            <span v-else-if="p.wholeDays" class="s">{{ t('personFind.timeOff.days', { n: days(p) }, days(p)) }}</span>
          </li>
        </ul>
        <details v-if="past.length" class="pto-past">
          <summary class="s">{{ t('personFind.timeOff.past', { n: past.length }, past.length) }}</summary>
          <ul class="pto-list">
            <li v-for="p in past" :key="p.start">
              <span class="pto-when">{{ range(p) }}</span>
              <span v-if="p.wholeDays" class="s">{{ t('personFind.timeOff.days', { n: days(p) }, days(p)) }}</span>
            </li>
          </ul>
        </details>
      </template>
    </template>
  </div>
</template>

<style scoped>
.pto-head { margin: 0 0 4px; font-weight: 600; }
.pto-list { list-style: none; margin: 0; padding: 0; }
.pto-list li { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; padding: 6px 0; border-block-start: 1px solid var(--grid); }
.pto-when { flex: 1 1 160px; font-size: 13px; }
.pto-past { margin-block-start: 8px; }
.pto-past summary { cursor: pointer; }
</style>
