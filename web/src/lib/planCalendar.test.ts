import { describe, expect, it } from 'vitest'
import type { Block, DayView } from '../api/plan'
import { allDayEvent } from '../test/fixtures'
import { dayItems, dueChip, hourRange, lateTaskIds, sourceLabel } from './planCalendar'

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

describe('dueChip', () => {
  const now = '2026-12-09T10:00:00Z' // Wednesday 12:00 in Jerusalem
  const zone = 'Asia/Jerusalem'
  const block = (task: Partial<NonNullable<Block['task']>>, blockType: Block['blockType'] = 'deadline'): Block => ({
    id: 'b', start: '2026-12-09T11:00:00Z', end: '2026-12-09T12:00:00Z', blockType, pinned: false, part: 1, partCount: 1, recurring: null,
    task: { id: 't1', title: 'Payout check', timeClass: 'deadlineBound', horizon: 'today', rank: 1, tags: [], sources: [], targetAt: null, deadlineAt: null, context: null, effortSeconds: 3600, goalId: null, ...task },
  })
  const chip = (b: Block, late?: Set<string>) => dueChip(b, b.start, now, zone, 'en-GB', late)

  it('says overdue, dated, once the deadline has passed', () => {
    expect(chip(block({ deadlineAt: '2026-12-07T14:24:00Z' }))).toEqual({ kind: 'overdue', time: 'Mon 7 Dec' })
    expect(chip(block({ deadlineAt: '2026-11-20T08:00:00Z' }))).toEqual({ kind: 'overdue', time: 'Fri 20 Nov' })
  })

  it('says late when the plan finishes it after its target, before the deadline', () => {
    const late = lateTaskIds([
      { taskId: 't1', title: 'Payout check', kind: 'pastTarget', plannedEnd: '2026-12-09T12:00:00Z', targetAt: '2026-12-09T09:00:00Z', deadlineAt: '2026-12-11T08:00:00Z' },
      { taskId: 't2', title: 'Other', kind: 'notPlaced', plannedEnd: null, targetAt: null, deadlineAt: '2026-12-10T08:00:00Z' },
    ])
    expect([...late]).toEqual(['t1'])
    expect(chip(block({ targetAt: '2026-12-09T09:00:00Z', deadlineAt: '2026-12-11T08:00:00Z' }), late)).toEqual({ kind: 'late', time: 'Fri 10:00' })
  })

  it('stays a plain due chip ahead of the deadline, for done work, and has none off deadline blocks', () => {
    expect(chip(block({ deadlineAt: '2026-12-09T14:00:00Z' }))).toEqual({ kind: 'due', time: '16:00' })
    expect(chip(block({ deadlineAt: '2026-12-07T14:24:00Z', done: true }))).toEqual({ kind: 'due', time: 'Mon 7 Dec' })
    expect(chip(block({ deadlineAt: '2026-12-07T14:24:00Z' }, 'focus'))).toBeNull()
    expect(chip(block({}))).toBeNull()
  })
})
