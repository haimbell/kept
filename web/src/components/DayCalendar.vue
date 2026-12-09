<script setup lang="ts">
import { liveMotion, useLiveChanges } from '../lib/live'
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { PlanReport, Span } from '../api/plan'
import { useCalendarDrag, type DragColumn } from '../composables/useCalendarDrag'
import { columns, FREE_LABEL_PX, FREE_MIN_PX, MIN_BLOCK_PX, NARROW_PX, ONELINE_PX, stack } from '../lib/calendarLayout'
import type { DragMode } from '../lib/dragPlan'
import { overlapWhat } from '../lib/overlaps'
import { dueChip, hourRange, isDone, isTentative, lateTaskIds, sourceLabel, type CalendarItem, type CalendarVariant } from '../lib/planCalendar'
import { formatMinutes, formatTime, minutesFrom } from '../lib/time'
import Icon from './Icon.vue'
import SourceChip from './SourceChip.vue'

/**
 * The day as an hour grid with positioned blocks, a now line and the legend (designs: Main, MainActual).
 * Today, Week (compact, one per column), Team and Person reuse it. Map your data with lib/planCalendar's
 * dayItems() or build CalendarItems yourself; override any block's content with the #block slot.
 * With editable, blocks and your own constants can be dragged to move and resized by their bottom edge: the page
 * provides the drag controller (composables/useCalendarDrag), this draws the ghost where the item would land.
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
    /** Every item (blocks, meetings, constants, free slots, shoulders) becomes a button that emits select. */
    selectable?: boolean
    /** The key of the item to highlight (the block whose panel is open). */
    selectedKey?: string | null
    label?: string
    /** Drag to move and resize, through the page's drag controller. */
    editable?: boolean
    /** Grey the hours outside workingHours: when the person can't be reached (Person page). */
    shadeOffHours?: boolean
    /** The plan's report.atRisk: tasks it finishes past their target get a "late" chip. */
    atRisk?: PlanReport['atRisk'] | null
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
    editable: false,
    shadeOffHours: false,
    atRisk: null,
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
const grid = ref<HTMLElement | null>(null)
/** Whether the column is narrower than NARROW_PX, measured once mounted (rendered on the server, it's wide). */
const narrow = ref(false)
let resize: ResizeObserver | undefined
onMounted(() => {
  if (!grid.value || typeof ResizeObserver === 'undefined') return
  resize = new ResizeObserver(([e]) => (narrow.value = !!e && e.contentRect.width < NARROW_PX))
  resize.observe(grid.value)
})
onBeforeUnmount(() => resize?.disconnect())
const height = computed(() => (hours.value[1] - hours.value[0]) * props.hourHeight)
const gridHours = computed(() => Array.from({ length: hours.value[1] - hours.value[0] + 1 }, (_, i) => hours.value[0] + i))

function top(instant: string) {
  return (minutesFrom(props.dayStart, instant) - hours.value[0] * 60) * pxPerMinute.value
}

/** The stretches of the drawn hours outside their working hours, as pixel bands. */
const offBands = computed(() => {
  if (!props.shadeOffHours) return []
  const working = [...props.workingHours].map((w) => [Math.max(0, top(w.start)), Math.min(height.value, top(w.end))] as const).filter(([a, b]) => b > a).sort((a, b) => a[0] - b[0])
  const out: { top: number; height: number }[] = []
  let cursor = 0
  for (const [a, b] of working) {
    if (a > cursor) out.push({ top: cursor, height: a - cursor })
    cursor = Math.max(cursor, b)
  }
  if (cursor < height.value) out.push({ top: cursor, height: height.value - cursor })
  return out
})

