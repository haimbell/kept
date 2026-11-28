<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { Span } from '../api/plan'
import { hourRange, type CalendarItem, type CalendarVariant } from '../lib/planCalendar'
import { formatMinutes, formatTime, minutesFrom } from '../lib/time'
import SourceChip from './SourceChip.vue'

/**
 * The day as an hour grid with positioned blocks, a now line and the legend (designs: Main, MainActual).
 * Today, Week (compact, one per column), Team and Person reuse it. Map your data with lib/planCalendar's
 * dayItems() or build CalendarItems yourself; override any block's content with the #block slot.
 */
const props = withDefaults(
  defineProps<{
    /** Local midnight of the day, as an instant (DayView.dayStart). */
    dayStart: string
    timeZone: string
    items: CalendarItem[]
    now?: string | null
    /** Pixels per hour: 64 in Main, 80 in MainActual, 48 in Week. */
    hourHeight?: number
    /** Hours to draw; by default working hours and every item, at least 8–18. */
    range?: [number, number]
    workingHours?: Span[]
    /** No hour labels or legend, tighter blocks: for week and team columns. */
    compact?: boolean
    legend?: boolean
    /** Which legend entries to show, in order. */
    legendItems?: CalendarVariant[]
    /** Blocks and events become buttons that emit select. */
    selectable?: boolean
    /** The key of the item to highlight (the block whose panel is open). */
    selectedKey?: string | null
    label?: string
  }>(),
  {
    now: null,
    hourHeight: 64,
    range: undefined,
    workingHours: () => [],
    compact: false,
    legend: true,
    legendItems: () => ['client', 'internal', 'deadline', 'focus', 'constant', 'free'],
    selectable: false,
    selectedKey: null,
    label: undefined,
  },
)

const emit = defineEmits<{ select: [item: CalendarItem] }>()
defineSlots<{
  block?(props: { item: CalendarItem; height: number; oneline: boolean }): unknown
  legend?(): unknown
}>()

const { t, locale } = useI18n()

const hours = computed<[number, number]>(() => props.range ?? hourRange(props.dayStart, [...props.workingHours, ...props.items]))
const pxPerMinute = computed(() => props.hourHeight / 60)
const height = computed(() => (hours.value[1] - hours.value[0]) * props.hourHeight)
const gridHours = computed(() => Array.from({ length: hours.value[1] - hours.value[0] + 1 }, (_, i) => hours.value[0] + i))

function top(instant: string) {
  return (minutesFrom(props.dayStart, instant) - hours.value[0] * 60) * pxPerMinute.value
}

const positioned = computed(() =>
  props.items
    .map((item) => {
      const start = Math.max(0, top(item.start))
      const end = Math.min(height.value, top(item.end))
      const h = Math.max(item.variant === 'shoulder' ? 6 : 14, end - start - 2)
      return { item, top: start + 1, height: h, oneline: h < 44 }
    })
    .filter((p) => top(p.item.end) > 0 && top(p.item.start) < height.value),
)

const nowTop = computed(() => {
  if (!props.now) return null
  const y = top(props.now)
  return y >= 0 && y <= height.value ? y : null
})

const time = (instant: string) => formatTime(instant, props.timeZone, locale.value)
const minutes = (item: CalendarItem) => minutesFrom(item.start, item.end)
const hourLabel = (h: number) => `${h}:00`

function isSelectable(item: CalendarItem) {
  return props.selectable && (item.source.type === 'block' || item.source.type === 'event')
}

function title(item: CalendarItem): string {
  const s = item.source
  switch (s.type) {
    case 'event':
      return s.event.kind === 'meeting' ? s.event.title : `${t(`calendar.${s.event.kind}`)} · ${s.event.title}`
    case 'block':
      return s.block.task?.title ?? s.block.recurring?.title ?? t('calendar.focus')
    case 'constant':
      return s.constant.name ? t('calendar.constant', { name: s.constant.name }) : t('calendar.constantUnnamed')
    case 'free':
      return t('calendar.free', { duration: formatMinutes(minutes(item), locale.value) })
    case 'shoulder': {
      const sh = s.shoulder
      if (sh.kind === 'switch') return sh.context ? t('calendar.switchTo', { context: sh.context, minutes: sh.minutes }) : t('calendar.switch', { minutes: sh.minutes })
      return t(sh.kind === 'prep' ? 'calendar.prep' : 'calendar.wrapUp', { minutes: sh.minutes })
    }
  }
  return ''
}

