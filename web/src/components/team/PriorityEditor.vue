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
    <form v-if="loaded" class="pf" @submit.prevent="save">
      <div class="fields">
        <label class="field grow">
          {{ t('person.priority.horizon') }}
          <select v-model="horizon">
            <option v-for="h in horizons" :key="h" :value="h">{{ t(`add.horizons.${h}`) }}</option>
          </select>
        </label>
        <label class="field">
          {{ t('person.priority.rank') }}
          <input v-model.number="rank" class="rank" type="number" min="0" max="100" step="1" required />
        </label>
      </div>
      <p class="s note">{{ t('person.priority.rankHint') }}</p>
      <div><button class="btn sm pri" type="submit" :disabled="busy || !valid">{{ t('person.priority.save') }}</button></div>
    </form>
    <p v-if="message" class="s" role="status">{{ message }}</p>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
  </div>
</template>

<style scoped>
.prio { display: flex; flex-direction: column; gap: 12px; }
.head { display: flex; align-items: center; gap: 8px; }
.head .t { flex: 1 1 0; min-inline-size: 0; }
.pf { display: flex; flex-direction: column; gap: 8px; }
.fields { display: flex; flex-wrap: wrap; gap: 12px; }
.fields .grow { flex: 1 1 140px; }
.rank { inline-size: 88px; }
.note { margin: 0; color: var(--faint); }
</style>
