import { describe, expect, it } from 'vitest'
import type { ConstantView } from '../api/member'
import { columnAt, dragSpan, everyDayFields, hm, instantAt, minutesAt, parseHm, replanMessage, snap } from './dragPlan'

describe('drag maths', () => {
  it('snaps to quarter hours', () => {
    expect([snap(7), snap(8), snap(22), snap(23), snap(-8)]).toEqual([0, 15, 15, 30, -15])
  })

  it('turns a pointer position into the minute of the day under it', () => {
    // The grid starts at 8:00 with 64px an hour, its top edge 100px down the screen: 164px is 9:00.
    expect(minutesAt(164, 100, 8, 64 / 60)).toBe(9 * 60)
    expect(minutesAt(100 + 64 * 2.5, 100, 8, 64 / 60)).toBe(10 * 60 + 30)
  })

  const lunch = { start: 12 * 60, end: 12 * 60 + 45 }
  const day = { min: 8 * 60, max: 18 * 60 }

  it('moves by as much as the pointer moved, snapped, keeping the length', () => {
    // Grabbed at 12:10, let go at 13:28: 78 minutes later, so 13:18 snaps to 13:15.
    expect(dragSpan('move', lunch, 12 * 60 + 10, 13 * 60 + 28, day)).toEqual({ start: 13 * 60 + 15, end: 14 * 60 })
  })

  it('keeps a moved block whole inside the day and after its earliest time', () => {
    expect(dragSpan('move', lunch, 12 * 60, 30 * 60, day)).toEqual({ start: 17 * 60 + 15, end: 18 * 60 })
    // A 100-minute block at the bottom stays on the grid: 16:15, not 16:20.
    expect(dragSpan('move', { start: 14 * 60, end: 15 * 60 + 40 }, 14 * 60, 30 * 60, day)).toEqual({ start: 16 * 60 + 15, end: 17 * 60 + 55 })
    // Now is 12:40 on today: nothing starts before the next quarter hour.
    expect(dragSpan('move', lunch, 12 * 60, 9 * 60, { min: 12 * 60 + 40, max: day.max })).toEqual({ start: 12 * 60 + 45, end: 13 * 60 + 30 })
  })

  it('resizes from the bottom edge: never under 15 minutes, never past the day', () => {
    expect(dragSpan('resize', lunch, 12 * 60 + 45, 13 * 60 + 20, day)).toEqual({ start: 12 * 60, end: 13 * 60 + 15 })
    expect(dragSpan('resize', lunch, 12 * 60 + 45, 11 * 60, day)).toEqual({ start: 12 * 60, end: 12 * 60 + 15 })
    expect(dragSpan('resize', lunch, 12 * 60 + 45, 20 * 60, day)).toEqual({ start: 12 * 60, end: 18 * 60 })
  })

  it('finds the day column under the pointer, left to right and right to left', () => {
    const ltr = [{ left: 50, right: 200 }, { left: 210, right: 360 }, { left: 370, right: 520 }]
    expect([columnAt(100, ltr), columnAt(300, ltr), columnAt(205, ltr), columnAt(900, ltr)]).toEqual([0, 1, 0, 2])
    // In Hebrew Monday is on the right: the same pointer position finds the day drawn there.
    const rtl = [{ left: 370, right: 520 }, { left: 210, right: 360 }, { left: 50, right: 200 }]
    expect([columnAt(100, rtl), columnAt(450, rtl), columnAt(10, rtl)]).toEqual([2, 0, 2])
  })

  it('writes and reads times of day', () => {
    expect(instantAt('2026-11-30T00:00:00Z', 13 * 60 + 30)).toBe('2026-11-30T13:30:00.000Z')
    expect([hm(13 * 60 + 30), hm(5), parseHm('09:15'), parseHm('13:30:00'), parseHm('25:00'), parseHm('soon')]).toEqual(['13:30', '00:05', 555, 810, null, null])
  })
})

describe('every day instead', () => {
  const lunch: ConstantView = { id: 'k1', name: 'Lunch', days: ['monday'], durationMinutes: 45, windowStart: '12:00:00', windowEnd: '14:00:00', managerSees: 'unnamed', skippedOn: null, moved: [] }

  it('a move puts it at that time every day', () => {
    expect(everyDayFields(lunch, 'move', 13 * 60 + 30, 45)).toMatchObject({ durationMinutes: 45, windowStart: '13:30:00', windowEnd: '14:15:00' })
  })

  it('a resize keeps the window, stretching it only when the room no longer fits', () => {
    expect(everyDayFields(lunch, 'resize', 12 * 60, 60)).toMatchObject({ durationMinutes: 60, windowStart: '12:00:00', windowEnd: '14:00:00' })
    expect(everyDayFields(lunch, 'resize', 12 * 60, 150)).toMatchObject({ durationMinutes: 150, windowStart: '12:00:00', windowEnd: '14:30:00' })
    expect(everyDayFields({ ...lunch, windowStart: null, windowEnd: null }, 'resize', 12 * 60, 60)).toMatchObject({ durationMinutes: 60, windowStart: null, windowEnd: null })
  })
})

describe('replan summary', () => {
  const t = (key: string, values?: Record<string, unknown>, plural?: number) => `${key}${values?.n !== undefined ? `(${values.n})` : ''}${plural !== undefined ? `#${plural}` : ''}`
  const none = { openTasks: 4, recurring: 0, moved: 0, placed: 0, didNotFit: 0, pinned: 0 }

  it('says what moved', () => {
    expect(replanMessage({ ...none, moved: 3, didNotFit: 1 }, t)).toBe('week.replanMoved(3)#3 · week.replanDidNotFit(1)#1')
    expect(replanMessage({ ...none, placed: 2, pinned: 1 }, t)).toBe('week.replanPlaced(2)#2. week.replanPinned(1)#1')
  })

  it('says why nothing changed', () => {
    expect(replanMessage({ ...none, openTasks: 0 }, t)).toBe('week.replanNothingToPlace')
    expect(replanMessage(none, t)).toBe('week.replanNoChange')
    expect(replanMessage({ ...none, pinned: 2 }, t)).toBe('week.replanNoChange week.replanPinned(2)#2')
  })
})
