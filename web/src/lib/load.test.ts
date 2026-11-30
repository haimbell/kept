import { describe, expect, it } from 'vitest'
import { dayBar, isoWeek, percent, weekNumber, rangeBar, statusChip, workingSummary } from './load'

describe('statusChip', () => {
  it('colours only flagged weeks', () => {
    expect(statusChip({ status: 'over', weeks: 3, flagged: true })).toEqual({ cls: 'warn', key: 'team.status.overWeeks', weeks: 3 })
    expect(statusChip({ status: 'over', weeks: 1, flagged: false }).cls).toBe('')
    expect(statusChip({ status: 'under', weeks: 2, flagged: true }).cls).toBe('under')
    expect(statusChip({ status: 'inRange', weeks: 4, flagged: false }).cls).toBe('ok')
    expect(statusChip({ status: 'unknown', weeks: 0, flagged: false }).key).toBe('team.status.unknown')
  })
})

describe('rangeBar', () => {
  it('places the band and the pin on a 0–100 scale', () => {
    expect(rangeBar(67, { minPercent: 60, maxPercent: 85 })).toEqual({ band: { insetInlineStart: '60%', inlineSize: '25%' }, pin: { insetInlineStart: '67%' } })
  })

  it('stretches the scale past 100% and keeps no band without a range', () => {
    const bar = rangeBar(120, null)
    expect(bar.band).toBeNull()
    expect(bar.pin).toEqual({ insetInlineStart: '100%' })
    expect(rangeBar(null, { minPercent: 50, maxPercent: 80 }).pin).toBeNull()
  })
})

describe('dayBar', () => {
  it('caps at full and is hot past the top of the range', () => {
    expect(dayBar(130, { maxPercent: 85 })).toEqual({ height: '100%', hot: true })
    expect(dayBar(60, { maxPercent: 85 })).toEqual({ height: '60%', hot: false })
    expect(dayBar(null, null)).toEqual({ height: '0%', hot: false })
  })
})

describe('weekNumber', () => {
  it('numbers a week by its middle day, whichever day it starts on', () => {
    expect(weekNumber('2026-11-30')).toBe(49)
    expect(weekNumber('2026-11-29')).toBe(49)
    expect(weekNumber('2026-11-28')).toBe(49)
  })
})

describe('isoWeek', () => {
  it('numbers weeks the ISO way', () => {
    expect(isoWeek('2026-11-30')).toBe(49)
    expect(isoWeek('2026-12-03')).toBe(49)
    expect(isoWeek('2027-01-01')).toBe(53)
    expect(isoWeek('2026-01-01')).toBe(1)
  })
})

describe('workingSummary', () => {
  const day = (d: 'monday' | 'tuesday' | 'wednesday' | 'thursday' | 'friday', start = '09:00:00', end = '17:00:00') => ({ day: d, start, end })

  it('collapses a regular week', () => {
    expect(workingSummary([day('monday'), day('tuesday'), day('wednesday'), day('thursday'), day('friday')], 'en')).toBe('Mon–Fri, 9:00–17:00')
  })

  it('lists irregular days', () => {
    expect(workingSummary([day('monday'), day('wednesday', '09:00:00', '13:30:00')], 'en')).toBe('Mon 9:00–17:00 · Wed 9:00–13:30')
  })
})

describe('percent', () => {
  it('formats or dashes', () => {
    expect(percent(67, 'en')).toBe('67%')
    expect(percent(null, 'en')).toBe('–')
  })
})
