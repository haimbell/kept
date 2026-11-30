import { describe, expect, it } from 'vitest'
import type { RoutineCycle } from '../api/routines'
import { cycleChip, defaultLead, dueDate, leadChoices, ordinal, weekdayName } from './routines'

describe('ordinal', () => {
  it('says 1st, 2nd, 3rd, 11th, 21st, 31st in English and the plain number in Hebrew', () => {
    expect([1, 2, 3, 4, 11, 12, 13, 21, 22, 23, 31].map((n) => ordinal(n, 'en'))).toEqual(['1st', '2nd', '3rd', '4th', '11th', '12th', '13th', '21st', '22nd', '23rd', '31st'])
    expect(ordinal(3, 'he')).toBe('3')
  })
})

describe('weekdayName and dueDate', () => {
  it('names weekdays in the UI language', () => {
    expect(weekdayName('friday', 'en')).toBe('Friday')
    expect(weekdayName('sunday', 'he')).toBe('יום ראשון')
    expect(dueDate('2026-12-03', 'en-GB')).toBe('Thu 3 Dec')
  })
})

describe('cycleChip', () => {
  const cycle = (due: string, outcome: RoutineCycle['outcome']): RoutineCycle => ({ due, cycle: due, taskId: 't', outcome, deadlineAt: `${due}T16:00:00Z`, completedAt: null })
  it('shows the month of a monthly cycle and the day of a weekly one, coloured by how it went', () => {
    expect(cycleChip(cycle('2026-12-03', 'done'), false, 'en')).toEqual({ label: 'Dec', cls: 'ok' })
    expect(cycleChip(cycle('2026-11-03', 'doneLate'), false, 'en')).toEqual({ label: 'Nov', cls: 'warn' })
    expect(cycleChip(cycle('2026-12-04', 'overdue'), true, 'en-GB')).toEqual({ label: '4 Dec', cls: 'warn' })
    expect(cycleChip(cycle('2026-12-04', 'open'), true, 'en-GB').cls).toBe('')
    // The 31st of December moved to Sunday 2 January is still December's cycle.
    expect(cycleChip({ ...cycle('2028-01-02', 'done'), cycle: '2027-12-31' }, false, 'en').label).toBe('Dec')
  })
})

describe('lead days', () => {
  it('runs 0–27 for a monthly routine and 0–6 for a weekly one, three and one by default', () => {
    expect(leadChoices('monthly')).toHaveLength(28)
    expect(leadChoices('weekly').at(-1)).toBe(6)
    expect([defaultLead('monthly'), defaultLead('weekly')]).toEqual([3, 1])
  })
})
