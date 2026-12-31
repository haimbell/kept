<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { memberApi, type DoesntFit, type DoesntFitAnswer } from '../../api/member'
import { teamApi } from '../../api/team'
import { formatTime, todayIn } from '../../lib/time'

/**
 * Work you gave someone that can't be done in its time frame (#200): why, and your three choices: plan it at the date
 * Kept suggests, on another date, or give it to someone else. It has no time until you choose. Shown in Needs attention
 * and right after assigning. A choice that doesn't work either asks again, about the new date or person.
 */
const props = defineProps<{ item: DoesntFit }>()
const emit = defineEmits<{ changed: [still: boolean] }>()
const { t, locale } = useI18n()

/** The question as it stands: the one given, or the new one an answer led to. */
const again = ref<DoesntFit | null>(null)
const now = computed(() => (again.value && again.value.at >= props.item.at ? again.value : props.item))
const step = ref<'choose' | 'date' | 'person'>('choose')
const date = ref('')
const person = ref('')
const people = ref<{ id: string; name: string }[] | null>(null)
const busy = ref(false)
const error = ref('')

const day = (options: Intl.DateTimeFormatOptions) => new Intl.DateTimeFormat(locale.value, { weekday: 'long', day: 'numeric', month: 'long', ...options })
const suggestedDay = computed(() => (now.value.suggested ? day({ timeZone: now.value.timeZone }).format(new Date(now.value.suggested.start)) : ''))
const suggestedAt = computed(() => (now.value.suggested ? `${suggestedDay.value}, ${formatTime(now.value.suggested.start, now.value.timeZone, locale.value)}` : ''))
const frame = computed(() =>
  now.value.frame === 'by' ? t('attention.doesntFit.by', { when: day({ timeZone: now.value.timeZone }).format(new Date(now.value.frameEnd)) }) : t(`attention.doesntFit.${now.value.frame}`))
const why = computed(() =>
  now.value.awayUntil
    ? t('attention.doesntFit.away', { name: now.value.person, until: day({ timeZone: 'UTC' }).format(new Date(`${now.value.awayUntil}T00:00:00Z`)), frame: frame.value })
    : t('attention.doesntFit.noRoom', { name: now.value.person, frame: frame.value }))

async function giveTo() {
  step.value = 'person'
  error.value = ''
  if (people.value) return
  try {
    people.value = await teamApi.people()
  } catch {
    error.value = t('attention.failed')
  }
}

async function answer(choice: DoesntFitAnswer) {
  busy.value = true
  error.value = ''
  try {
    const result = await memberApi.answerDoesntFit(now.value.id, choice)
    again.value = result.stillDoesntFit
    step.value = 'choose'
    if (result.stillDoesntFit) error.value = t('attention.doesntFit.still')
    emit('changed', !!result.stillDoesntFit)
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 400 ? Object.values(e.fieldErrors)[0]?.[0] ?? t('attention.failed') : t('attention.failed')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="fit">
    <div class="t big-t">{{ now.title }}</div>
    <div class="s">{{ why }} {{ now.suggested ? t('attention.doesntFit.suggest', { when: suggestedAt }) : t('attention.doesntFit.noSuggest') }}</div>
    <p v-if="error" class="error s" role="alert">{{ error }}</p>
    <div v-if="step === 'choose'" class="acts">
      <button v-if="now.suggested" class="btn pri" type="button" :disabled="busy" @click="answer({ answer: 'planThen' })">{{ t('attention.doesntFit.plan', { when: suggestedDay }) }}</button>
      <button class="btn" type="button" :disabled="busy" @click="step = 'date'">{{ t('attention.doesntFit.pick') }}</button>
      <button class="btn" type="button" :disabled="busy" @click="giveTo">{{ t('attention.doesntFit.give') }}</button>
    </div>
    <form v-else-if="step === 'date'" class="acts" @submit.prevent="answer({ answer: 'pickDate', date })">
      <label class="fld">{{ t('attention.doesntFit.date') }}<input v-model="date" type="date" required :min="todayIn(now.timeZone)" /></label>
      <button class="btn pri" type="submit" :disabled="busy || !date">{{ t('attention.doesntFit.planIt') }}</button>
      <button class="btn" type="button" @click="step = 'choose'">{{ t('attention.cancel') }}</button>
    </form>
    <form v-else class="acts" @submit.prevent="answer({ answer: 'giveTo', personId: person })">
      <label class="fld">
        {{ t('attention.doesntFit.person') }}
        <select v-model="person" required>
          <option value="" disabled>{{ t('team.assign.pickPerson') }}</option>
          <option v-for="p in (people ?? []).filter((x) => x.id !== now.personId)" :key="p.id" :value="p.id">{{ p.name }}</option>
        </select>
      </label>
      <button class="btn pri" type="submit" :disabled="busy || !person">{{ t('attention.doesntFit.giveIt') }}</button>
      <button class="btn" type="button" @click="step = 'choose'">{{ t('attention.cancel') }}</button>
    </form>
  </div>
</template>

<style scoped>
.fit { display: flex; flex-direction: column; gap: 12px; }
.fit .s { font-size: 13px; margin: 0; }
.big-t { font-size: 16px; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; align-items: flex-end; margin: 0; }
.fld { display: flex; flex-direction: column; gap: 4px; font-size: 12px; font-weight: 500; color: var(--ink-2); }
.fld input, .fld select { block-size: 36px; min-inline-size: 180px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 10px; font: inherit; font-size: 14px; color: var(--ink); background: var(--surface); box-sizing: border-box; }
</style>
