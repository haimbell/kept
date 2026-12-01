import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { teamApi } from '../../api/team'
import { mount, textOf } from '../../test/mount'
import PersonTimeOff from './PersonTimeOff.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-03T09:00:00Z'))
})
afterEach(() => {
  vi.useRealTimers()
  vi.restoreAllMocks()
})

describe('PersonTimeOff (clicks)', () => {
  it('lists upcoming time off as dates, and the past few months behind a toggle', async () => {
    vi.spyOn(teamApi, 'timeOff').mockResolvedValue({
      from: '2026-09-03',
      to: '2027-06-03',
      timeZone: 'UTC',
      periods: [
        { from: '2026-10-12', to: '2026-10-16', start: '2026-10-12T00:00:00Z', end: '2026-10-17T00:00:00Z', wholeDays: true },
        { from: '2026-12-03', to: '2026-12-04', start: '2026-12-03T00:00:00Z', end: '2026-12-05T00:00:00Z', wholeDays: true },
        { from: '2027-01-06', to: '2027-01-06', start: '2027-01-06T10:00:00Z', end: '2027-01-06T12:00:00Z', wholeDays: false },
      ],
    })
    const m = await mount(PersonTimeOff, { userId: 'brendon', personName: 'Brendon' })
    await flush()

    const text = textOf(m.root)
    expect(text).toContain('Thu, Dec 3 – Fri, Dec 4')
    expect(text).toContain('Off now')
    expect(text).toContain('Wed, Jan 6, 10:00–12:00')
    expect(text).toContain('One earlier stretch')
    expect(text).toContain('Mon, Oct 12 – Fri, Oct 16')
    expect(text).toContain('5 days')
  })

  it('says when there is none in the window', async () => {
    vi.spyOn(teamApi, 'timeOff').mockResolvedValue({ from: '2026-09-03', to: '2027-06-03', timeZone: 'UTC', periods: [] })
    const m = await mount(PersonTimeOff, { userId: 'brendon', personName: 'Brendon' })
    await flush()
    expect(textOf(m.root)).toContain('Brendon has no leave or holidays from Thu, Sep 3 to Thu, Jun 3.')
  })
})
