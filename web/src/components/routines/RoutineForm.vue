<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { weekdays, type Weekday } from '../../api/member'
import { routinesApi, type Cadence, type Routine } from '../../api/routines'
import { defaultLead, leadChoices, monthDays, ordinal, weekdayName } from '../../lib/routines'

/**
 * Setting up a routine by hand: what, monthly or weekly, the due day, how many days before its task appears, and the
 * effort each time. With userId it is for someone you manage (Person page), who then accepts it once; without it, for
 * yourself. Managers mostly do this through their chatbot (add_routine); this is the same thing in the web app.
 */
const props = defineProps<{ userId?: string; personName?: string }>()
const emit = defineEmits<{ saved: [Routine]; close: [] }>()
const { t, locale } = useI18n()

const title = ref('')
const cadence = ref<Cadence>('monthly')
const dayOfMonth = ref(1)
const weekday = ref<Weekday>('friday')
const lead = ref(defaultLead('monthly'))
const amount = ref(1)
const unit = ref<'minutes' | 'hours'>('hours')
const busy = ref(false)
const error = ref('')
const done = ref('')

watch(cadence, (c) => (lead.value = defaultLead(c)))
watch([title, cadence, dayOfMonth, weekday, lead, amount, unit], () => (done.value = ''))

const effortMinutes = computed(() => Math.round(Math.max(0, amount.value) * (unit.value === 'hours' ? 60 : 1)))
const ready = computed(() => title.value.trim().length > 0 && effortMinutes.value > 0)

async function save() {
  if (!ready.value) return
  busy.value = true
  error.value = ''
  try {
    const routine = await routinesApi.create({
      title: title.value.trim(),
      cadence: cadence.value,
      dayOfMonth: cadence.value === 'monthly' ? dayOfMonth.value : null,
      weekday: cadence.value === 'weekly' ? weekday.value : null,
      leadDays: lead.value,
      effortMinutes: effortMinutes.value,
      ownerId: props.userId,
    })
    done.value = props.userId ? t('routines.createdFor', { name: props.personName ?? '' }) : t('routines.createdSelf')
    title.value = ''
    emit('saved', routine)
  } catch (e) {
    error.value = e instanceof ApiError ? Object.values(e.fieldErrors).flat().join(' ') || t('routines.failed') : t('routines.failed')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="routine-form" @submit.prevent="save">
    <div class="row">
      <label class="field grow">
        {{ t('routines.what') }}
        <input v-model="title" maxlength="300" required :placeholder="t('routines.whatPlaceholder')" />
      </label>
      <label class="field">
        {{ t('routines.howOften') }}
        <select v-model="cadence">
          <option value="monthly">{{ t('routines.monthly') }}</option>
          <option value="weekly">{{ t('routines.weekly') }}</option>
        </select>
      </label>
    </div>
    <div class="row">
      <label class="field">
        {{ t('routines.dueBy') }}
        <select v-if="cadence === 'monthly'" v-model.number="dayOfMonth">
          <option v-for="d in monthDays" :key="d" :value="d">{{ t('routines.dayOfMonth', { day: ordinal(d, locale) }) }}</option>
        </select>
        <select v-else v-model="weekday">
          <option v-for="d in weekdays" :key="d" :value="d">{{ weekdayName(d, locale) }}</option>
        </select>
      </label>
      <label class="field">
        {{ t('routines.appears') }}
        <select v-model.number="lead">
          <option v-for="n in leadChoices(cadence)" :key="n" :value="n">{{ n === 0 ? t('routines.onTheDay') : t('routines.leadDays', { n }, n) }}</option>
        </select>
      </label>
      <label class="field">
        {{ t('routines.effort') }}
        <span class="pair">
          <input v-model.number="amount" type="number" min="1" max="999" step="1" required />
          <select v-model="unit" :aria-label="t('routines.effort')">
            <option value="minutes">{{ t('team.assign.minutes') }}</option>
            <option value="hours">{{ t('team.assign.hours') }}</option>
          </select>
        </span>
      </label>
    </div>
    <div class="actions">
      <button class="btn pri" type="submit" :disabled="!ready || busy">{{ t('routines.save') }}</button>
      <button class="btn" type="button" @click="emit('close')">{{ t('routines.cancel') }}</button>
    </div>
    <p v-if="done" class="ok" role="status">{{ done }}</p>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
  </form>
</template>

<style scoped>
.routine-form { display: flex; flex-direction: column; gap: 12px; }
.grow { flex: 2 1 260px !important; }
.pair { display: flex; gap: 6px; }
.pair input { inline-size: 90px; }
.pair select { flex: 1 1 auto; }
.actions { display: flex; flex-wrap: wrap; gap: 8px; }
.ok { color: #14532d; margin: 0; font-size: 13px; }
.error { margin: 0; font-size: 13px; }
</style>
