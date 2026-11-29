import { inject, provide, ref, type InjectionKey } from 'vue'
import type { CalendarItem } from '../lib/planCalendar'
import { columnAt, dragSpan, instantAt, minutesAt, type DragMode } from '../lib/dragPlan'
import { minutesFrom } from '../lib/time'

/**
 * Drag to move and drag the bottom edge to resize, across one calendar (Today) or several side by side (Week).
 * The page creates the controller with createCalendarDrag and provides it; each DayCalendar registers its column and
 * hands pointer presses to it. The controller follows the pointer on the window, works out the day and the snapped
 * time under it, and keeps a ghost (state) the columns draw. Escape cancels. A mouse or pen drags after a few pixels
 * of movement; a finger has to hold still for a moment first (a long press), so scrolling the page still works.
 */

/** May this item be dragged: yes, not at all (free time, shoulders), or no with a reason to show. */
export type DragCheck = 'ok' | 'none' | { blocked: string }

export interface DragTarget {
  /** The day it lands on: its local midnight, as an instant. */
  dayStart: string
  start: string
  end: string
}

export interface DragOptions {
  check: (item: CalendarItem) => DragCheck
  /** Constants stay on their own day; anything else may change column. */
  sameDay?: (item: CalendarItem) => boolean
  /** Where on a day it may go, in minutes from midnight (now on today, the drawn hours otherwise). */
  limits?: (item: CalendarItem, dayStart: string, drawn: { min: number; max: number }) => { min: number; max: number }
  drop: (item: CalendarItem, mode: DragMode, target: DragTarget) => void | Promise<void>
  blocked: (item: CalendarItem, reason: string) => void
  /** Where to listen for the pointer once a press starts; the window by default. */
  events?: EventTarget
}

/** One drawn day: its midnight, its grid element and how it is drawn. */
export interface DragColumn {
  dayStart: string
  rect: () => { left: number; right: number; top: number }
  fromHour: number
  toHour: number
  pxPerMinute: number
}

export interface DragState {
  item: CalendarItem
  mode: DragMode
  target: DragTarget
  /** Dropped, waiting for the plan to come back: the ghost stays where it landed. */
  settling: boolean
}

const MOUSE_SLOP = 4
const TOUCH_SLOP = 8
const LONG_PRESS_MS = 400

type PointerLike = { clientX: number; clientY: number; pointerId?: number; pointerType?: string; button?: number; preventDefault?: () => void }

