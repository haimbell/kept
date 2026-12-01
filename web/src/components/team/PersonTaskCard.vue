<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { Block } from '../../api/plan'
import SourceChip from '../SourceChip.vue'
import PriorityEditor from './PriorityEditor.vue'
import { formatMinutes, formatTime } from '../../lib/time'

/**
 * Person screen: one of their tasks, as their own task panel shows it (kind, due, effort, where it came from, when it's
 * placed), with what a manager can change: its priority. No Start, Done or Move: those are theirs.
 */
const props = defineProps<{ userId: string; personName: string; timeZone: string; block: Block; fromYou: boolean; pastWindow: boolean }>()
const emit = defineEmits<{ saved: []; close: [] }>()
const { t, locale } = useI18n()

const task = computed(() => props.block.task!)
const when = (iso: string) =>
  `${new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', month: 'short', timeZone: props.timeZone }).format(new Date(iso))} ${formatTime(iso, props.timeZone, locale.value)}`
const placed = computed(() => `${when(props.block.start)}–${formatTime(props.block.end, props.timeZone, locale.value)}`)
const due = computed(() => task.value.deadlineAt ?? task.value.targetAt)
</script>

<template>
  <div class="ptc">
    <div class="ptc-head">
      <h3 class="ptc-t" dir="auto">{{ task.title }}</h3>
      <button class="btn sm" type="button" :aria-label="t('person.priority.close')" @click="emit('close')">✕</button>
    </div>
    <div class="ptc-chips">
      <span class="chip" :class="{ due: task.timeClass === 'deadlineBound' }">{{ t(task.timeClass === 'deadlineBound' ? 'person.plan.deadlineBound' : 'person.plan.flexible') }}</span>
      <span v-if="fromYou" class="chip mine">{{ t('person.week.legendFromYou') }}</span>
      <span v-if="task.waiting" class="chip waiting">{{ t('person.plan.waitingFor', { name: personName }) }}</span>
      <span v-if="pastWindow" class="chip warn">{{ t('week.pastWindow') }}</span>
    </div>
    <div class="kv"><span class="muted">{{ t('person.plan.placed') }}</span><span>{{ placed }}</span></div>
    <div v-if="due" class="kv"><span class="muted">{{ t('person.plan.due') }}</span><span>{{ when(due) }}</span></div>
    <div class="kv"><span class="muted">{{ t('person.plan.effort') }}</span><span>{{ formatMinutes(Math.round(task.effortSeconds / 60), locale) }}</span></div>
    <div v-if="task.sources.length" class="kv"><span class="muted">{{ t('person.plan.source') }}</span><span class="ptc-src"><SourceChip v-for="(s, i) in task.sources" :key="i" :source="s" /></span></div>
    <div v-if="task.tags.length" class="kv"><span class="muted">{{ t('person.plan.tags') }}</span><span class="ptc-src"><span v-for="tag in task.tags" :key="tag" class="tg">{{ tag }}</span></span></div>
    <p class="ch ptc-prio">{{ t('person.priority.title') }}</p>
    <PriorityEditor headless :user-id="userId" :task-id="task.id" :title="task.title" :person-name="personName" @saved="emit('saved')" @close="emit('close')" />
  </div>
</template>

<style scoped>
.ptc { display: flex; flex-direction: column; gap: 6px; }
.ptc-chips { display: flex; flex-wrap: wrap; gap: 6px; margin-block-end: 4px; }
.chip.mine { background: var(--accent-soft); color: var(--accent); }
.kv { display: flex; justify-content: space-between; gap: 12px; padding: 6px 0; font-size: 13px; border-block-start: 1px solid var(--line-soft); }
.kv > span:last-child { text-align: end; }
.ptc-src { display: flex; flex-wrap: wrap; gap: 4px; justify-content: flex-end; }
.ptc-head { display: flex; align-items: flex-start; gap: 8px; }
.ptc-t { flex: 1 1 0; min-inline-size: 0; margin: 0; font-size: 17px; letter-spacing: -0.01em; }
.ptc-prio { margin: 12px 0 0; }
</style>
