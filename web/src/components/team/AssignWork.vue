<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { planApi, type FitView } from '../../api/plan'
import type { PersonRef } from '../../api/team'
import { tasksApi } from '../../api/tasks'
import type { DoesntFit } from '../../api/member'
import DoesntFitCard from '../attention/DoesntFitCard.vue'
import { useUndo } from '../../composables/useUndo'
import { formatMinutes, formatTime } from '../../lib/time'

/**
 * "Does it fit?" before assigning work (main flow 1): a dry run of the person's week through POST /api/plan/fit,
 * then the task is created for them with the manager's estimate. They accept it with their own.
 */
const props = defineProps<{
  /** Fixed person (Person page); otherwise pick from people (Team page). */
  userId?: string
  people?: PersonRef[]
  personName?: string
  timeZone: string
}>()
const emit = defineEmits<{ assigned: []; close: [] }>()
const { t, locale } = useI18n()

const who = ref(props.userId ?? '')
const title = ref('')
const amount = ref(1)
const unit = ref<'minutes' | 'hours'>('hours')
const by = ref('')
const fit = ref<FitView | null>(null)
const busy = ref(false)
const error = ref('')
/** What was just assigned can't be done in time: the choice is right here (and in Needs attention). */
const doesntFit = ref<DoesntFit | null>(null)
const undo = useUndo({ reload: async () => emit('assigned') })

const effortSeconds = computed(() => Math.round(Math.max(0, amount.value) * (unit.value === 'hours' ? 3600 : 60)))
const deadline = computed(() => (by.value ? new Date(by.value).toISOString() : undefined))
const ready = computed(() => !!who.value && title.value.trim().length > 0 && effortSeconds.value > 0)
const name = computed(() => props.people?.find((p) => p.id === who.value)?.name ?? props.personName ?? '')

watch([who, title, amount, unit, by], () => {
  fit.value = null
  doesntFit.value = null
  undo.dismiss()
})

const when = (iso: string) =>
  new Intl.DateTimeFormat(locale.value, { weekday: 'short', timeZone: props.timeZone }).format(new Date(iso)) + ' ' + formatTime(iso, props.timeZone, locale.value)

const placement = computed(() => {
  const p = fit.value?.placement ?? []
  return p.length ? `${when(p[0]!.start)}–${formatTime(p[p.length - 1]!.end, props.timeZone, locale.value)}` : ''
})

async function check() {
  if (!ready.value) return
  busy.value = true
  error.value = ''
  try {
    fit.value = await planApi.fit({ userId: who.value, title: title.value.trim(), effortSeconds: effortSeconds.value, deadlineAt: deadline.value })
  } catch {
    error.value = t('team.error')
  } finally {
    busy.value = false
  }
}

async function assign() {
  if (!ready.value) return
  busy.value = true
  error.value = ''
  try {
    const created = await tasksApi.create({
      title: title.value.trim(),
      ownerId: who.value,
      managerEffortSeconds: effortSeconds.value,
      deadlineAt: deadline.value ?? null,
      timeClass: deadline.value ? 'deadlineBound' : 'flexible',
      splittable: effortSeconds.value > 2 * 3600,
      planNow: true,
    })
    const text = undo.withOthers(t('team.assign.done', { name: name.value }), created.undo)
    title.value = ''
    fit.value = null
    // After the form has cleared: the watch above lets go of the last message.
    await nextTick()
    undo.show(text, created.undo?.moved ? undo.actions(created.undo) : [])
    doesntFit.value = created.doesntFit ?? null
    emit('assigned')
  } catch (e) {
    error.value = e instanceof ApiError ? Object.values(e.fieldErrors).flat().join(' ') || t('team.error') : t('team.error')
  } finally {
    busy.value = false
  }
}
/** Answered: the card goes, unless the new date or person doesn't work either (then it asks again itself). */
async function answered(still: boolean) {
  if (!still) doesntFit.value = null
  emit('assigned')
}
</script>

