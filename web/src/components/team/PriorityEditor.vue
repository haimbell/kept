<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { teamApi, type Horizon } from '../../api/team'

/**
 * Person screen: the horizon and rank of one piece of work the manager gave this person (a named block on their week).
 * Saving pins the rank, replans their week and tells them; their own work stays busy and isn't theirs to change.
 */
const props = defineProps<{ userId: string; taskId: string; title: string; personName: string }>()
const emit = defineEmits<{ saved: []; close: [] }>()
const { t } = useI18n()

const horizons: Horizon[] = ['today', 'thisWeek', 'whenThereIsRoom']
const horizon = ref<Horizon>('thisWeek')
const rank = ref(50)
const loaded = ref(false)
const busy = ref(false)
const message = ref('')
const error = ref('')

async function load() {
  loaded.value = false
  message.value = ''
  error.value = ''
  try {
    const p = await teamApi.priority(props.userId, props.taskId)
    horizon.value = p.horizon
    rank.value = p.rank
    loaded.value = true
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 404 ? t('person.priority.gone') : t('person.priority.failed')
  }
}
watch(() => props.taskId, load, { immediate: true })

const valid = computed(() => Number.isInteger(rank.value) && rank.value >= 0 && rank.value <= 100)

async function save() {
  if (!valid.value) return
  busy.value = true
  message.value = ''
  error.value = ''
  try {
    await teamApi.setPriority(props.userId, props.taskId, { horizon: horizon.value, rank: rank.value })
    message.value = t('person.priority.saved', { name: props.personName })
    emit('saved')
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 404 ? t('person.priority.gone') : t('person.priority.failed')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="prio">
    <div class="head">
      <span class="t" dir="auto">{{ title }}</span>
      <button class="btn sm" type="button" :aria-label="t('person.priority.close')" @click="emit('close')">✕</button>
    </div>
    <form v-if="loaded" class="form" @submit.prevent="save">
      <label class="field">
        {{ t('person.priority.horizon') }}
        <select v-model="horizon">
          <option v-for="h in horizons" :key="h" :value="h">{{ t(`add.horizons.${h}`) }}</option>
        </select>
      </label>
      <label class="field">
        {{ t('person.priority.rank') }}
        <input v-model.number="rank" type="number" min="0" max="100" step="1" required />
      </label>
      <p class="s hint">{{ t('person.priority.rankHint') }}</p>
      <button class="btn sm pri" type="submit" :disabled="busy || !valid">{{ t('person.priority.save') }}</button>
    </form>
    <p v-if="message" class="s" role="status">{{ message }}</p>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
  </div>
</template>

<style scoped>
.prio { display: flex; flex-direction: column; gap: 10px; }
.head { display: flex; align-items: flex-start; gap: 8px; }
.head .t { flex: 1 1 0; font-weight: 600; }
.form { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 8px 12px; }
.field { display: flex; flex-direction: column; gap: 4px; font-size: 13px; }
.field select, .field input { block-size: 32px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 8px; font: inherit; font-size: 13px; background: var(--surface); }
.field input { inline-size: 80px; }
.hint { flex-basis: 100%; margin: 0; color: var(--faint); }
</style>
