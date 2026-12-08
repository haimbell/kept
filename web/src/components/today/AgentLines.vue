<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { AgentLine } from '../../lib/agentDay'
import Icon from '../Icon.vue'
import { lineState, threadLabel } from './agentText'

/** Runs that did nothing this day, one small line each above the agents' hours: idle since an earlier day, or finished earlier and waiting for review. */
const props = defineProps<{ lines: AgentLine[]; timeZone: string; selectedTaskId?: string | null }>()
const emit = defineEmits<{ open: [taskId: string] }>()
const { t, locale } = useI18n()
</script>

<template>
  <ul v-if="lines.length" class="agent-lines">
    <li v-for="l in lines" :key="l.run.id">
      <button type="button" class="al" :class="[l.kind, { selected: l.run.taskId === props.selectedTaskId }]" @click="emit('open', l.run.taskId)">
        <Icon name="bot" class="ic" />
        <span class="t" dir="auto">{{ l.run.taskTitle }}</span>
        <span class="st">{{ lineState(l, timeZone, locale, t) }}</span>
        <span class="sr-only">, {{ threadLabel(l.run) }}</span>
      </button>
    </li>
  </ul>
</template>

<style scoped>
.agent-lines { list-style: none; margin: 0 0 8px; padding: 0; display: flex; flex-direction: column; gap: 4px; }
.al { position: relative; inline-size: 100%; display: flex; align-items: center; gap: 6px; min-block-size: 28px; padding: 2px 8px; border-radius: 6px; border: 1px dashed var(--line); background: var(--surface); font: inherit; font-size: 12px; color: var(--ink-2); text-align: start; cursor: pointer; }
.al:hover, .al.selected { box-shadow: 0 0 0 3px var(--focus); }
.al .ic { flex: none; inline-size: 14px; block-size: 14px; color: var(--faint); }
.al .t { flex: 1 1 auto; min-inline-size: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.al .st { flex: none; color: var(--faint); }
.al.review { border-style: solid; border-color: var(--accent-line); background: var(--accent-soft); }
.al.review .st { color: var(--accent-ink); font-weight: 500; }
</style>
