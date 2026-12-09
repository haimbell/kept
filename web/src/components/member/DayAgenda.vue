<script setup lang="ts">
import { liveMotion, useLiveChanges } from '../../lib/live'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { PlanReport } from '../../api/plan'
import { dueChip, isDone, isTentative, lateTaskIds, type CalendarItem } from '../../lib/planCalendar'
import Icon from '../Icon.vue'
import { formatMinutes, formatTime, minutesFrom } from '../../lib/time'

/** Today at phone width (design: Mobile): the same items as the calendar, as rows with their start time. Each row opens its panel. */
const props = defineProps<{ items: CalendarItem[]; timeZone: string; now: string | null; selectedKey?: string | null; atRisk?: PlanReport['atRisk'] | null }>()
const emit = defineEmits<{ select: [item: CalendarItem] }>()
const { t, locale } = useI18n()

const time = (i: string) => formatTime(i, props.timeZone, locale.value)
const isNow = (item: CalendarItem) => !!props.now && Date.parse(item.start) <= Date.parse(props.now) && Date.parse(props.now) < Date.parse(item.end)

const liveChanged = useLiveChanges(() => props.items, (i) => i.key, (i) => `${i.start}|${i.end}|${i.variant}|${title(i)}`)
function title(item: CalendarItem) {
  const s = item.source
  if (s.type === 'event') return s.event.title
  if (s.type === 'block') return s.block.task?.title ?? s.block.recurring?.title ?? t('calendar.focus')
  if (s.type === 'constant') return s.constant.name ? t('calendar.constant', { name: s.constant.name }) : t('calendar.constantUnnamed')
  if (s.type === 'free') return t('calendar.free', { duration: formatMinutes(minutesFrom(item.start, item.end), locale.value) })
  return ''
}

function sub(item: CalendarItem) {
  const s = item.source
  const parts: string[] = []
  if (isNow(item)) parts.push(t('today.untilShort', { time: time(item.end) }))
  if (s.type === 'block') {
    const b = s.block
    if (b.partCount > 1) parts.push(t('calendar.part', { part: b.part, count: b.partCount }))
    if (b.task?.tags[0]) parts.push(b.task.tags[0])
  }
  if (s.type === 'event' && s.event.audience === 'client') parts.push(t('calendar.beOnTime'))
  return parts.join(' · ')
}

const late = computed(() => lateTaskIds(props.atRisk))
/** The due chip, as on the calendar: "due 16:00", "overdue · Mon 7 Dec" (red) or "late · due Fri 10:00" (amber). */
function due(item: CalendarItem) {
  const chip = item.source.type === 'block' ? dueChip(item.source.block, item.start, new Date(), props.timeZone, locale.value, late.value) : null
  return chip ? { label: t(`calendar.${chip.kind}`, { time: chip.time }), cls: chip.kind === 'due' ? 'due' : `due ${chip.kind}` } : null
}
</script>

<template>
  <TransitionGroup tag="ol" name="live" :css="liveMotion" class="agenda" :aria-label="t('calendar.label')">
    <li v-for="item in items.filter((i) => i.variant !== 'shoulder')" :key="item.key" class="ag" :class="{ 'live-changed': liveChanged.has(item.key) }">
      <span class="tm" :class="{ now: isNow(item) }">{{ isNow(item) ? t('calendar.now') : time(item.start) }}</span>
      <button type="button" class="ev" :class="[item.variant, { selected: item.key === selectedKey, tentative: isTentative(item), done: isDone(item) }]" :aria-pressed="item.key === selectedKey" @click="emit('select', item)">
        <b v-if="item.variant !== 'free'"><template v-if="isDone(item)"><Icon name="check" class="done-ic" :stroke="2.4" /><span class="sr-only">{{ t('calendar.doneLabel') }} </span></template>{{ title(item) }}</b><template v-else>{{ title(item) }}</template>
        <span v-if="isTentative(item) || due(item)" class="chips">
          <span v-if="isTentative(item)" class="chip waiting">{{ t('calendar.waitingForYou') }}</span>
          <span v-if="due(item)" class="chip" :class="due(item)!.cls">{{ due(item)!.label }}</span>
        </span>
        <span v-if="sub(item)" class="s">{{ sub(item) }}</span>
      </button>
    </li>
  </TransitionGroup>
</template>

<style scoped>
.agenda { list-style: none; margin: 0; padding: 0; }
.ag { display: flex; gap: 12px; padding-block: 12px; border-block-start: 1px solid var(--line-soft); }
.tm { inline-size: 44px; flex: none; font-size: 13px; color: var(--muted); padding-block-start: 2px; }
.tm.now { color: var(--risk); font-weight: 600; }
.ev { flex: 1 1 0; border-radius: 10px; padding: 10px 12px; font: inherit; font-size: 14px; display: flex; flex-direction: column; gap: 2px; text-align: start; color: var(--ink); min-inline-size: 0; }
button.ev { cursor: pointer; }
button.ev:hover { box-shadow: 0 0 0 3px var(--focus); }
.ev.selected { box-shadow: 0 0 0 4px var(--focus); }
.ev.internal, .ev.off { background: var(--internal-bg); border: 1px solid var(--internal-line); }
.ev.client { background: var(--client-bg); border: 1.5px solid var(--client-line); }
.ev.focus, .ev.recurring { background: var(--focus-bg); border: 1px solid var(--focus-line); }
.ev.deadline { background: var(--deadline-bg); border: 2px solid var(--deadline-line); }
.ev.constant { background: var(--constant-bg); border: 1px dashed var(--constant-line); color: var(--constant-ink); }
.ev.free { border: 1.5px dashed var(--free-line); color: var(--muted); background: transparent; }
/* Waiting for the person's reply: the time is only held. */
.ev.tentative { border-style: dashed; border-color: var(--accent-mid); }
/* Done: muted, a check before the title. */
.ev.done { background: var(--neutral-bg); border: 1px solid var(--line); color: var(--ink-2); }
.ev.done b { font-weight: 500; }
.done-ic { inline-size: 14px; block-size: 14px; margin-inline-end: 6px; vertical-align: -2px; color: var(--ok-ink); }
</style>
