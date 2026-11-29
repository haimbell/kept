import { describe, expect, it } from 'vitest'
import type { DayView } from '../api/plan'
import { fromLocalInput, moveSlots, toLocalInput } from './moveSlots'

const day = (free: { start: string; end: string }[]) => ({ free }) as unknown as DayView

describe('moveSlots', () => {
  const days = [
    day([{ start: '2026-12-03T10:00:00Z', end: '2026-12-03T11:00:00Z' }, { start: '2026-12-03T14:00:00Z', end: '2026-12-03T14:10:00Z' }]),
    day([{ start: '2026-12-07T08:00:00Z', end: '2026-12-07T12:00:00Z' }]),
  ]

  it('offers free slots from now that fit the minimum block, marking those past the window', () => {
    const slots = moveSlots(days, { now: '2026-12-03T10:22:00Z', minutes: 20, minBlockMinutes: 20, windowEnd: '2026-12-03T13:00:00Z' })
    expect(slots).toEqual([
      { start: '2026-12-03T10:25:00.000Z', minutes: 20, insideWindow: true },
      { start: '2026-12-07T08:00:00.000Z', minutes: 20, insideWindow: false },
    ])
  })

  it('shortens the block to the slot for splittable work and has no window without a deadline', () => {
    const slots = moveSlots(days, { now: '2026-12-03T09:00:00Z', minutes: 240, minBlockMinutes: 60, windowEnd: null })
    expect(slots.map((s) => [s.minutes, s.insideWindow])).toEqual([[60, true], [240, true]])
  })
})

describe('fromLocalInput', () => {
  it('reads a local time in the person’s zone', () => {
    expect(fromLocalInput('2026-12-07T10:00', 'Asia/Jerusalem')).toBe('2026-12-07T08:00:00.000Z')
    expect(fromLocalInput('2026-07-07T10:00', 'Europe/Malta')).toBe('2026-07-07T08:00:00.000Z')
  })
})

describe('toLocalInput', () => {
  it('writes an instant as the person’s local date and time, and reads back the same', () => {
    expect(toLocalInput('2026-12-07T08:00:00.000Z', 'Asia/Jerusalem')).toBe('2026-12-07T10:00')
    expect(fromLocalInput(toLocalInput('2026-07-07T23:30:00.000Z', 'Europe/Malta'), 'Europe/Malta')).toBe('2026-07-07T23:30:00.000Z')
  })
})
