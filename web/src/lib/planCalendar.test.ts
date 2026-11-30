import { describe, expect, it } from 'vitest'
import type { DayView } from '../api/plan'
import { allDayEvent } from '../test/fixtures'
import { dayItems, hourRange, sourceLabel } from './planCalendar'

const day: DayView = {
  date: '2026-12-03',
  timeZone: 'Asia/Jerusalem',
  dayStart: '2026-12-02T22:00:00Z',
  dayEnd: '2026-12-03T22:00:00Z',
  workingHours: [{ start: '2026-12-03T07:00:00Z', end: '2026-12-03T15:00:00Z' }],
  events: [
    { id: 'e1', title: 'Client call', start: '2026-12-03T11:00:00Z', end: '2026-12-03T12:00:00Z', allDay: false, kind: 'meeting', fixed: true, audience: 'client', lateness: 'beOnTime', url: null, blocksOverride: null },
    { id: 'e2', title: 'Standup', start: '2026-12-03T07:00:00Z', end: '2026-12-03T07:30:00Z', allDay: false, kind: 'meeting', fixed: true, audience: 'internal', lateness: 'lateIsOk', url: null, blocksOverride: null },
  ],
  blocks: [
    { id: 'b1', start: '2026-12-03T07:40:00Z', end: '2026-12-03T09:30:00Z', blockType: 'focus', pinned: false, part: 1, partCount: 2, task: null, recurring: null },
    { id: 'b2', start: '2026-12-03T09:40:00Z', end: '2026-12-03T10:00:00Z', blockType: 'deadline', pinned: false, part: 1, partCount: 1, task: null, recurring: null },
  ],
  shoulders: [
    { kind: 'switch', start: '2026-12-03T07:30:00Z', end: '2026-12-03T07:40:00Z', minutes: 10, context: null },
    { kind: 'prep', start: '2026-12-03T10:45:00Z', end: '2026-12-03T11:00:00Z', minutes: 15, context: null },
  ],
  constants: [{ id: 'c1', name: 'Lunch', start: '2026-12-03T10:00:00Z', end: '2026-12-03T10:45:00Z', minutes: 45, fullRoom: true, setByManager: false }],
  free: [{ start: '2026-12-03T12:10:00Z', end: '2026-12-03T15:00:00Z' }],
  summary: { workingMinutes: 480, availableMinutes: 435, meetingMinutes: 90, taskMinutes: 130, plannedMinutes: 220, shoulderMinutes: 25, switchCount: 1, switchMinutes: 10, prepMinutes: 15, wrapUpMinutes: 0, actualMinutes: 245, freeMinutes: 170, constantMinutes: 45 },
  now: null,
  report: null,
}

describe('dayItems', () => {
  it('maps events, blocks, constants and free time to the design’s classes in time order', () => {
    expect(dayItems(day).map((i) => i.variant)).toEqual(['internal', 'focus', 'deadline', 'constant', 'client', 'free'])
  })

  it('shows shoulders only in actual time', () => {
    expect(dayItems(day).some((i) => i.variant === 'shoulder')).toBe(false)
    expect(dayItems(day, { shoulders: true }).filter((i) => i.variant === 'shoulder')).toHaveLength(2)
  })

  it('keeps all-day events off the hour grid', () => {
    const withAllDay: DayView = { ...day, events: [...day.events, allDayEvent({ start: '2026-12-02T22:00:00Z', end: '2026-12-03T22:00:00Z' })] }
    expect(dayItems(withAllDay).map((i) => i.variant)).toEqual(dayItems(day).map((i) => i.variant))
  })

  it('can leave free time out', () => {
    expect(dayItems(day, { free: false }).some((i) => i.variant === 'free')).toBe(false)
  })
})

describe('hourRange', () => {
  it('covers 8 to 18 at least and grows to fit', () => {
    expect(hourRange(day.dayStart, day.workingHours)).toEqual([8, 18])
    expect(hourRange(day.dayStart, [{ start: '2026-12-03T05:30:00Z', end: '2026-12-03T18:10:00Z' }])).toEqual([7, 21])
  })
})

describe('sourceLabel', () => {
  it('names people and ticket keys', () => {
    expect(sourceLabel({ kind: 'person', label: 'Dana Levi', url: null })).toEqual({ key: 'calendar.source.person', values: { name: 'Dana Levi' } })
    expect(sourceLabel({ kind: 'jira', label: 'FIN-230', url: 'https://x' }).values.label).toBe('FIN-230')
    expect(sourceLabel({ kind: 'twenty', label: null, url: 'https://x' }).key).toBe('calendar.source.link')
  })
})
