import { afterEach, describe, expect, it, vi } from 'vitest'
import { memberApi } from '../../api/member'
import { planApi, type DayView, type WeekView } from '../../api/plan'
import { routinesApi } from '../../api/routines'
import { allDayEvent } from '../../test/fixtures'
import { mount, textOf } from '../../test/mount'
import WeekPlan from './WeekPlan.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

const summary = { workingMinutes: 480, availableMinutes: 480, meetingMinutes: 0, taskMinutes: 0, plannedMinutes: 0, shoulderMinutes: 0, switchCount: 0, switchMinutes: 0, prepMinutes: 0, wrapUpMinutes: 0, actualMinutes: 0, freeMinutes: 480, constantMinutes: 0 }
const day = (date: string, events: DayView['events']): DayView => ({
  date, timeZone: 'UTC', dayStart: `${date}T00:00:00Z`, dayEnd: `${date}T23:59:59Z`, workingHours: [{ start: `${date}T09:00:00Z`, end: `${date}T17:00:00Z` }],
  events, blocks: [], shoulders: [], constants: [], free: [], summary, now: null, report: null,
})
const week: WeekView = {
  start: '2026-11-30', timeZone: 'UTC',
  days: [
    day('2026-11-30', [allDayEvent({ title: 'Out of office' })]),
    day('2026-12-01', [allDayEvent({ id: 'n1', title: 'Birthday: Dana', kind: 'note', start: '2026-12-01T00:00:00Z', end: '2026-12-02T00:00:00Z' })]),
  ],
  report: { notFitted: [], atRisk: [], switchCount: 0, moves: [], recurringBelowMinimum: [] },
}

describe('the week with all-day events', () => {
  it('says a day is off when an all-day event blocks it, shows each as a chip in its header, and reloads after a change', async () => {
    const load = vi.spyOn(planApi, 'week').mockResolvedValue(week)
    vi.spyOn(memberApi, 'commitmentSummary').mockResolvedValue(null as never)
    vi.spyOn(routinesApi, 'mine').mockResolvedValue([])
    const save = vi.spyOn(planApi, 'setEventBlocks').mockResolvedValue(undefined)
    const m = await mount(WeekPlan, {}, '/today?view=week&start=2026-11-30')
    await flush()

    const headers = m.find('div', 'dh')
    expect(headers.map((h) => textOf(h.children.find((c) => c.attrs.class === 's')!))).toEqual(['0 min of 8 hr planned · Off: Out of office', '0 min of 8 hr planned'])
    expect(m.find('button', 'ad-chip').map(textOf)).toEqual(['Out of office· Blocks the day', "Birthday: Dana· Doesn't block"])

    const blockIt = m.find('button', 'mi').find((b) => textOf(b).trim() === 'Blocks my day' && !b.attrs['aria-checked'])!
    await m.click(blockIt)
    await flush()
    expect(save).toHaveBeenCalledWith('n1', true)
    expect(load).toHaveBeenCalledTimes(2)
  })
})
