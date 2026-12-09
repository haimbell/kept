<script setup lang="ts">
import { liveMotion, useLiveChanges } from '../../lib/live'
import { useI18n } from 'vue-i18n'
import type { AgentBar } from '../../lib/agentDay'
import { formatTime } from '../../lib/time'
import { barRange, barState, carriedFrom, prLabel, threadLabel } from './agentText'

/** The My agents calendar at phone width, as rows like the plan's agenda (DayAgenda): one per run's part of the day. */
const props = defineProps<{ bars: AgentBar[]; timeZone: string; now: string | null; selectedTaskId?: string | null }>()
const emit = defineEmits<{ open: [taskId: string] }>()
const { t, locale } = useI18n()
const liveChanged = useLiveChanges(() => props.bars, (b) => b.run.id, (b) => `${b.run.state}|${b.run.finishedAt}|${b.run.pullRequestUrl}`)
</script>

<template>
  <TransitionGroup tag="ol" name="live" :css="liveMotion" class="agenda" :aria-label="t('today.agents.label')">
    <li v-for="b in bars" :key="b.run.id" class="ag" :class="{ 'live-changed': liveChanged.has(b.run.id) }">
      <span class="tm" :class="{ now: b.live }">{{ b.live ? t('today.agents.now') : formatTime(b.start, props.timeZone, locale) }}</span>
      <button type="button" class="ev agent" :class="[barState(b, now, timeZone, locale, t).cls, { selected: b.run.taskId === selectedTaskId }]" @click="emit('open', b.run.taskId)">
        <b dir="auto">{{ b.run.taskTitle }}</b>
        <span class="s">{{ threadLabel(b.run) }} · {{ barRange(b, timeZone, locale, t) }}</span>
        <span class="chips">
          <span class="chip st">{{ barState(b, now, timeZone, locale, t).label }}</span>
          <span v-if="prLabel(b.run, t)" class="chip">{{ prLabel(b.run, t) }}</span>
          <span v-if="b.run.taskOpen && b.run.doneInSource" class="chip done">{{ t(`today.agents.${b.run.doneInSource}`) }}</span>
          <span v-if="!b.run.taskPlanned" class="chip unplanned">{{ t('today.agents.notPlanned') }}</span>
          <span v-if="carriedFrom(b, timeZone, locale, t)" class="chip">{{ carriedFrom(b, timeZone, locale, t) }}</span>
        </span>
      </button>
    </li>
  </TransitionGroup>
</template>

<style scoped>
.agenda { list-style: none; margin: 0; padding: 0; }
.ag { display: flex; gap: 12px; padding-block: 12px; border-block-start: 1px solid var(--line-soft); }
.tm { inline-size: 44px; flex: none; font-size: 13px; color: var(--muted); padding-block-start: 2px; }
.tm.now { color: var(--info); font-weight: 600; }
.ev > * { min-inline-size: 0; overflow-wrap: anywhere; }
.ev { flex: 1 1 0; min-inline-size: 0; border-radius: 10px; padding: 10px 12px; font: inherit; font-size: 14px; display: flex; flex-direction: column; gap: 4px; text-align: start; color: var(--ink); cursor: pointer;
  background: var(--surface); border: 1px solid var(--line); border-inline-start: 3px solid var(--focus-line); }
.ev.selected { box-shadow: 0 0 0 4px var(--focus); }
.ev .s { font-size: 13px; color: var(--ink-2); }
.ev .chips { display: flex; flex-wrap: wrap; gap: 4px; }
.ev.working { border-inline-start-color: var(--info); }
.ev.working .st { background: var(--info-bg); color: var(--info-ink); }
.ev.finished { border-inline-start-color: var(--accent); }
.ev.finished .st { background: var(--accent-soft); color: var(--accent-ink); }
.ev.idle { border-style: dashed; border-inline-start-style: solid; border-inline-start-color: var(--faint); }
.ev .unplanned { background: var(--warn-bg); color: var(--warn-ink); }
.ev .done { background: var(--ok-bg); color: var(--ok-ink); }
</style>
