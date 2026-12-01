<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { teamApi, type PersonTask } from '../../api/team'
import { formatTime } from '../../lib/time'

/**
 * Person screen: find any of their tasks by title, any week and whatever it came from, with its status and where it's
 * placed. Private work never matches. Picking an open task opens its priority, like a click on its block.
 */
const props = defineProps<{ userId: string; personName: string; timeZone: string; pickedId?: string | null }>()
const emit = defineEmits<{ pick: [task: { taskId: string; title: string }] }>()
const { t, locale } = useI18n()

const q = ref('')
const results = ref<PersonTask[] | null>(null)
const busy = ref(false)
const error = ref('')
watch(() => props.userId, () => ((q.value = ''), (results.value = null), (error.value = '')))

async function find() {
  const text = q.value.trim()
  if (!text) return
  busy.value = true
  error.value = ''
  try {
    results.value = await teamApi.findTasks(props.userId, text)
  } catch {
    error.value = t('personFind.search.failed')
  } finally {
    busy.value = false
  }
}

const day = (iso: string) => new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', month: 'short', timeZone: props.timeZone }).format(new Date(iso))
const at = (iso: string) => `${day(iso)} ${formatTime(iso, props.timeZone, locale.value)}`
function placed(x: PersonTask) {
  if (x.status === 'done') return x.completedAt ? t('personFind.search.doneOn', { when: day(x.completedAt) }) : ''
  if (x.status === 'dropped') return ''
  return x.nextStart ? t('personFind.search.next', { when: at(x.nextStart) }) : t('personFind.search.notPlaced')
}
const due = (x: PersonTask) => (x.status === 'open' && x.deadlineAt ? t('personFind.search.due', { when: at(x.deadlineAt) }) : '')
</script>

<template>
  <div class="psr">
    <form class="psr-find" role="search" @submit.prevent="find">
      <label class="sr-only" :for="`psr-q-${userId}`">{{ t('personFind.search.label', { name: personName }) }}</label>
      <input :id="`psr-q-${userId}`" v-model="q" type="search" dir="auto" :placeholder="t('personFind.search.placeholder')" />
      <button class="btn sm" type="submit" :disabled="busy || !q.trim()">{{ t('personFind.search.find') }}</button>
    </form>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
    <template v-else-if="results">
      <p v-if="!results.length" class="s" role="status">{{ t('personFind.search.none') }}</p>
      <ul v-else class="psr-list" :aria-label="t('personFind.search.results')">
        <li v-for="x in results" :key="x.taskId">
          <button
            v-if="x.status === 'open'"
            class="psr-pick"
            :class="{ on: pickedId === x.taskId }"
            type="button"
            :aria-pressed="pickedId === x.taskId"
            :aria-label="t('person.priority.open', { title: x.title })"
            @click="emit('pick', { taskId: x.taskId, title: x.title })"
          ><span class="psr-title" dir="auto">{{ x.title }}</span></button>
          <span v-else class="psr-title" dir="auto">{{ x.title }}</span>
          <span class="chip" :class="{ ok: x.status === 'done', accent: x.fromYou && x.status === 'open' }">
            {{ x.fromYou && x.status === 'open' ? t('personFind.search.fromYou') : t(`personFind.search.status.${x.status}`) }}
          </span>
          <span class="s psr-where">{{ [placed(x), due(x)].filter(Boolean).join(' · ') }}</span>
        </li>
      </ul>
    </template>
  </div>
</template>

<style scoped>
.psr { display: flex; flex-direction: column; gap: 8px; }
.psr-find { display: flex; gap: 8px; }
.psr-find input {
  flex: 1 1 0; min-inline-size: 0; block-size: 32px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 8px;
  font: inherit; font-size: 13px; background: var(--surface); color: var(--ink);
}
.psr-find input:focus { outline: none; border-color: var(--accent); }
.psr-list { list-style: none; margin: 0; padding: 0; }
.psr-list li { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 8px; padding: 8px 0; border-block-start: 1px solid var(--grid); }
.psr-title { flex: 1 1 140px; min-inline-size: 0; font-size: 13px; font-weight: 600; }
.psr-pick { all: unset; box-sizing: border-box; display: flex; flex: 1 1 140px; min-inline-size: 0; cursor: pointer; color: var(--accent-ink); }
.psr-pick:hover .psr-title, .psr-pick.on .psr-title { text-decoration: underline; }
.psr-pick:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; border-radius: 4px; }
.psr-where { flex-basis: 100%; }
</style>
