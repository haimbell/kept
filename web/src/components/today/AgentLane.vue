<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { AgentBar } from '../../lib/agentDay'
import { columns, MIN_BLOCK_PX } from '../../lib/calendarLayout'
import { minutesFrom } from '../../lib/time'
import Icon from '../Icon.vue'
import { liveMotion, useLiveChanges } from '../../lib/live'
import { barRange, barState, carriedFrom, prLabel, threadLabel } from './agentText'

/**
 * The My agents lane beside the plan (issue #150): what the person's agents did this day, on the same hours as the plan.
 * A bar per run's part of the day; runs that overlap go side by side. Nothing here takes room in the plan. A bar opens its task.
 */
const props = defineProps<{ bars: AgentBar[]; dayStart: string; timeZone: string; range: [number, number]; hourHeight: number; now: string | null; selectedTaskId?: string | null }>()
const emit = defineEmits<{ open: [taskId: string] }>()
const { t, locale } = useI18n()

const height = computed(() => (props.range[1] - props.range[0]) * props.hourHeight)
const gridHours = computed(() => Array.from({ length: props.range[1] - props.range[0] + 1 }, (_, i) => props.range[0] + i))
const y = (instant: string) => (minutesFrom(props.dayStart, instant) - props.range[0] * 60) * (props.hourHeight / 60)

const positioned = computed(() => {
  const drawn = props.bars
    .filter((b) => y(b.end) > 0 && y(b.start) < height.value)
    .map((bar) => {
      const top = Math.max(0, y(bar.start)) + 1
      const bottom = Math.min(height.value, y(bar.end)) - 1
      return { bar, top, height: Math.max(MIN_BLOCK_PX, bottom - top), col: 0, cols: 1 }
    })
  columns(drawn.map((p) => ({ top: p.top, bottom: p.top + p.height }))).forEach((c, i) => Object.assign(drawn[i]!, c))
  return drawn
})
// A run that started, finished or went idle pulses once (not its heartbeat: the bar just grows).
const liveChanged = useLiveChanges(() => props.bars, (b) => b.run.id, (b) => `${b.run.state}|${b.run.finishedAt}|${b.run.pullRequestUrl}`)
const nowTop = computed(() => {
  if (!props.now) return null
  const v = y(props.now)
  return v >= 0 && v <= height.value ? v : null
})
</script>

<template>
  <div class="cal compact agent-lane" :class="{ 'live-on': liveMotion }" :style="{ blockSize: `${height}px` }" role="list" :aria-label="t('today.agents.label')">
    <div v-for="h in gridHours" :key="h" class="gl" :style="{ insetBlockStart: `${(h - range[0]) * hourHeight}px` }"></div>
    <TransitionGroup name="live" :css="liveMotion">
    <button
      v-for="p in positioned"
      :key="p.bar.run.id"
      type="button"
      role="listitem"
      class="blk agent"
      :class="[barState(p.bar, now, timeZone, locale, t).cls, { col: p.cols > 1, short: p.height < 64, selected: p.bar.run.taskId === selectedTaskId, live: p.bar.live, 'live-changed': liveChanged.has(p.bar.run.id) }]"
      :style="{ insetBlockStart: `${p.top}px`, blockSize: `${p.height}px`, ...(p.cols > 1 ? { '--c': p.col, '--n': p.cols } : {}) }"
      :title="`${barRange(p.bar, timeZone, locale, t)} · ${threadLabel(p.bar.run)}`"
      @click="emit('open', p.bar.run.taskId)"
    >
      <span class="t" dir="auto">{{ p.bar.run.taskTitle }}</span>
      <span class="s"><Icon name="bot" class="ic" />{{ threadLabel(p.bar.run) }} · {{ barRange(p.bar, timeZone, locale, t) }}</span>
      <span class="chips">
        <span class="chip st">{{ barState(p.bar, now, timeZone, locale, t, p.height < 64).label }}</span>
        <span v-if="prLabel(p.bar.run, t)" class="chip pr">{{ prLabel(p.bar.run, t) }}</span>
        <span v-if="p.bar.run.taskOpen && p.bar.run.doneInSource" class="chip done">{{ t(`today.agents.${p.bar.run.doneInSource}`) }}</span>
        <span v-if="!p.bar.run.taskPlanned" class="chip unplanned">{{ t('today.agents.notPlanned') }}</span>
        <span v-if="carriedFrom(p.bar, timeZone, locale, t)" class="chip">{{ carriedFrom(p.bar, timeZone, locale, t) }}</span>
      </span>
    </button>
    </TransitionGroup>
    <div v-if="nowTop !== null" class="now" :style="{ insetBlockStart: `${nowTop}px` }"></div>
  </div>
</template>

<style scoped>
.agent-lane { margin-block: 8px; }
.blk.agent { cursor: pointer; background: var(--surface); border: 1px solid var(--line); border-inline-start: 3px solid var(--focus-line); gap: 4px; }
.blk.agent > * { flex: none; }
.blk.agent .t { font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.blk.agent .s { display: flex; align-items: center; gap: 4px; color: var(--ink-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.blk.agent .ic { flex: none; inline-size: 13px; block-size: 13px; }
.blk.agent .chips { display: flex; flex-wrap: wrap; gap: 4px; }
.blk.agent .chip { block-size: 18px; padding-inline: 6px; font-size: 11px; }
.blk.agent.short .s, .blk.agent.short .chips > :not(.st) { display: none; }
.blk.agent.working { border-inline-start-color: var(--info); background: linear-gradient(to bottom, var(--surface), var(--deadline-bg)); }
.blk.agent.working .st { background: var(--info-bg); color: var(--info-ink); }
.blk.agent.finished { border-inline-start-color: var(--accent); }
.blk.agent.finished .st { background: var(--accent-soft); color: var(--accent-ink); }
.blk.agent.idle { border-style: dashed; border-inline-start-style: solid; border-inline-start-color: var(--faint); }
.blk.agent .unplanned { background: var(--warn-bg); color: var(--warn-ink); }
.blk.agent .done { background: var(--ok-bg); color: var(--ok-ink); }
.blk.agent.selected { box-shadow: 0 0 0 4px var(--focus); }
.agent-lane .now > span { display: none; }
</style>