// Free slots sit behind everything and shoulders are thin strips: neither gets a column. Every other block is drawn at
// least MIN_BLOCK_PX tall so its title is legible, and blocks that then overlap on screen go side by side; in a narrow
// column (a phone's week) a short block stops where the next one starts instead, so both keep the full width.
const laidOut = (item: CalendarItem) => item.variant !== 'free' && item.variant !== 'shoulder'
const positioned = computed(() => {
  const drawn = props.items
    .filter((item) => top(item.end) > 0 && top(item.start) < height.value)
    .map((item) => {
      const start = Math.max(0, top(item.start))
      const end = Math.min(height.value, top(item.end))
      const min = item.variant === 'shoulder' ? 6 : item.variant === 'free' ? 0 : MIN_BLOCK_PX
      return { item, top: start + 1, height: Math.max(min, end - start - 2), end: end - 1, oneline: false, tight: false, bare: false, col: 0, cols: 1 }
    })
  const boxed = drawn.filter((p) => laidOut(p.item))
  if (narrow.value) stack(boxed.map((p) => ({ top: p.top, bottom: p.top + p.height, end: p.end }))).forEach((b, i) => (boxed[i]!.height = b.bottom - b.top))
  for (const p of drawn) Object.assign(p, { oneline: p.height < ONELINE_PX, tight: p.height < 28 })
  columns(boxed.map((p) => ({ top: p.top, bottom: p.top + p.height }))).forEach((c, i) => Object.assign(boxed[i]!, c))
  // A free slot gives way to the blocks drawn over it (a short block is drawn taller than its time): it keeps the room
  // left between them, drops its label when that can't hold a line, and isn't drawn when almost nothing is left.
  for (const p of drawn) {
    if (p.item.variant !== 'free') continue
    let from = p.top
    let to = p.top + p.height
    for (const b of [...boxed].sort((x, y) => x.top - y.top)) {
      const bottom = b.top + b.height
      if (b.top <= from && bottom > from) from = bottom + 2
      else if (b.top > from && b.top < to) to = Math.min(to, b.top - 2)
    }
    p.top = from
    p.height = to - from
    p.bare = p.height < FREE_LABEL_PX
  }
  return drawn.filter((p) => p.item.variant !== 'free' || p.height >= FREE_MIN_PX)
})

// ---- Drag to move and resize (the page's controller does the work; this column registers and draws the ghost) ----
const drag = props.editable ? useCalendarDrag() : null
const column: DragColumn = {
  get dayStart() { return props.dayStart },
  rect: () => grid.value?.getBoundingClientRect() ?? { left: 0, right: 0, top: 0 },
  get fromHour() { return hours.value[0] },
  get toHour() { return hours.value[1] },
  get pxPerMinute() { return pxPerMinute.value },
}
let unregister: (() => void) | undefined
onMounted(() => (unregister = drag?.register(column)))
onBeforeUnmount(() => unregister?.())

/** Blocks and your own constants can change length; meetings, free time, shoulders and done work can't. */
const resizable = (item: CalendarItem) =>
  item.source.type === 'block' ? !isDone(item) && !!(item.source.block.task || item.source.block.recurring) : item.source.type === 'constant' && !item.source.constant.setByManager
/** What a press can start a drag on: anything but free time and shoulders (a meeting answers with why not). */
const pressable = (item: CalendarItem) => item.variant !== 'free' && item.variant !== 'shoulder'
function press(e: PointerEvent, item: CalendarItem, mode: DragMode) {
  if (drag && pressable(item)) drag.press(e, item, mode, column)
}
function onClick(item: CalendarItem) {
  if (props.selectable && !drag?.swallowClick()) emit('select', item)
}
const ghost = computed(() => {
  const s = drag?.state.value
  if (!s || s.target.dayStart !== props.dayStart) return null
  const y = Math.max(0, top(s.target.start))
  return { top: y + 1, height: Math.max(MIN_BLOCK_PX, Math.min(height.value, top(s.target.end)) - y - 2), label: `${time(s.target.start)}–${time(s.target.end)}`, variant: s.item.variant }
})
const draggingKey = computed(() => drag?.state.value?.item.key ?? null)

const nowTop = computed(() => {
  if (!props.now) return null
  const y = top(props.now)
  return y >= 0 && y <= height.value ? y : null
})

const time = (instant: string) => formatTime(instant, props.timeZone, locale.value)
const minutes = (item: CalendarItem) => minutesFrom(item.start, item.end)
const hourLabel = (h: number) => `${h}:00`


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
    case 'group': {
      const heads = new Set(s.blocks.map((b) => (b.task?.title ?? '').split(' · ')[0]!.trim()))
      const [head] = heads
      const count = t('person.group.count', { n: s.blocks.length }, s.blocks.length)
      return heads.size === 1 && head ? `${count} · ${head}` : count
    }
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
  if (s.type === 'group') return t('calendar.groupSub')
  if (s.type === 'constant') return s.constant.setByManager ? t('calendar.constantTeam') : s.constant.name ? t('calendar.constantHint') : null
  if (s.type !== 'block') return null
  const b = s.block
  if (b.recurring) {
    return t('calendar.recurringBudget', { planned: b.recurring.plannedMinutes, min: b.recurring.minMinutes, max: b.recurring.maxMinutes })
  }
  if (b.blockType === 'deadline' || b.task?.done) return null
  const parts = [t('calendar.focus')]
  if (b.partCount > 1) parts.push(t('calendar.part', { part: b.part, count: b.partCount }))
  if (b.task) parts.push(t('calendar.rank', { rank: b.task.rank }))
  return parts.join(' · ')
}