function subtitle(item: CalendarItem): string | null {
  const s = item.source
  if (s.type === 'event') return s.event.kind === 'meeting' && s.event.audience !== 'client' ? t('calendar.internalLate') : null
  if (s.type === 'constant') return s.constant.setByManager ? t('calendar.constantTeam') : s.constant.name ? t('calendar.constantHint') : null
  if (s.type !== 'block') return null
  const b = s.block
  if (b.recurring) {
    return t('calendar.recurringBudget', { planned: b.recurring.plannedMinutes, min: b.recurring.minMinutes, max: b.recurring.maxMinutes })
  }
  if (b.blockType === 'deadline') return null
  const parts = [t('calendar.focus')]
  if (b.partCount > 1) parts.push(t('calendar.part', { part: b.part, count: b.partCount }))
  if (b.task) parts.push(t('calendar.rank', { rank: b.task.rank }))
  return parts.join(' · ')
}

function due(item: CalendarItem): string | null {
  if (item.source.type !== 'block' || item.source.block.blockType !== 'deadline') return null
  const at = item.source.block.task?.deadlineAt ?? item.source.block.task?.targetAt
  return at ? t('calendar.due', { time: time(at) }) : null
}
</script>

<template>
  <div>
    <div class="cal" :class="{ compact }" :style="{ blockSize: `${height}px` }" role="list" :aria-label="label ?? t('calendar.label')">
      <template v-for="h in gridHours" :key="h">
        <div class="gl" :style="{ insetBlockStart: `${(h - hours[0]) * hourHeight}px` }"></div>
        <div v-if="!compact" class="hl" :style="{ insetBlockStart: `${(h - hours[0]) * hourHeight}px` }">{{ hourLabel(h) }}</div>
      </template>

      <component
        :is="isSelectable(p.item) ? 'button' : 'div'"
        v-for="p in positioned"
        :key="p.item.key"
        :type="isSelectable(p.item) ? 'button' : undefined"
        role="listitem"
        class="blk"
        :class="[p.item.variant, { oneline: p.oneline || p.item.variant === 'shoulder' || p.item.variant === 'free', selected: p.item.key === selectedKey }]"
        :aria-pressed="isSelectable(p.item) ? p.item.key === selectedKey : undefined"
        :style="{ insetBlockStart: `${p.top}px`, blockSize: `${p.height}px` }"
        :title="`${time(p.item.start)}–${time(p.item.end)}`"
        @click="isSelectable(p.item) && emit('select', p.item)"
      >
        <slot name="block" :item="p.item" :height="p.height" :oneline="p.oneline">
          <span v-if="p.item.source.type === 'event' && p.item.source.event.audience === 'client' && !p.oneline" class="chips">
            <span class="t">{{ title(p.item) }}</span><span class="chip strict">{{ t('calendar.beOnTime') }}</span>
          </span>
          <template v-else>
            <span class="t">{{ title(p.item) }}</span>
            <span v-if="p.item.source.type === 'event' && p.item.source.event.audience === 'client'" class="chip strict">{{ t('calendar.beOnTime') }}</span>
          </template>
          <span v-if="due(p.item)" class="chip due">{{ due(p.item) }}</span>
          <span v-if="subtitle(p.item) && (!compact || !p.oneline)" class="s">{{ subtitle(p.item) }}</span>
          <span v-if="!compact && p.item.source.type === 'block' && p.item.source.block.task && (p.height >= 64 || p.oneline)" class="chips">
            <span v-for="tag in p.item.source.block.task.tags" :key="tag" class="tg">{{ tag }}</span>
            <SourceChip v-for="(src, i) in p.item.source.block.task.sources" :key="i" :source="src" />
          </span>
          <span v-else-if="!compact && p.item.source.type === 'block' && p.item.source.block.recurring" class="chips">
            <SourceChip :source="{ kind: 'recurring', label: null, url: null }" />
          </span>
          <span v-else-if="!compact && !p.oneline && p.item.source.type === 'event' && p.item.source.event.kind === 'meeting' && p.item.source.event.url" class="chips">
            <SourceChip :source="{ kind: 'calendar', label: null, url: p.item.source.event.url }" />
          </span>
        </slot>
      </component>

      <div v-if="nowTop !== null" class="now" :style="{ insetBlockStart: `${nowTop}px` }"><span>{{ time(now!) }}</span></div>
    </div>
    <div v-if="legend && !compact" class="legend">
      <span v-for="v in legendItems" :key="v"><span class="sq" :class="v"></span>{{ t(`calendar.legend.${v}`) }}</span>
      <slot name="legend" />
    </div>
  </div>
</template>
