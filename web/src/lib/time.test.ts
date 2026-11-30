import { describe, expect, it } from 'vitest'
import { addDays, formatDue, formatMinutes, formatTime, minutesFrom, todayIn } from './time'

describe('time helpers', () => {
  it('counts minutes from local midnight', () => {
    expect(minutesFrom('2026-12-02T22:00:00Z', '2026-12-03T08:40:00Z')).toBe(640)
  })

  it('formats times in the person’s zone', () => {
    expect(formatTime('2026-12-03T08:40:00Z', 'Asia/Jerusalem', 'en')).toBe('10:40')
  })

  it('adds days across month ends', () => {
    expect(addDays('2026-11-30', 3)).toBe('2026-12-03')
    expect(addDays('2026-12-03', -3)).toBe('2026-11-30')
  })

  it('says the day a block is due when it isn’t the block’s own day', () => {
    const thursday = '2026-12-03T12:40:00Z' // 14:40 in Jerusalem
    expect(formatDue('2026-12-03T14:00:00Z', thursday, 'Asia/Jerusalem', 'en-GB')).toBe('16:00')
    expect(formatDue('2026-12-04T08:00:00Z', thursday, 'Asia/Jerusalem', 'en-GB')).toBe('Fri 10:00')
    expect(formatDue('2026-12-02T14:00:00Z', thursday, 'Asia/Jerusalem', 'en-GB')).toBe('Wed 16:00')
    expect(formatDue('2026-12-14T08:00:00Z', thursday, 'Asia/Jerusalem', 'en-GB')).toBe('14 Dec')
    // Local midnight decides the day: 23:30 UTC on the 3rd is already Friday in Jerusalem.
    expect(formatDue('2026-12-03T23:30:00Z', thursday, 'Asia/Jerusalem', 'en-GB')).toBe('Fri 01:30')
  })

  it('knows today in a zone', () => {
    expect(todayIn('Asia/Jerusalem', new Date('2026-12-02T23:30:00Z'))).toBe('2026-12-03')
  })

  it('formats durations', () => {
    expect(formatMinutes(45, 'en')).toBe('45 min')
    expect(formatMinutes(90, 'en')).toBe('1 hr 30 min')
  })
})