const late = computed(() => lateTaskIds(props.atRisk))
/** "due 16:00", "overdue · Mon 7 Dec" (red) or "late · due Fri 10:00" (amber), with its chip classes. */
function dueOf(item: CalendarItem): { label: string; cls: string } | null {
  if (item.source.type !== 'block') return null
  const chip = dueChip(item.source.block, item.start, new Date(), props.timeZone, locale.value, late.value)
  return chip ? { label: t(`calendar.${chip.kind}`, { time: chip.time }), cls: chip.kind === 'due' ? 'due' : `due ${chip.kind}` } : null
}
const due = (item: CalendarItem) => dueOf(item)?.label ?? null

/** The one chip a one-line block keeps: "waiting for you" for held time, its due time, or "be on time" for a client meeting. */
function keyChip(item: CalendarItem): { label: string; cls: string } | null {
  if (isTentative(item)) return { label: t('calendar.waitingForYou'), cls: 'waiting' }
  if (item.source.type === 'group' && item.source.blocks.some((b) => b.task?.waiting)) return { label: t('calendar.waitingForYou'), cls: 'waiting' }
  const d = dueOf(item)
  if (d) return d
  if (item.source.type === 'event' && item.source.event.audience === 'client') return { label: t('calendar.beOnTime'), cls: 'strict' }
  return null
}

/** What a one-line block leaves out (its subtitle, tags and sources), for the tooltip and screen readers. */
function hidden(item: CalendarItem): string {
  const parts: string[] = []
  if (isTentative(item) && due(item)) parts.push(due(item)!)
  const sub = subtitle(item)
  if (sub) parts.push(sub)
  if (item.source.type === 'block' && item.source.block.task) {
    parts.push(...item.source.block.task.tags)
    parts.push(...item.source.block.task.sources.map((src) => { const { key, values } = sourceLabel(src); return t(key, values) }))
  }
  return parts.join(' · ')
}

/** "Overlaps Leadership sync" for a pinned block put on top of a meeting, time off or another pinned block. */
function overlapNote(item: CalendarItem): string | null {
  const overlaps = item.source.type === 'block' ? item.source.block.overlaps ?? [] : []
  return overlaps.length ? t('planEdit.overlapMarker', { what: overlapWhat(overlaps, t) }) : null
}

function tooltip(p: { item: CalendarItem; oneline: boolean }): string {
  const range = `${time(p.item.start)}–${time(p.item.end)}`
  const extra = [isDone(p.item) ? t('calendar.done') : '', p.oneline && !plain(p.item) ? hidden(p.item) : '', overlapNote(p.item) ?? ''].filter(Boolean).join(' · ')
  return extra ? `${range} · ${extra}` : range
}
/** Shoulders and free slots say everything in their title; nothing is hidden. */
const plain = (item: CalendarItem) => item.variant === 'shoulder' || item.variant === 'free'
/** Blocks a live reload changed in place pulse once (lib/live.ts); new ones glow, moved ones glide (styles.css). */
/** A task's block keeps its identity when a replan moves it (its item key has its start in it), so it glides, not blinks. */
const motionKey = computed(() => {
  const keys = new Map<string, string>()
  const used = new Set<string>()
  for (const p of positioned.value) {
    const task = p.item.source.type === 'block' ? p.item.source.block.task : null
    let k = task && p.item.source.type === 'block' ? `t:${task.id}:${p.item.source.block.part}` : p.item.key
    if (used.has(k)) k = p.item.key
    used.add(k)
    keys.set(p.item.key, k)
  }
  return keys
})
const liveChanged = useLiveChanges(() => positioned.value, (p) => motionKey.value.get(p.item.key)!, (p) => `${p.item.start}|${p.item.end}|${p.item.variant}|${title(p.item)}`)
</script>

