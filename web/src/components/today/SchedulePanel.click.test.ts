import { afterEach, describe, expect, it, vi } from 'vitest'
import { memberApi } from '../../api/member'
import type { CalendarItem } from '../../lib/planCalendar'
import { constantItem, dayAt, freeItem } from '../../test/fixtures'
import { mount, textOf } from '../../test/mount'
import DayCalendar from '../DayCalendar.vue'
import DayAgenda from '../member/DayAgenda.vue'
import SchedulePanel from './SchedulePanel.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

describe('clicking constants and free slots', () => {
  const items = [constantItem(), freeItem()]

  it('DayCalendar emits select for each', async () => {
    const selected: CalendarItem[] = []
    const m = await mount(DayCalendar, { dayStart: dayAt('00:00'), timeZone: 'UTC', items, range: [8, 18], selectable: true, onSelect: (i: CalendarItem) => selected.push(i) })
    const buttons = m.find('button', 'blk')
    expect(buttons.map((b) => b.attrs.class)).toEqual([expect.stringContaining('constant'), expect.stringContaining('free')])
    for (const b of buttons) await m.click(b)
    expect(selected.map((i) => i.variant)).toEqual(['constant', 'free'])
  })

  it('the phone agenda makes every row a button that emits select', async () => {
    const selected: CalendarItem[] = []
    const m = await mount(DayAgenda, { items, timeZone: 'UTC', now: null, onSelect: (i: CalendarItem) => selected.push(i) })
    const buttons = m.find('button', 'ev')
    expect(buttons.map(textOf)).toEqual(['Constant · Lunch', 'Free · 1 hr 15 min'])
    for (const b of buttons) await m.click(b)
    expect(selected.map((i) => i.variant)).toEqual(['constant', 'free'])
  })
})

describe('SchedulePanel', () => {
  const base = { timeZone: 'UTC', date: '2026-11-30', isToday: true, now: dayAt('09:00') }

  it('skips your own constant for the day shown and says so', async () => {
    vi.spyOn(memberApi, 'constants').mockResolvedValue({ mine: [], team: [] })
    const skip = vi.spyOn(memberApi, 'skipConstant').mockResolvedValue({} as never)
    const skipped: unknown[] = []
    const m = await mount(SchedulePanel, { ...base, item: constantItem(), onSkipped: (c: unknown) => skipped.push(c) })
    const button = m.find('button', 'btn').find((b) => textOf(b) === 'Skip today')!
    await m.click(button)
    await flush()
    expect(skip).toHaveBeenCalledWith('k1', '2026-11-30')
    expect(skipped).toEqual([{ id: 'k1', name: 'Lunch' }])
  })

  it('offers "Add something here" from now in a free slot that has started, and emits that start and length', async () => {
    const added: unknown[] = []
    const m = await mount(SchedulePanel, { ...base, now: dayAt('14:00'), item: freeItem(), onAdd: (s: unknown) => added.push(s) })
    await m.click(m.find('button', 'pri')[0]!)
    expect(added).toEqual([{ start: dayAt('14:00'), minutes: 60 }])
  })
})
