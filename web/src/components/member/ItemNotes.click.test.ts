import { afterEach, describe, expect, it, vi } from 'vitest'
import { memberApi } from '../../api/member'
import type { CalendarItem } from '../../lib/planCalendar'
import { dayAt } from '../../test/fixtures'
import { mount, textOf } from '../../test/mount'
import SchedulePanel from '../today/SchedulePanel.vue'
import ItemNotes from './ItemNotes.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

describe('notes on recurring work and constants (clicks)', () => {
  it('say plainly when recurring work has no details, with add and remove', async () => {
    const removed = vi.fn()
    const m = await mount(ItemNotes, { kind: 'recurring', note: null, link: null, save: vi.fn(), remove: removed })
    expect(textOf(m.root)).toContain('No details yet — add a note or link, or remove it.')
    await m.click(m.find('button').find((b) => textOf(b) === 'Remove it')!)
    expect(removed).toHaveBeenCalled()
  })

  it('the schedule panel says a bare recurring block has no details, and removing it stops it', async () => {
    vi.spyOn(memberApi, 'recurring').mockResolvedValue([{ id: 'r1', title: 'Client check-ins', cadence: 'weekly', minMinutes: 60, targetMinutes: 90, maxMinutes: 120, note: null, link: null }])
    const removed = vi.spyOn(memberApi, 'removeRecurring').mockResolvedValue(undefined)
    vi.stubGlobal('window', { confirm: () => true })
    const start = dayAt('10:00')
    const end = dayAt('11:00')
    const item = {
      key: 'b:r1', variant: 'recurring', start, end,
      source: { type: 'block', block: { id: 'b1', start, end, blockType: 'recurring', pinned: false, part: 1, partCount: 1, task: null, recurring: { id: 'r1', title: 'Client check-ins', minMinutes: 60, targetMinutes: 90, maxMinutes: 120, plannedMinutes: 60, tags: [] } } },
    } as unknown as CalendarItem
    const m = await mount(SchedulePanel, { item, timeZone: 'UTC', date: '2026-11-30', isToday: true, now: dayAt('09:00') })
    await flush()
    expect(textOf(m.root)).toContain('No details yet — add a note or link, or remove it.')
    const closed: unknown[] = []
    const m2 = await mount(SchedulePanel, { item, timeZone: 'UTC', date: '2026-11-30', isToday: true, now: dayAt('09:00'), onClose: () => closed.push(1) })
    await flush()
    await m2.click(m2.find('button').find((b) => textOf(b) === 'Remove it')!)
    await flush()
    expect(removed).toHaveBeenCalledWith('r1')
    expect(closed).toEqual([1])
    vi.unstubAllGlobals()
  })
})
