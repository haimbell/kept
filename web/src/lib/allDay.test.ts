import { describe, expect, it } from 'vitest'
import { allDayEvent } from '../test/fixtures'
import { allDayEvents, blocksDay, blocksRequest, dayOff } from './allDay'

const meeting = allDayEvent({ id: 'm1', title: 'Standup', allDay: false, kind: 'meeting', start: '2026-11-30T09:00:00Z', end: '2026-11-30T09:15:00Z' })
const birthday = allDayEvent({ id: 'n1', title: 'Birthday: Dana', kind: 'note' })
const ooo = allDayEvent({ id: 'l1', title: 'Out of office' })
const holiday = allDayEvent({ id: 'h1', title: 'Hanukkah', kind: 'holiday' })

describe('blocksDay', () => {
  it('is true for an all-day event unless it is a note', () => {
    expect(blocksDay(ooo)).toBe(true)
    expect(blocksDay(holiday)).toBe(true)
    expect(blocksDay(birthday)).toBe(false)
  })

  it('is false for a timed event', () => {
    expect(blocksDay(meeting)).toBe(false)
  })
})

describe('allDayEvents', () => {
  it('lists only all-day events, those that block first, then by title', () => {
    expect(allDayEvents({ events: [birthday, meeting, ooo, holiday] }).map((e) => e.id)).toEqual(['h1', 'l1', 'n1'])
  })
})

describe('dayOff', () => {
  it('is the first all-day event that blocks, or null', () => {
    expect(dayOff({ events: [birthday, ooo] })?.title).toBe('Out of office')
    expect(dayOff({ events: [birthday, meeting] })).toBeNull()
  })
})

describe('blocksRequest', () => {
  it('sends the choice, or nothing when it is already the override', () => {
    expect(blocksRequest(birthday, true)).toBe(true)
    expect(blocksRequest(birthday, null)).toBeUndefined()
    expect(blocksRequest({ ...birthday, blocksOverride: false }, false)).toBeUndefined()
    expect(blocksRequest({ ...birthday, blocksOverride: false }, null)).toBeNull()
  })
})