export function createCalendarDrag(options: DragOptions) {
  const state = ref<DragState | null>(null)
  const columns = new Set<DragColumn>()
  let suppressUntil = 0
  let detach: (() => void) | null = null
  const events = (): EventTarget | undefined => options.events ?? (typeof window === 'undefined' ? undefined : window)

  function register(column: DragColumn) {
    columns.add(column)
    return () => columns.delete(column)
  }

  /** True right after a drag or a blocked drag ended: the click that follows must not open the panel. */
  const swallowClick = () => Date.now() < suppressUntil

  function end(suppress: boolean) {
    detach?.()
    detach = null
    if (suppress) suppressUntil = Date.now() + 400
  }

  /** A press on an item (or its resize grip) in `column`. Nothing happens until the pointer moves or holds. */
  function press(e: PointerLike, item: CalendarItem, mode: DragMode, column: DragColumn) {
    if ((e.button ?? 0) !== 0 || state.value?.settling) return
    const target = events()
    if (!target) return
    end(false)
    const touch = e.pointerType === 'touch'
    const origin = { x: e.clientX, y: e.clientY }
    let started = false
    let held = !touch
    let from = { start: 0, end: 0 }
    let grab = 0
    const timer = touch
      ? setTimeout(() => {
        held = true
        begin(origin)
      }, LONG_PRESS_MS)
      : null

    function begin(at: { x: number; y: number }) {
      const check = options.check(item)
      if (check === 'none') return end(false)
      if (check !== 'ok') {
        options.blocked(item, check.blocked)
        return end(true)
      }
      started = true
      from = { start: minutesFrom(column.dayStart, item.start), end: minutesFrom(column.dayStart, item.end) }
      // Measured from where it was pressed, so the block keeps its place under the pointer.
      grab = minutesAt(origin.y, column.rect().top, column.fromHour, column.pxPerMinute)
      update(at)
    }

    function update(at: { x: number; y: number }) {
      const list = [...columns]
      let col = column
      if (!options.sameDay?.(item) && list.length > 1) {
        col = list[columnAt(at.x, list.map((c) => c.rect()))] ?? column
      }
      const limitsOf = (c: DragColumn) => {
        const drawn = { min: c.fromHour * 60, max: c.toHour * 60 }
        return options.limits?.(item, c.dayStart, drawn) ?? drawn
      }
      let limits = limitsOf(col)
      // A day with no room left for it (one that has passed): it stays on its own day.
      if (col !== column && limits.max - limits.min < from.end - from.start) {
        col = column
        limits = limitsOf(col)
      }
      const pointer = minutesAt(at.y, column.rect().top, column.fromHour, column.pxPerMinute)
      const span = dragSpan(mode, from, grab, pointer, limits)
      state.value = { item, mode, settling: false, target: { dayStart: col.dayStart, start: instantAt(col.dayStart, span.start), end: instantAt(col.dayStart, span.end) } }
    }

    const onMove = (ev: Event) => {
      const p = ev as unknown as PointerLike
      if (p.pointerId !== undefined && e.pointerId !== undefined && p.pointerId !== e.pointerId) return
      const moved = Math.hypot(p.clientX - origin.x, p.clientY - origin.y)
      if (!started) {
        if (!held) {
          // A finger that moves before the long press is scrolling, not dragging.
          if (moved > TOUCH_SLOP) end(false)
          return
        }
        if (moved > MOUSE_SLOP || touch) begin({ x: p.clientX, y: p.clientY })
        return
      }
      update({ x: p.clientX, y: p.clientY })
    }
    const onUp = async () => {
      if (!started) return end(false)
      const s = state.value
      end(true)
      if (!s) return
      const unchanged = Date.parse(s.target.start) === Date.parse(item.start) && Date.parse(s.target.end) === Date.parse(item.end)
      if (unchanged) {
        state.value = null
        return
      }
      state.value = { ...s, settling: true }
      try {
        await options.drop(item, mode, s.target)
      } finally {
        state.value = null
      }
    }
    const onCancel = () => {
      state.value = null
      end(started)
    }
    const onKey = (ev: Event) => {
      if ((ev as KeyboardEvent).key === 'Escape') onCancel()
    }
    // While dragging with a finger, the page must not scroll under it.
    const onTouchMove = (ev: Event) => {
      if (started) ev.preventDefault()
    }

    target.addEventListener('pointermove', onMove)
    target.addEventListener('pointerup', onUp)
    target.addEventListener('pointercancel', onCancel)
    target.addEventListener('keydown', onKey)
    target.addEventListener('touchmove', onTouchMove, { passive: false })
    detach = () => {
      if (timer) clearTimeout(timer)
      target.removeEventListener('pointermove', onMove)
      target.removeEventListener('pointerup', onUp)
      target.removeEventListener('pointercancel', onCancel)
      target.removeEventListener('keydown', onKey)
      target.removeEventListener('touchmove', onTouchMove)
      if (!state.value?.settling) state.value = null
    }
  }

  return { state, register, press, swallowClick }
}

export type CalendarDrag = ReturnType<typeof createCalendarDrag>

const key: InjectionKey<CalendarDrag> = Symbol('calendar-drag')

export function provideCalendarDrag(drag: CalendarDrag) {
  provide(key, drag)
  return drag
}

/** The page's drag controller, or null when the calendar isn't editable. */
export const useCalendarDrag = () => inject(key, null)
