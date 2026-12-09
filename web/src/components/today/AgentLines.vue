<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { incomingApi } from '../../api/incoming'
import type { AgentFold, AgentLine } from '../../lib/agentDay'
import Icon from '../Icon.vue'
import { foldLabel, lineState, threadLabel } from './agentText'

/**
 * What waits on you from your agents, folded into one row above the agents' hours (#183): "2 to review · 1 merged". It
 * opens to a line per task: merged (or closed) in GitHub with Mark done, finished and waiting for review, or idle since an
 * earlier day. Mark done confirms Kept's "looks done" suggestion (the same as on Incoming); an agent never marks it done.
 */
const props = defineProps<{ lines: AgentLine[]; fold: AgentFold; timeZone: string; selectedTaskId?: string | null }>()
const emit = defineEmits<{ open: [taskId: string]; changed: [] }>()
const { t, locale } = useI18n()

const open = ref(false)
const busy = ref<string | null>(null)
const failed = ref<string | null>(null)

async function markDone(line: AgentLine) {
  const id = line.run.doneSignalId
  if (!id || busy.value) return
  busy.value = id
  failed.value = null
  try {
    await incomingApi.confirmDone(id)
    emit('changed')
  } catch {
    failed.value = id
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <div v-if="lines.length" class="agent-fold" :class="{ open }">
    <button type="button" class="fold-h" :aria-expanded="open" aria-controls="agent-fold-list" @click="open = !open">
      <Icon name="bot" class="ic" />
      <span class="fold-sum"><span class="sr-only">{{ t('today.agents.foldLabel') }}: </span>{{ foldLabel(props.fold, t) }}</span>
      <span class="caret" aria-hidden="true"></span>
    </button>
    <ul v-if="open" id="agent-fold-list" class="agent-lines">
      <li v-for="l in lines" :key="l.run.id" :class="l.kind">
        <button type="button" class="al" :class="{ selected: l.run.taskId === props.selectedTaskId }" @click="emit('open', l.run.taskId)">
          <span class="t" dir="auto">{{ l.run.taskTitle }}</span>
          <span class="st">{{ lineState(l, timeZone, locale, t) }}</span>
          <span class="sr-only">, {{ threadLabel(l.run) }}</span>
        </button>
        <button v-if="l.run.doneSignalId" type="button" class="btn sm pri" :disabled="busy === l.run.doneSignalId" @click="markDone(l)">{{ t('today.agents.markDone') }}</button>
        <p v-if="failed && failed === l.run.doneSignalId" class="err" role="alert">{{ t('today.agents.markFailed') }}</p>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.agent-fold { margin: 0 0 8px; border: 1px solid var(--line); border-radius: 6px; background: var(--surface); }
.fold-h { inline-size: 100%; display: flex; align-items: center; gap: 6px; min-block-size: 28px; padding: 2px 8px; border: 0; border-radius: 6px; background: none; font: inherit; font-size: 12px; color: var(--ink-2); text-align: start; cursor: pointer; }
.fold-h:hover { box-shadow: 0 0 0 3px var(--focus); }
.fold-h .ic { flex: none; inline-size: 14px; block-size: 14px; color: var(--faint); }
.fold-h .fold-sum { flex: 1 1 auto; min-inline-size: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-weight: 500; }
.caret { flex: none; inline-size: 0; block-size: 0; border-inline: 4px solid transparent; border-block-start: 5px solid var(--faint); transition: transform 0.15s; }
.open .caret { transform: rotate(180deg); }
.agent-lines { list-style: none; margin: 0; padding: 4px; display: flex; flex-direction: column; gap: 4px; border-block-start: 1px solid var(--line-soft); }
.agent-lines li { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
.al { flex: 1 1 0; min-inline-size: 0; display: flex; align-items: center; gap: 6px; min-block-size: 28px; padding: 2px 8px; border-radius: 6px; border: 1px dashed var(--line); background: var(--surface); font: inherit; font-size: 12px; color: var(--ink-2); text-align: start; cursor: pointer; }
.al:hover, .al.selected { box-shadow: 0 0 0 3px var(--focus); }
.al .t { flex: 1 1 auto; min-inline-size: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.al .st { flex: none; color: var(--faint); }
.review .al, .merged .al, .closed .al { border-style: solid; border-color: var(--accent-line); background: var(--accent-soft); }
.review .st, .merged .st, .closed .st { color: var(--accent-ink); font-weight: 500; }
.agent-lines .btn { flex: none; block-size: 28px; font-size: 12px; }
.err { flex-basis: 100%; margin: 0; font-size: 12px; color: var(--danger-ink); }
</style>