<template>
  <form class="assign" @submit.prevent="check">
    <div class="row">
      <label v-if="!userId" class="field">
        {{ t('team.assign.who') }}
        <select v-model="who" required>
          <option value="" disabled>{{ t('team.assign.pickPerson') }}</option>
          <option v-for="p in people" :key="p.id" :value="p.id">{{ p.name }}</option>
        </select>
      </label>
      <label class="field grow">
        {{ t('team.assign.task') }}
        <input v-model="title" maxlength="500" required :placeholder="t('team.assign.taskPlaceholder')" />
      </label>
    </div>
    <div class="row">
      <label class="field">
        {{ t('team.assign.effort') }}
        <span class="pair">
          <input v-model.number="amount" type="number" min="1" max="999" step="1" required />
          <select v-model="unit" :aria-label="t('team.assign.effort')">
            <option value="minutes">{{ t('team.assign.minutes') }}</option>
            <option value="hours">{{ t('team.assign.hours') }}</option>
          </select>
        </span>
      </label>
      <label class="field">
        {{ t('team.assign.by') }}
        <input v-model="by" type="datetime-local" />
      </label>
    </div>
    <div class="actions">
      <button class="btn" type="submit" :disabled="!ready || busy">{{ busy && !fit ? t('team.assign.checking') : t('team.assign.check') }}</button>
      <button v-if="fit" class="btn pri" type="button" :disabled="busy" @click="assign">{{ fit.fits ? t('team.assign.submit') : t('team.assign.submitAnyway') }}</button>
      <button class="btn" type="button" @click="emit('close')">{{ t('team.assign.close') }}</button>
    </div>
    <div v-if="fit" class="result" :class="{ bad: !fit.fits }" role="status">
      <template v-if="fit.fits">{{ fit.moves.length ? t('team.assign.fitsMoves', { when: placement }) : t('team.assign.fits', { when: placement }) }}</template>
      <template v-else>{{ t('team.assign.noFit', { missing: formatMinutes(fit.missingMinutes, locale) }) }}</template>
      <ul v-if="fit.moves.length">
        <li v-for="(m, i) in fit.moves" :key="i">
          <template v-if="m.after.length && m.before.length">
            {{ t('team.assign.move', { title: m.title ?? t('team.assign.busyWork'), from: when(m.before[0]!.start), to: when(m.after[0]!.start) }) }}
          </template>
          <template v-else>{{ t('team.assign.moveOut', { title: m.title ?? t('team.assign.busyWork') }) }}</template>
        </li>
      </ul>
    </div>
    <p v-if="undo.toast.value" :class="undo.toast.value.error ? 'error' : 'ok'" role="status">
      {{ undo.toast.value.message }}
      <button v-for="a in undo.toast.value.actions" :key="a.label" class="link" type="button" @click="a.run?.()">{{ a.label }}</button>
    </p>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
  </form>
  <div v-if="doesntFit" class="card asks"><DoesntFitCard :item="doesntFit" @changed="answered" /></div>
</template>

<style scoped>
.assign { display: flex; flex-direction: column; gap: 12px; }
.grow { flex: 2 1 260px !important; }
.pair { display: flex; gap: 6px; }
.pair input { inline-size: 90px; }
.pair select { flex: 1 1 auto; }
.actions { display: flex; flex-wrap: wrap; gap: 8px; }
.asks { margin-block-start: 12px; padding: 16px; }
.result { padding: 10px 14px; border-radius: var(--radius-sm); background: #f0fdf4; color: #14532d; font-size: 13px; }
.result.bad { background: #fff7ed; color: #7c2d12; }
.result ul { margin: 6px 0 0; padding-inline-start: 18px; }
.ok { color: #14532d; margin: 0; font-size: 13px; }
.error { margin: 0; font-size: 13px; }
</style>
