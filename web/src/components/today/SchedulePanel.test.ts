import { describe, expect, it, vi } from 'vitest'
import { constantItem, dayAt, freeItem, meetingItem } from '../../test/fixtures'
import { render, text } from '../../test/render'
import AddTask from '../member/AddTask.vue'
import DayAgenda from '../member/DayAgenda.vue'
import SchedulePanel from './SchedulePanel.vue'

const base = { timeZone: 'UTC', date: '2026-11-30', isToday: true, now: dayAt('09:00') }

describe('SchedulePanel', () => {
  it('shows your constant: name, time today and room, with Skip today and Edit constant', async () => {
    const html = await render(SchedulePanel, { ...base, item: constantItem() })
    const t = text(html)
    expect(t).toContain('Constant · Lunch')
    expect(t).toContain('Today 12:30–13:15')
    expect(t).toContain('Room kept 45 min')
    expect(html).toMatch(/<button class="btn sm" type="button"[^>]*>Skip today<\/button>/)
    expect(html).toMatch(/<a href="\/settings-constants"[^>]*class="btn sm"[^>]*>Edit constant<\/a>/)
  })

  it('a known team constant can be seen but not skipped or edited here', async () => {
    const t = text(await render(SchedulePanel, { ...base, item: constantItem({ setByManager: true }) }))
    expect(t).toContain('Known constant')
    expect(t).not.toContain('Skip today')
    expect(t).toContain('See constants')
  })

  it('says "Skip this day" on another day', async () => {
    expect(text(await render(SchedulePanel, { ...base, isToday: false, date: '2026-12-01', item: constantItem() }))).toContain('Skip this day')
  })

  it('shows a free slot as "Free · 1 hr 15 min" with its times and Add something here', async () => {
    const t = text(await render(SchedulePanel, { ...base, item: freeItem() }))
    expect(t).toContain('Free · 1 hr 15 min')
    expect(t).toContain('Today · 13:45–15:00')
    expect(t).toContain('Add something here')
    expect(t).toContain('Kept places it from 13:45')
  })

  it('a free slot that has passed offers nothing to add', async () => {
    const t = text(await render(SchedulePanel, { ...base, now: dayAt('16:00'), item: freeItem() }))
    expect(t).toContain('This free time has passed.')
    expect(t).not.toContain('Add something here')
  })

  it('a meeting opens in the calendar, but a sample meeting has no real link: a chip, not a button', async () => {
    const real = await render(SchedulePanel, { ...base, item: meetingItem() })
    expect(real).toMatch(/<a class="btn sm" href="https:\/\/calendar.example\/e1"/)
    const sample = await render(SchedulePanel, { ...base, item: meetingItem('https://sample.kept.invalid/calendar/event/m1') })
    expect(sample).not.toContain('sample.kept.invalid')
    expect(text(sample)).toContain('Sample · no real link')
    expect(text(sample)).not.toContain('Open in')
  })

  it('in Hebrew', async () => {
    const t = text(await render(SchedulePanel, { ...base, item: constantItem() }, 'he'))
    expect(t).toContain('לדלג היום')
    expect(t).toContain('עריכת הקבוע')
  })
})

describe('DayAgenda', () => {
  it('draws constants and free slots as buttons too', async () => {
    const html = await render(DayAgenda, { items: [constantItem(), freeItem()], timeZone: 'UTC', now: null })
    expect(html.match(/<button type="button" class="(constant|free) ev"/g)).toHaveLength(2)
  })
})

describe('AddTask from a free slot', () => {
  it('starts with the slot length, today, and pinned to the slot start', async () => {
    vi.useFakeTimers({ toFake: ['Date'], now: Date.parse(dayAt('09:00')) })
    const html = await render(AddTask, { timeZone: 'UTC', slot: { start: dayAt('13:45'), minutes: 75, today: true } })
    expect(html).toContain('value="75 min"')
    expect(html).toMatch(/<option value="today"[^>]* selected>/)
    expect(html).toContain('<input checked type="checkbox"')
    expect(text(html)).toContain('Pin to this time')
    expect(text(html)).toContain('Pinned at 13:45: Kept keeps it there and plans the rest around it.')
    vi.useRealTimers()
  })
})
