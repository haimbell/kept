import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../api/http'
import { memberApi, type ConstantFields, type ConstantView } from '../api/member'
import { planApi, type Block, type ConstantRoom, type Overlap } from '../api/plan'
import type { DragCheck, DragTarget } from './useCalendarDrag'
import { everyDayFields, hm, type DragMode } from '../lib/dragPlan'
import type { CalendarItem } from '../lib/planCalendar'
import { overlapWhat } from '../lib/overlaps'
import { formatMinutes, formatTime, minutesFrom } from '../lib/time'

/** A short message after a change, with what you can do next (Undo, Every day instead, Open in calendar). */
export interface PlanToast {
  message: string
  actions: { label: string; run?: () => void; href?: string }[]
  error?: boolean
}

export interface PlanEditOptions {
  /** Reloads the plan after a change; the change shows once this resolves. */
  reload: () => Promise<void>
  timeZone: () => string
  /** The yyyy-MM-dd of a drawn day, from its midnight. */
  dateOf: (dayStart: string) => string
  /** Now, for what may still move (defaults to the clock). */
  now?: () => number
}

const fieldsOf = (c: ConstantView): ConstantFields => ({ name: c.name, days: c.days, durationMinutes: c.durationMinutes, windowStart: c.windowStart, windowEnd: c.windowEnd, managerSees: c.managerSees })

/**
 * Changing the plan by hand, from a drag on the calendar or the panel's time fields, with one toast that says what
 * happened and offers Undo. A task's block is pinned where it is put (Kept keeps it there and plans the rest around
 * it); resizing a task's only block sets its estimate. Dropped onto a meeting, time off or another pinned block it still
 * stays, and the toast says what it overlaps ("Overlaps Leadership sync · Keep anyway · Undo"). A constant moves on that day only, with "Every day instead?"
 * to change the constant itself. Meetings come from the calendar and stay read-only.
 */
