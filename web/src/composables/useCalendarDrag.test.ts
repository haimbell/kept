import { afterEach, describe, expect, it, vi } from 'vitest'
import { blockItem, constantItem, freeItem, meetingItem } from '../test/fixtures'
import { createCalendarDrag, type DragColumn, type DragOptions } from './useCalendarDrag'

// Two day columns of 8:00–18:00 at 60px an hour (1px a minute), side by side; the grid's top is at y = 100.
const monday = '2026-11-30T00:00:00Z'
const tuesday = '2026-12-01T00:00:00Z'
const column = (dayStart: string, left: number): DragColumn => ({ dayStart, rect: () => ({ left, right: left + 150, top: 100 }), fromHour: 8, toHour: 18, pxPerMinute: 1 })
const yAt = (minutes: number) => 100 + minutes - 8 * 60

function pointer(type: string, x: number, y: number, extra: Record<string, unknown> = {}) {
  return Object.assign(new Event(type), { clientX: x, clientY: y, pointerId: 1, pointerType: 'mouse', button: 0, ...extra })
}

function setup(over: Partial<DragOptions> = {}) {
  const events = new EventTarget()
  const drop = vi.fn()
  const blocked = vi.fn()
  const drag = createCalendarDrag({ check: (i) => (i.variant === 'free' ? 'none' : i.source.type === 'event' ? { blocked: 'meeting' } : 'ok'), sameDay: (i) => i.source.type === 'constant', drop, blocked, events, ...over })
  const mon = column(monday, 0)
  const tue = column(tuesday, 160)
  drag.register(mon)
  drag.register(tue)
  return { events, drop, blocked, drag, mon, tue }
}

afterEach(() => vi.useRealTimers())

describe('dragging on the calendar', () => {
  it('moves a block to the snapped time and day under the pointer, with a ghost on the way', async () => {
    const { events, drop, drag, mon } = setup()
    const item = blockItem()
    // Grab the 10:00–11:00 block at 10:20, carry it to Tuesday at 14:07.
    drag.press(pointer('pointerdown', 50, yAt(10 * 60 + 20)), item, 'move', mon)
    events.dispatchEvent(pointer('pointermove', 60, yAt(10 * 60 + 25)))
    events.dispatchEvent(pointer('pointermove', 200, yAt(14 * 60 + 7)))
    expect(drag.state.value?.target).toEqual({ dayStart: tuesday, start: '2026-12-01T13:45:00.000Z', end: '2026-12-01T14:45:00.000Z' })

    events.dispatchEvent(pointer('pointerup', 200, yAt(14 * 60 + 7)))
    await Promise.resolve()
    expect(drop).toHaveBeenCalledWith(item, 'move', { dayStart: tuesday, start: '2026-12-01T13:45:00.000Z', end: '2026-12-01T14:45:00.000Z' })
    expect(drag.swallowClick()).toBe(true)
  })

  it('resizes from the bottom edge and keeps a constant on its own day', async () => {
    const { events, drop, drag, mon } = setup()
    const lunch = constantItem()
    drag.press(pointer('pointerdown', 50, yAt(13 * 60 + 15)), lunch, 'resize', mon)
    events.dispatchEvent(pointer('pointermove', 250, yAt(13 * 60 + 44)))
    events.dispatchEvent(pointer('pointerup', 250, yAt(13 * 60 + 44)))
    await Promise.resolve()
    expect(drop).toHaveBeenCalledWith(lunch, 'resize', { dayStart: monday, start: '2026-11-30T12:30:00.000Z', end: '2026-11-30T13:45:00.000Z' })
  })

  it('Escape cancels: nothing is dropped and the ghost goes', () => {
    const { events, drop, drag, mon } = setup()
    drag.press(pointer('pointerdown', 50, yAt(600)), blockItem(), 'move', mon)
    events.dispatchEvent(pointer('pointermove', 50, yAt(700)))
    expect(drag.state.value).not.toBeNull()
    events.dispatchEvent(Object.assign(new Event('keydown'), { key: 'Escape' }))
    events.dispatchEvent(pointer('pointerup', 50, yAt(700)))
    expect(drag.state.value).toBeNull()
    expect(drop).not.toHaveBeenCalled()
  })

  it('a click without movement stays a click', () => {
    const { events, drop, drag, mon } = setup()
    drag.press(pointer('pointerdown', 50, yAt(600)), blockItem(), 'move', mon)
    events.dispatchEvent(pointer('pointermove', 51, yAt(600) + 1))
    events.dispatchEvent(pointer('pointerup', 51, yAt(600) + 1))
    expect(drop).not.toHaveBeenCalled()
    expect(drag.swallowClick()).toBe(false)
  })

  it('a meeting says why it cannot move; free time does nothing', () => {
    const { events, drop, blocked, drag, mon } = setup()
    const meeting = meetingItem()
    drag.press(pointer('pointerdown', 50, yAt(14 * 60)), meeting, 'move', mon)
    events.dispatchEvent(pointer('pointermove', 50, yAt(15 * 60)))
    expect(blocked).toHaveBeenCalledWith(meeting, 'meeting')
    expect(drag.state.value).toBeNull()

    drag.press(pointer('pointerdown', 50, yAt(14 * 60)), freeItem(), 'move', mon)
    events.dispatchEvent(pointer('pointermove', 50, yAt(15 * 60)))
    events.dispatchEvent(pointer('pointerup', 50, yAt(15 * 60)))
    expect(drop).not.toHaveBeenCalled()
    expect(blocked).toHaveBeenCalledTimes(1)
  })

  it('a finger has to hold before it drags; moving first is scrolling', () => {
    vi.useFakeTimers()
    const { events, drag, mon } = setup()
    const touch = { pointerType: 'touch' }
    drag.press(pointer('pointerdown', 50, yAt(600), touch), blockItem(), 'move', mon)
    events.dispatchEvent(pointer('pointermove', 50, yAt(640), touch))
    vi.advanceTimersByTime(500)
    expect(drag.state.value).toBeNull()

    drag.press(pointer('pointerdown', 50, yAt(600), touch), blockItem(), 'move', mon)
    vi.advanceTimersByTime(450)
    events.dispatchEvent(pointer('pointermove', 50, yAt(660), touch))
    expect(drag.state.value?.target.start).toBe('2026-11-30T11:00:00.000Z')
  })
})