<template>
  <div>
    <div ref="grid" class="cal" :class="{ compact, editable: !!drag, 'live-on': liveMotion }" :style="{ blockSize: `${height}px` }" role="list" :aria-label="label ?? t('calendar.label')">
      <template v-for="h in gridHours" :key="h">
        <div class="gl" :style="{ insetBlockStart: `${(h - hours[0]) * hourHeight}px` }"></div>
        <div v-if="!compact" class="hl" :style="{ insetBlockStart: `${(h - hours[0]) * hourHeight}px` }">{{ hourLabel(h) }}</div>
      </template>

      <div v-for="(b, i) in offBands" :key="`off${i}`" class="offh" :style="{ insetBlockStart: `${b.top}px`, blockSize: `${b.height}px` }" aria-hidden="true"></div>

      <!-- With selectable, everything drawn is a button: a block opens its task, anything else its own panel (today/SchedulePanel). -->
      <TransitionGroup name="live" :css="liveMotion">
      <component
        :is="selectable ? 'button' : 'div'"
        v-for="p in positioned"
        :key="motionKey.get(p.item.key)"
        :type="selectable ? 'button' : undefined"
        role="listitem"
        class="blk"
        :class="[p.item.variant, { overlapping: !!overlapNote(p.item), oneline: p.oneline || plain(p.item), bare: p.bare, tight: p.tight && !plain(p.item), col: p.cols > 1, tentative: isTentative(p.item), done: isDone(p.item), selected: p.item.key === selectedKey, 'live-changed': liveChanged.has(motionKey.get(p.item.key)!), movable: !!drag && resizable(p.item), dragging: p.item.key === draggingKey }]"
        :aria-pressed="selectable ? p.item.key === selectedKey : undefined"
        :style="{ insetBlockStart: `${p.top}px`, blockSize: `${p.height}px`, ...(p.cols > 1 ? { '--c': p.col, '--n': p.cols } : {}) }"
        :title="tooltip(p)"
        @click="onClick(p.item)"
        @pointerdown="press($event, p.item, 'move')"
      >
        <slot name="block" :item="p.item" :height="p.height" :oneline="p.oneline">
          <!-- One line: the title and at most one key chip; the rest is in the tooltip, for screen readers, and in the panel. -->
          <template v-if="p.oneline && !plain(p.item)">
            <span class="t" dir="auto"><template v-if="isDone(p.item)"><Icon name="check" class="done-ic" :stroke="2.4" /><span class="sr-only">{{ t('calendar.doneLabel') }} </span></template>{{ title(p.item) }}</span>
            <span v-if="keyChip(p.item)" class="chip" :class="keyChip(p.item)!.cls">{{ keyChip(p.item)!.label }}</span>
            <span v-if="!compact && hidden(p.item)" class="sr-only">, {{ hidden(p.item) }}</span>
          </template>
          <template v-else>
            <span v-if="p.item.source.type === 'event' && p.item.source.event.audience === 'client'" class="chips">
              <span class="t">{{ title(p.item) }}</span><span class="chip strict">{{ t('calendar.beOnTime') }}</span>
            </span>
            <span v-else class="t"><template v-if="isDone(p.item)"><Icon name="check" class="done-ic" :stroke="2.4" /><span class="sr-only">{{ t('calendar.doneLabel') }} </span></template>{{ title(p.item) }}</span>
            <span v-if="isTentative(p.item) || due(p.item)" class="chips">
              <span v-if="isTentative(p.item)" class="chip waiting">{{ t('calendar.waitingForYou') }}</span>
              <span v-if="dueOf(p.item)" class="chip" :class="dueOf(p.item)!.cls">{{ dueOf(p.item)!.label }}</span>
            </span>
            <span v-if="subtitle(p.item) && !plain(p.item)" class="s">{{ subtitle(p.item) }}</span>
            <span v-if="!compact && p.item.source.type === 'block' && p.item.source.block.task && p.height >= 64" class="chips">
              <span v-for="tag in p.item.source.block.task.tags" :key="tag" class="tg">{{ tag }}</span>
              <SourceChip v-for="(src, i) in p.item.source.block.task.sources" :key="i" :source="src" />
            </span>
            <span v-else-if="!compact && p.item.source.type === 'block' && p.item.source.block.recurring && p.height >= 64" class="chips">
              <SourceChip :source="{ kind: 'recurring', label: null, url: null }" />
            </span>
            <span v-else-if="!compact && p.item.source.type === 'event' && p.item.source.event.kind === 'meeting' && p.item.source.event.url && p.height >= 64" class="chips">
              <SourceChip :source="{ kind: 'calendar', label: null, url: p.item.source.event.url }" />
            </span>
          </template>
        </slot>
        <template v-if="overlapNote(p.item)"><span class="ov" aria-hidden="true"></span><span class="sr-only">, {{ overlapNote(p.item) }}</span></template>
        <span v-if="drag && resizable(p.item)" class="grip" aria-hidden="true" @pointerdown.stop="press($event, p.item, 'resize')"></span>
      </component>
      </TransitionGroup>

      <div v-if="ghost" class="blk ghost" :class="ghost.variant" :style="{ insetBlockStart: `${ghost.top}px`, blockSize: `${ghost.height}px` }" aria-hidden="true">
        <span class="t"><bdi dir="ltr">{{ ghost.label }}</bdi></span>
      </div>
      <p v-if="drag?.state.value && ghost" class="sr-only" role="status">{{ ghost.label }}</p>

      <div v-if="nowTop !== null" class="now" :style="{ insetBlockStart: `${nowTop}px` }"><span>{{ time(now!) }}</span></div>
    </div>
    <div v-if="legend && !compact" class="legend">
      <span v-for="v in legendItems" :key="v"><span class="sq" :class="v"></span>{{ t(`calendar.legend.${v}`) }}</span>
      <span v-if="items.some(isTentative)"><span class="sq tentative"></span>{{ t('calendar.legend.tentative') }}</span>
      <slot name="legend" />
    </div>
  </div>
</template>