export function usePlanEdits(options: PlanEditOptions) {
  const { t, locale } = useI18n()
  const toast = ref<PlanToast | null>(null)
  const now = () => options.now?.() ?? Date.now()
  const time = (instant: string) => formatTime(instant, options.timeZone(), locale.value)
  const weekday = (date: string) => new Intl.DateTimeFormat(locale.value, { weekday: 'short', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
  const fmt = (m: number) => formatMinutes(m, locale.value)

  const show = (message: string, actions: PlanToast['actions'] = [], error = false) => void (toast.value = { message, actions, error })
  const dismiss = () => void (toast.value = null)

  function failed(e: unknown) {
    const field = e instanceof ApiError ? Object.keys(e.fieldErrors)[0] : undefined
    show(field === 'start' ? t('planEdit.notPast') : t('planEdit.failed'), [], true)
  }

  /** Runs a change, reloads, then says so. On failure the plan is reloaded as it is and the toast says what went wrong. */
  async function run(change: () => Promise<unknown>, after: () => void) {
    try {
      await change()
    } catch (e) {
      await options.reload().catch(() => undefined)
      failed(e)
      return false
    }
    await options.reload().catch(() => undefined)
    after()
    return true
  }

  const undoing = (change: () => Promise<unknown>) => () => {
    dismiss()
    void run(change, () => show(t('planEdit.undone')))
  }

  // ---- What can move ----

  function check(item: CalendarItem): DragCheck {
    const s = item.source
    if (s.type === 'event') return { blocked: 'meeting' }
    if (s.type === 'block') {
      if (!s.block.id || (!s.block.task && !s.block.recurring)) return 'none'
      return Date.parse(s.block.start) < now() ? { blocked: 'started' } : 'ok'
    }
    if (s.type === 'constant') {
      if (s.constant.setByManager) return { blocked: 'team' }
      return Date.parse(s.constant.end) < now() ? { blocked: 'past' } : 'ok'
    }
    return 'none'
  }

  const sameDay = (item: CalendarItem) => item.source.type === 'constant'

  /** From now on today (and nothing on a day that has passed); the drawn hours otherwise. */
  function limits(_item: CalendarItem, dayStart: string, drawn: { min: number; max: number }) {
    const fromNow = Math.ceil(minutesFrom(dayStart, new Date(now()).toISOString()))
    return { min: Math.max(drawn.min, fromNow), max: drawn.max }
  }

  function blocked(item: CalendarItem, reason: string) {
    const s = item.source
    if (reason === 'meeting' && s.type === 'event') {
      show(t('planEdit.meeting'), s.event.url ? [{ label: t('calendar.panel.openCalendar'), href: s.event.url }] : [])
    } else if (reason === 'team') {
      show(t('planEdit.team'))
    } else if (reason === 'started') {
      show(t('planEdit.started'))
    } else {
      show(t('planEdit.past'))
    }
  }

  // ---- Tasks and recurring work: pin where it is put ----

  async function moveBlock(block: Block, title: string, target: DragTarget, mode: DragMode) {
    const before = { start: block.start, end: block.end, pinned: block.pinned }
    let effort: number | null = null
    let overlaps: Overlap[] = []
    const ok = await run(
      async () => {
        const edited = await planApi.editBlock(block.id!, { start: target.start, end: target.end, pinned: true })
        effort = edited.effortSeconds
        overlaps = edited.overlaps ?? []
      },
      () => {
        const undo = { label: t('planEdit.undo'), run: undoing(() => planApi.editBlock(block.id!, before)) }
        if (overlaps.length > 0) {
          return show(t('planEdit.overlaps', { what: overlapWhat(overlaps, t) }), [{ label: t('planEdit.keepAnyway'), run: dismiss }, undo])
        }
        const message = mode === 'move'
          ? t('planEdit.taskMoved', { title, when: `${weekday(options.dateOf(target.dayStart))} ${time(target.start)}` })
          : t(effort !== null ? 'planEdit.taskResizedEstimate' : 'planEdit.taskResized', { title, duration: fmt(minutesFrom(target.start, target.end)) })
        show(message, [undo])
      },
    )
    return ok
  }

  async function unpin(block: Block, title: string) {
    const at = { start: block.start, end: block.end }
    await run(() => planApi.editBlock(block.id!, { ...at, pinned: false }), () =>
      show(t('planEdit.unpinned', { title }), [{ label: t('planEdit.undo'), run: undoing(() => planApi.editBlock(block.id!, { ...at, pinned: true })) }]))
  }

  // ---- Constants: that day only, or every day ----

  async function moveConstant(room: ConstantRoom, dayStart: string, target: DragTarget, mode: DragMode, scope: 'day' | 'everyDay' = 'day') {
    const date = options.dateOf(dayStart)
    const start = minutesFrom(target.dayStart, target.start)
    const minutes = minutesFrom(target.start, target.end)
    const name = room.name ?? ''
    // A day already moved goes back to that, otherwise to its usual place.
    const before = room.moved ? { start: `${hm(minutesFrom(dayStart, room.start))}:00`, durationMinutes: room.minutes } : null
    const restoreDay = () => (before ? memberApi.moveConstantDay(room.id, date, before) : memberApi.resetConstantDay(room.id, date))

    const everyDay = async () => {
      dismiss()
      let old: ConstantView | undefined
      await run(
        async () => {
          old = (await memberApi.constants()).mine.find((c) => c.id === room.id)
          if (!old) throw new Error('not found')
          if (room.moved || scope === 'day') await memberApi.resetConstantDay(room.id, date)
          await memberApi.updateConstant(room.id, everyDayFields(old, mode, start, minutes))
        },
        () => show(mode === 'move' ? t('planEdit.everyDayMoved', { name, time: hm(start) }) : t('planEdit.everyDayResized', { name, duration: fmt(minutes) }), [
          { label: t('planEdit.undo'), run: undoing(async () => {
            await memberApi.updateConstant(room.id, fieldsOf(old!))
            if (before) await memberApi.moveConstantDay(room.id, date, before)
          }) },
        ]),
      )
    }

    if (scope === 'everyDay') return everyDay()
    await run(
      () => memberApi.moveConstantDay(room.id, date, { start: `${hm(start)}:00`, durationMinutes: minutes }),
      () => show(
        mode === 'move'
          ? t('planEdit.constantMoved', { name, time: hm(start), day: weekday(date) })
          : t('planEdit.constantResized', { name, duration: fmt(minutes), day: weekday(date) }),
        [{ label: t('planEdit.everyDay'), run: () => void everyDay() }, { label: t('planEdit.undo'), run: undoing(restoreDay) }],
      ),
    )
  }

  /** A drop from the calendar. */
  async function drop(item: CalendarItem, mode: DragMode, target: DragTarget) {
    const s = item.source
    if (s.type === 'block') {
      await moveBlock(s.block, s.block.task?.title ?? s.block.recurring?.title ?? '', target, mode)
    } else if (s.type === 'constant') {
      await moveConstant(s.constant, target.dayStart, target, mode)
    }
  }

  /** The panel's Save: a start and length on the day shown, for a block or a constant (this day or every day). */
  async function save(item: CalendarItem, dayStart: string, start: string, end: string, scope: 'day' | 'everyDay' = 'day') {
    const mode: DragMode = Date.parse(start) === Date.parse(item.start) ? 'resize' : 'move'
    const target = { dayStart, start, end }
    const s = item.source
    if (s.type === 'block') return void (await moveBlock(s.block, s.block.task?.title ?? s.block.recurring?.title ?? '', target, mode))
    if (s.type === 'constant') return void (await moveConstant(s.constant, dayStart, target, mode, scope))
  }

  return { toast, dismiss, show, check, sameDay, limits, blocked, drop, save, unpin }
}

export type PlanEdits = ReturnType<typeof usePlanEdits>
